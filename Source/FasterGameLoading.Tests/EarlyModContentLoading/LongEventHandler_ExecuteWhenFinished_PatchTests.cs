using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using NUnit.Framework;
using Verse;

namespace FasterGameLoading.Tests.EarlyModContentLoading;
[TestFixture]
public class LongEventHandler_ExecuteWhenFinished_PatchTests
{
    private static Harmony harmony;
    private static bool mockIsInMainThread;

    private static readonly FieldInfo ToExecuteWhenFinishedField =
        AccessTools.Field(typeof(LongEventHandler), "toExecuteWhenFinished");

    private static readonly FieldInfo EventThreadField =
        AccessTools.Field(typeof(LongEventHandler), "eventThread");

    private List<Action> originalQueue;
    private Thread originalEventThread;

    private static bool MockIsInMainThread(ref bool __result)
    {
        __result = mockIsInMainThread;
        return false;
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        harmony = new Harmony("FasterGameLoading.Tests.LongEventHandler_ExecuteWhenFinished_PatchTests");
        var isInMainThreadGetter = AccessTools.PropertyGetter(typeof(UnityData), nameof(UnityData.IsInMainThread));
        if (isInMainThreadGetter != null)
        {
            harmony.Patch(isInMainThreadGetter, prefix: new HarmonyMethod(AccessTools.Method(typeof(LongEventHandler_ExecuteWhenFinished_PatchTests), nameof(MockIsInMainThread))));
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        harmony?.UnpatchAll("FasterGameLoading.Tests.LongEventHandler_ExecuteWhenFinished_PatchTests");
    }

    [SetUp]
    public void SetUp()
    {
        mockIsInMainThread = true;
        originalQueue = (List<Action>)ToExecuteWhenFinishedField?.GetValue(null);
        originalEventThread = (Thread)EventThreadField?.GetValue(null);
        ToExecuteWhenFinishedField?.SetValue(null, new List<Action>());
        EventThreadField?.SetValue(null, null);
        LongEventHandler_ExecuteWhenFinished_Patch.ClearBuffer();
    }

    [TearDown]
    public void TearDown()
    {
        LongEventHandler_ExecuteWhenFinished_Patch.ClearBuffer();
        EventThreadField?.SetValue(null, originalEventThread);
        ToExecuteWhenFinishedField?.SetValue(null, originalQueue);
        mockIsInMainThread = true;
    }

    private sealed class AliveEventThreadScope : IDisposable
    {
        private readonly Thread thread;
        private readonly ManualResetEventSlim release = new(false);

        public AliveEventThreadScope()
        {
            var started = new ManualResetEventSlim(false);
            thread = new Thread(() =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            })
            {
                IsBackground = true,
            };
            thread.Start();
            Assert.That(started.Wait(TimeSpan.FromSeconds(2)), Is.True);
            EventThreadField.SetValue(null, thread);
        }

        public void Dispose()
        {
            release.Set();
            thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    [Test]
    public void PatchTargetsAndFieldsExist()
    {
        Assert.That(AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteWhenFinished)), Is.Not.Null);
        Assert.That(AccessTools.Method(typeof(LongEventHandler), "ExecuteToExecuteWhenFinished"), Is.Not.Null);
        Assert.That(ToExecuteWhenFinishedField, Is.Not.Null);
        Assert.That(EventThreadField, Is.Not.Null);
    }

    [Test]
    public void ExecuteWhenFinished_InsideBufferScopeWhileEventThreadAlive_BuffersAndFlushesOnExecute()
    {
        using var _ = new AliveEventThreadScope();
        var queue = (List<Action>)ToExecuteWhenFinishedField.GetValue(null);
        Action deferred = static () => { };

        using (LongEventHandler_ExecuteWhenFinished_Patch.EnterMainThreadBufferScope())
        {
            Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(deferred), Is.False);
            Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(null), Is.False);
        }

        Assert.That(queue, Is.Empty, "eventThread 存活期間不得直接寫入原版非執行緒安全的 toExecuteWhenFinished。");
        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.EqualTo(1));

        LongEventHandler_ExecuteWhenFinished_Patch.ExecuteToExecuteWhenFinished_Prefix();

        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.Zero);
        Assert.That(queue, Is.EqualTo(new[] { deferred }));
    }

    [Test]
    public void ExecuteWhenFinished_OutsideBufferScope_PassesThrough()
    {
        using var _ = new AliveEventThreadScope();
        Action action = static () => { };

        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(action), Is.True);
        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.Zero);
    }

    [Test]
    public void ExecuteWhenFinished_WhenEventThreadNotAlive_PassesThrough()
    {
        Action action = static () => { };

        using (LongEventHandler_ExecuteWhenFinished_Patch.EnterMainThreadBufferScope())
        {
            Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(action), Is.True);
        }

        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.Zero);
    }

    [Test]
    public void ExecuteWhenFinished_OffMainThread_PassesThroughEvenWhenScopeActive()
    {
        using var _ = new AliveEventThreadScope();
        Action action = static () => { };

        using (LongEventHandler_ExecuteWhenFinished_Patch.EnterMainThreadBufferScope())
        {
            mockIsInMainThread = false;
            Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(action), Is.True);
            mockIsInMainThread = true;
        }

        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.Zero);
    }

    [Test]
    public void LanguageReloading_ClearsBufferedActions()
    {
        using var _ = new AliveEventThreadScope();
        using (LongEventHandler_ExecuteWhenFinished_Patch.EnterMainThreadBufferScope())
        {
            LongEventHandler_ExecuteWhenFinished_Patch.ExecuteWhenFinished_Prefix(static () => { });
        }
        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.EqualTo(1));

        SessionLifecycle.Raise(LifecyclePhase.LanguageReloading);

        Assert.That(LongEventHandler_ExecuteWhenFinished_Patch.BufferedCount, Is.Zero);
    }
}
