using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;

namespace FasterGameLoading;

/// <summary>
/// 在背景預先解碼原版（Core）音效檔。1.7 的 ContentFinder&lt;AudioClip&gt; 經由 UnityEngine.Resources 在主執行緒逐檔同步解碼，
/// 約耗時 4 秒，且引擎的 AssetPrefetcher 不涵蓋這些檔案。這裡改在背景執行緒呼叫同一個內部載入方法，
/// 結果存入 UnityStubs 的共用快取（ConcurrentDictionary + Lazy），主執行緒之後查詢時直接命中。
/// 只在開啟多執行緒預載入時執行；找不到內部方法則完全退回原版行為。
/// </summary>
internal static class CoreSoundPrewarmer
{
    // 與 UnityStubs 的 Resources.AudioClipExtensions 相同（該欄位為 private）。
    private static readonly string[] AudioExtensions = [".mp3", ".ogg", ".aac", ".wav", ".flac", ".m4a"];
    private static readonly Lock activeCtsLock = new();
    private static CancellationTokenSource activeCts;

    /// <summary>
    /// 取消進行中的背景預熱（於切換語言或應用程式退出時呼叫）。
    /// </summary>
    internal static void Cancel()
    {
        lock (activeCtsLock)
        {
            try
            {
                activeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Run 已結束並釋放 cts；可安全忽略。
            }
        }
    }

    /// <summary>
    /// 由 Mod 建構子呼叫，在背景預先解碼原版音效。
    /// </summary>
    internal static void Start()
    {
        if (!FasterGameLoadingSettings.EnableMultiThreading) return;

        // 不可呼叫公開的 Resources.Load：它會先走 World.LoadResource，未確認可在背景執行緒使用。
        var method = AccessTools.Method(typeof(UnityEngine.Resources), "TryLoadFileBackedResource", [typeof(string), typeof(Type)]);
        if (method == null)
        {
            FGLLog.Message("Core sound prewarm skipped: Resources.TryLoadFileBackedResource not found.");
            return;
        }
        var load = method.CreateDelegate<Func<string, Type, UnityEngine.Object>>();

        CancellationTokenSource cts;
        lock (activeCtsLock)
        {
            try { activeCts?.Cancel(); } catch (ObjectDisposedException) { }
            cts = new CancellationTokenSource();
            activeCts = cts;
        }

        Task.Factory.StartNew(() => Run(load, cts), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal static int PrewarmPaths(IReadOnlyList<string> paths, Func<string, Type, UnityEngine.Object> load, CancellationToken token)
    {
        int failures = 0;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2 - 1, 1, 4),
            CancellationToken = token,
        };
        Parallel.ForEach(paths, options, path =>
        {
            try
            {
                load(path, typeof(UnityEngine.AudioClip));
            }
            catch (Exception)
            {
                // 該檔案之後由主執行緒以原版方式載入。
                Interlocked.Increment(ref failures);
            }
        });
        return failures;
    }

    private static void Run(Func<string, Type, UnityEngine.Object> load, CancellationTokenSource cts)
    {
        try
        {
            cts.Token.ThrowIfCancellationRequested();
            var stopwatch = Stopwatch.StartNew();
            var paths = Waylith.Resources.EnumerateResourcePaths("Sounds", AudioExtensions).ToList();
            int failures = PrewarmPaths(paths, load, cts.Token);

            FGLLog.Message(string.Format(CultureInfo.InvariantCulture,
                "Core sound prewarm: {0} files in {1} ms ({2} failed)", paths.Count, stopwatch.ElapsedMilliseconds, failures));
        }
        catch (OperationCanceledException)
        {
            FGLLog.Message("Core sound prewarm cancelled.");
        }
        catch (Exception ex)
        {
            FGLLog.Warning("Core sound prewarm stopped early:", ex);
        }
        finally
        {
            lock (activeCtsLock)
            {
                if (ReferenceEquals(activeCts, cts))
                {
                    activeCts = null;
                }
                cts.Dispose();
            }
        }
    }
}
