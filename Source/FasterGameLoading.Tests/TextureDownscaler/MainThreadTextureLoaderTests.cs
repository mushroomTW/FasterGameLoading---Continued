using System;
using System.IO;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RimWorld.IO;
using UnityEngine;

namespace FasterGameLoading.Tests.TextureDownscaler;
[TestFixture]
public class MainThreadTextureLoaderTests
{
    private const int TestTimeoutMs = 300;

    private int originalTimeoutMs;
    private Func<VirtualFile, Texture2D> originalLoad;
    private int loaderCalls;

    // 不觸碰檔案系統的 VirtualFile 替身，只需要 FullPath 可讀。
    private sealed class FakeVirtualFile : VirtualFile
    {
        private readonly string path;

        public FakeVirtualFile(string path)
        {
            this.path = path;
        }

        public override string Name => Path.GetFileName(path);
        public override string FullPath => path;
        public override bool Exists => true;
        public override Stream CreateReadStream() => new MemoryStream([]);
        public override byte[] ReadAllBytes() => [];
        public override string ReadAllText() => string.Empty;
        public override string[] ReadAllLines() => [];
        public override long Length => 0L;
    }

    private static Texture2D NewDetachedTexture()
    {
        return (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
    }

    [SetUp]
    public void SetUp()
    {
        originalTimeoutMs = MainThreadTextureLoader.RedirectTimeoutMs;
        originalLoad = MainThreadTextureLoader.LoadOnMainThread;
        MainThreadTextureLoader.ResetPumpStateForTests();
        MainThreadTextureLoader.RedirectTimeoutMs = TestTimeoutMs;
        loaderCalls = 0;
    }

    [TearDown]
    public void TearDown()
    {
        MainThreadTextureLoader.Drain();
        MainThreadTextureLoader.ResetPumpStateForTests();
        MainThreadTextureLoader.RedirectTimeoutMs = originalTimeoutMs;
        MainThreadTextureLoader.LoadOnMainThread = originalLoad;
    }

    private void UseLoader(Func<VirtualFile, Texture2D> load)
    {
        MainThreadTextureLoader.LoadOnMainThread = file =>
        {
            Interlocked.Increment(ref loaderCalls);
            return load(file);
        };
    }

    // 在背景呼叫 Load，並以本執行緒扮演主執行緒持續泵送，直到 Load 回傳。
    private static Texture2D LoadWhilePumping(string path)
    {
        var load = Task.Run(() => MainThreadTextureLoader.Load(new FakeVirtualFile(path)));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!load.IsCompleted && DateTime.UtcNow < deadline)
        {
            MainThreadTextureLoader.Drain();
            Thread.Yield();
        }
        Assert.That(load.Wait(TimeSpan.FromSeconds(5)), Is.True, "Load 必須在泵送後返回。");
        return load.Result;
    }

    [Test]
    public void Load_ReturnsTextureLoadedByPump()
    {
        var expected = NewDetachedTexture();
        UseLoader(_ => expected);

        Assert.That(LoadWhilePumping("a.png"), Is.SameAs(expected));
        Assert.That(loaderCalls, Is.EqualTo(1));
    }

