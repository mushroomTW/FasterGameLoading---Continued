using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using RimWorld.IO;
using UnityEngine;
using Verse;

namespace FasterGameLoading;

/// <summary>
/// 讓背景執行緒（提早載入、平行 XML）安全取得貼圖：請求交給主執行緒載入，背景端阻塞等待結果。
/// 泵送契約：主執行緒必須持續呼叫 <see cref="Drain"/>。DelayedActions.Update 每幀呼叫一次，
/// ModContentPack.ReloadContentInt 的補丁在每個 mod 載入前也呼叫一次（長事件期間 Update 可能暫停）。
/// </summary>
public static class MainThreadTextureLoader
{
    private static readonly ConcurrentQueue<LoadRequest> pending = new();
    private static bool draining;

    // 每次主執行緒進入 Drain() 遞增，搭配 stalledAtGeneration 與 lastDrainTimestamp 偵測主執行緒泵送是否停擺：
    // 一旦逾時或泵送已超過逾時上限未執行，同一輪後續背景請求直接快速失敗，避免數百張貼圖依序卡住數十分鐘；
    // 主執行緒下一次呼叫 Drain() 即自動恢復。
    private static long drainGeneration;
    private static long stalledAtGeneration = -1;
    private static long lastDrainTimestamp;

    // 背景執行緒等待主執行緒代為載入貼圖的上限。可於測試中調低。
    internal static int RedirectTimeoutMs { get; set; } = 10_000;

    // 主執行緒實際執行的載入；測試以替身取代，因為 headless 環境沒有 Unity 圖形裝置。
    internal static Func<VirtualFile, Texture2D> LoadOnMainThread { get; set; } = static file => ModContentLoader<Texture2D>.LoadTexture(file);

    // 尚未被主執行緒取走的請求數。
    internal static int PendingCount => pending.Count;

    private sealed class LoadRequest
    {
        private const int Pending = 0;
        private const int Taken = 1;
        private const int Cancelled = 2;

        public VirtualFile File;
        public Texture2D Result;
        public Exception Exception;
        public readonly ManualResetEventSlim CompletedEvent = new(initialState: false);
        private int state;

        // 主執行緒取得處理權；請求已被等待端放棄時回傳 false。
        public bool TryTake()
        {
            return Interlocked.CompareExchange(ref state, Taken, Pending) is Pending;
        }

        /// <summary>
        /// 等待端放棄請求；主執行緒已開始處理時回傳 false，
        /// 呼叫端必須等它完成並接手結果，否則載入出的貼圖會無人持有而洩漏。
        /// </summary>
        public bool Cancel()
        {
            return Interlocked.CompareExchange(ref state, Cancelled, Pending) is Pending;
        }
    }

    /// <summary>
    /// 測試用：重設泵送停擺偵測狀態，避免不同測試之間互相影響。
    /// </summary>
    internal static void ResetPumpStateForTests()
    {
        Interlocked.Exchange(ref drainGeneration, 0);
        Interlocked.Exchange(ref stalledAtGeneration, -1);
        Interlocked.Exchange(ref lastDrainTimestamp, 0);
    }

    private static bool IsPumpStalled(long currentGeneration)
    {
        if (Volatile.Read(ref stalledAtGeneration) == currentGeneration)
        {
            return true;
        }
        long lastDrain = Volatile.Read(ref lastDrainTimestamp);
        if (lastDrain != 0 && (Stopwatch.GetTimestamp() - lastDrain) * 1000 / Stopwatch.Frequency >= RedirectTimeoutMs)
        {
            if (Interlocked.Exchange(ref stalledAtGeneration, currentGeneration) != currentGeneration)
            {
                FGLLog.Warning("Main thread texture pump has been inactive past timeout; skipping redirected texture loads until the main thread resumes.");
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// 背景執行緒呼叫：把 <paramref name="file"/> 交給主執行緒載入並阻塞等待。
    /// 逾時、泵送停擺或失敗一律回傳 null；主執行緒已開始處理時會等它完成，不因逾時放棄。
    /// </summary>
    public static Texture2D Load(VirtualFile file)
    {
        long genBefore = Volatile.Read(ref drainGeneration);
        if (IsPumpStalled(genBefore))
        {
            return null;
        }

        var request = new LoadRequest { File = file };
        pending.Enqueue(request);

        if (!request.CompletedEvent.Wait(RedirectTimeoutMs))
        {
            if (request.Cancel())
            {
                long genAtTimeout = Volatile.Read(ref drainGeneration);
                if (genAtTimeout == genBefore)
                {
                    Interlocked.Exchange(ref stalledAtGeneration, genAtTimeout);
                }
                FGLLog.Warning($"Timeout waiting for texture loading on main thread: {file.FullPath}");
                return null;
            }

            // 逾時的同時主執行緒已取得處理權：等它完成並接手結果，避免貼圖洩漏。
            request.CompletedEvent.Wait();
        }

        if (request.Exception != null)
        {
            FGLLog.Warning($"Error loading texture on main thread redirect: {request.Exception.Message}");
            return null;
        }
        return request.Result;
    }

    // 主執行緒呼叫：處理所有待處理請求。載入過程中重入（例如載入觸發另一次泵送）時直接返回，不遞迴消費佇列。
    public static void Drain()
    {
        if (draining) return;
        // 先刷新時間戳再遞增世代，避免背景執行緒在兩者之間讀到「新世代＋過期時間戳」而立刻誤觸熔斷。
        Interlocked.Exchange(ref lastDrainTimestamp, Stopwatch.GetTimestamp());
        Interlocked.Increment(ref drainGeneration);
        draining = true;
        try
        {
            using (LongEventHandler_ExecuteWhenFinished_Patch.EnterMainThreadBufferScope())
            {
                while (pending.TryDequeue(out var request))
                {
                    if (!request.TryTake())
                    {
                        continue;
                    }

                    try
                    {
                        request.Result = LoadOnMainThread(request.File);
                    }
                    catch (Exception ex)
                    {
                        request.Exception = ex;
                    }
                    finally
                    {
                        // 單次 Drain 處理大量貼圖時持續刷新時間戳，避免主執行緒積極泵送期間被誤判停擺。
                        Interlocked.Exchange(ref lastDrainTimestamp, Stopwatch.GetTimestamp());
                        request.CompletedEvent.Set();
                    }
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref lastDrainTimestamp, Stopwatch.GetTimestamp());
            draining = false;
        }
    }
}