    [Test]
    public void Load_WhenLoaderThrows_ReturnsNullWithoutWaitingForTimeout()
    {
        UseLoader(_ => throw new InvalidOperationException("Simulated missing graphics device"));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.That(LoadWhilePumping("b.png"), Is.Null);
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(TestTimeoutMs * 3), "即使載入失敗也必須喚醒等待端，否則呼叫端會空等到逾時。");
    }

    [Test]
    public void Load_WhenPumpNeverRuns_TimesOutAndLaterDrainSkipsCancelledRequest()
    {
        UseLoader(_ => NewDetachedTexture());

        Assert.That(MainThreadTextureLoader.Load(new FakeVirtualFile("c.png")), Is.Null);
        MainThreadTextureLoader.Drain();

        Assert.That(loaderCalls, Is.Zero, "等待端已放棄的請求不得再載入，否則貼圖無人持有而洩漏。");
        Assert.That(MainThreadTextureLoader.PendingCount, Is.Zero);
    }

    [Test]
    public void Load_WhenMainThreadTookRequestBeforeTimeout_WaitsForItsResult()
    {
        // 主執行緒已取得處理權，但完成時間晚於逾時：等待端不得放棄，
        // 否則主執行緒載入出的貼圖會無人持有而洩漏，呼叫端也拿不到貼圖。
        var expected = NewDetachedTexture();
        UseLoader(_ =>
        {
#pragma warning disable S2925 // 模擬逾時情境的長耗時載入操作
            Thread.Sleep(TestTimeoutMs + 300);
#pragma warning restore S2925
            return expected;
        });

        Assert.That(LoadWhilePumping("race.png"), Is.SameAs(expected));
    }

    [Test]
    public void Drain_WhenReenteredDuringLoad_DoesNotConsumeQueueRecursively()
    {
        int depth = 0;
        int maxDepth = 0;
        UseLoader(_ =>
        {
            maxDepth = Math.Max(maxDepth, ++depth);
            MainThreadTextureLoader.Drain();
            depth--;
            return NewDetachedTexture();
        });
        var first = Task.Run(() => MainThreadTextureLoader.Load(new FakeVirtualFile("d.png")));
        var second = Task.Run(() => MainThreadTextureLoader.Load(new FakeVirtualFile("e.png")));
        Assert.That(SpinWait.SpinUntil(() => MainThreadTextureLoader.PendingCount is 2, TimeSpan.FromSeconds(2)), Is.True);

        MainThreadTextureLoader.Drain();

        Assert.That(Task.WaitAll([first, second], TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(loaderCalls, Is.EqualTo(2));
        Assert.That(maxDepth, Is.EqualTo(1), "已在泵送中時再次呼叫必須直接返回。");
    }

    [Test]
    public void Load_AfterTimeout_FastFailsSubsequentLoadsUntilDrainRecovers()
    {
        var expected = NewDetachedTexture();
        UseLoader(_ => expected);

        // 第一筆逾時並標記本輪泵送停擺
        Assert.That(MainThreadTextureLoader.Load(new FakeVirtualFile("stall1.png")), Is.Null);

        // 後續多筆請求在 Drain() 尚未執行前應立即快速失敗，不再每張各等一個 RedirectTimeoutMs
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
        {
            Assert.That(MainThreadTextureLoader.Load(new FakeVirtualFile($"stall{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}.png")), Is.Null);
        }
        watch.Stop();
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(TestTimeoutMs), "泵送停擺後不應每張貼圖都再等待一次完整逾時。");

        // 主執行緒恢復呼叫 Drain() 後應自動解除熔斷
        MainThreadTextureLoader.Drain();
        Assert.That(LoadWhilePumping("recovered.png"), Is.SameAs(expected));
    }

    [Test]
    public void Load_WhenPumpInactivePastTimeout_FastFailsWithoutWaiting()
    {
        MainThreadTextureLoader.RedirectTimeoutMs = 60;
        UseLoader(_ => NewDetachedTexture());

        MainThreadTextureLoader.Drain();
#pragma warning disable S2925 // 模擬主執行緒超過逾時上限未再呼叫 Drain()
        Thread.Sleep(100);
#pragma warning restore S2925

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = MainThreadTextureLoader.Load(new FakeVirtualFile("inactive.png"));
        watch.Stop();

        Assert.That(result, Is.Null);
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(50), "泵送停擺超過逾時上限時應直接放棄，不需再等一次逾時。");
        Assert.That(MainThreadTextureLoader.PendingCount, Is.Zero);
    }

    [Test]
    public void Drain_WhenSingleDrainExceedsTimeout_RefreshesTimestampAndDoesNotFalseStall()
    {
        MainThreadTextureLoader.RedirectTimeoutMs = 80;
        var firstTex = NewDetachedTexture();
        var secondTex = NewDetachedTexture();
        int call = 0;
        UseLoader(_ =>
        {
            if (Interlocked.Increment(ref call) is 1)
            {
#pragma warning disable S2925 // 模擬單次 Drain 處理耗時超過 RedirectTimeoutMs
                Thread.Sleep(110);
#pragma warning restore S2925
                return firstTex;
            }
            return secondTex;
        });

        // 先送入一筆慢速請求並由主執行緒 Drain 消費（耗時 > RedirectTimeoutMs）
        var first = Task.Run(() => MainThreadTextureLoader.Load(new FakeVirtualFile("slow1.png")));
        Assert.That(SpinWait.SpinUntil(() => MainThreadTextureLoader.PendingCount is 1, TimeSpan.FromSeconds(2)), Is.True);
        MainThreadTextureLoader.Drain();
        Assert.That(first.Wait(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(first.Result, Is.SameAs(firstTex));

        // Drain 剛完成時時間戳已刷新，下一筆請求不應被誤判停擺而直接回傳 null
        Assert.That(LoadWhilePumping("after-slow-drain.png"), Is.SameAs(secondTex));
    }
}
