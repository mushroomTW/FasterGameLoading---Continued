using System;
using System.Collections.Generic;
using System.Threading;
using HarmonyLib;
using Verse;

namespace FasterGameLoading;

/// <summary>
/// 保護 <see cref="LongEventHandler.toExecuteWhenFinished"/> 不被主執行緒的提早載入／貼圖泵送
/// 與背景載入事件緒（eventThread）併發寫入。
///
/// 原版假設非同步長事件執行期間只有 eventThread 會呼叫 ExecuteWhenFinished，因此
/// toExecuteWhenFinished 是非執行緒安全的 List&lt;Action&gt;；若其他 mod 對 ReloadContentInt
/// 或 LoadTexture 的補丁在主執行緒提早載入期間呼叫 ExecuteWhenFinished，併發 Add 擴容可能
/// 寫入 null 槽位，使 ExecuteToExecuteWhenFinished 在 try/catch 之外拋出
/// NullReferenceException，導致 executingToExecuteWhenFinished 永久卡在 true。
///
/// 在主執行緒進入提早載入或貼圖泵送且 eventThread 仍在執行時，先將 ExecuteWhenFinished
/// 收進主執行緒專屬緩衝；待 eventThread 結束、進入 ExecuteToExecuteWhenFinished 前（Priority.First）
/// 一次併回原版佇列，避免鎖競爭並相容 Loading Progress 的佇列接管。
/// </summary>
[HarmonyPatch(typeof(LongEventHandler))]
internal static class LongEventHandler_ExecuteWhenFinished_Patch
{
    // 非公開靜態欄位：Publicizer 只讓編譯通過，直接存取在 .NET 10（CoreCLR）上會拋 FieldAccessException，
    // 因此改以 AccessTools 的欄位參考存取。
    private static readonly AccessTools.FieldRef<List<Action>> ToExecuteWhenFinishedRef =
        AccessTools.StaticFieldRefAccess<List<Action>>(AccessTools.Field(typeof(LongEventHandler), nameof(LongEventHandler.toExecuteWhenFinished)));

    private static readonly AccessTools.FieldRef<Thread> EventThreadRef =
        AccessTools.StaticFieldRefAccess<Thread>(AccessTools.Field(typeof(LongEventHandler), nameof(LongEventHandler.eventThread)));

    // 僅在主執行緒存取。
    private static readonly List<Action> bufferedActions = [];
    private static int bufferScopeDepth;

    static LongEventHandler_ExecuteWhenFinished_Patch()
    {
        SessionLifecycle.On(LifecyclePhase.LanguageReloading, ClearBuffer);
    }

    internal static int BufferedCount => bufferedActions.Count;

    internal static void ClearBuffer() => bufferedActions.Clear();

    /// <summary>
    /// 在主執行緒標記「可能與 eventThread 併行」的執行範圍，期間的 ExecuteWhenFinished 先暫存。
    /// 僅在主執行緒呼叫，支援巢狀進入。
    /// </summary>
    internal static BufferScope EnterMainThreadBufferScope() => new(entered: UnityData.IsInMainThread);

    internal readonly struct BufferScope : IDisposable
    {
        private readonly bool entered;

        internal BufferScope(bool entered)
        {
            this.entered = entered;
            if (entered)
            {
                bufferScopeDepth++;
            }
        }

        public void Dispose()
        {
            if (entered)
            {
                bufferScopeDepth--;
            }
        }
    }

    [HarmonyPatch(nameof(LongEventHandler.ExecuteWhenFinished))]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    internal static bool ExecuteWhenFinished_Prefix(Action action)
    {
        if (bufferScopeDepth <= 0 || !UnityData.IsInMainThread || !IsAsyncEventThreadAlive())
        {
            return true;
        }

        if (action != null)
        {
            bufferedActions.Add(action);
        }
        return false;
    }

    [HarmonyPatch("ExecuteToExecuteWhenFinished")]
    [HarmonyPrefix]
    [HarmonyPriority(Priority.First)]
    internal static void ExecuteToExecuteWhenFinished_Prefix()
    {
        if (bufferedActions.Count is 0)
        {
            return;
        }
        var queue = ToExecuteWhenFinishedRef();
        if (queue != null)
        {
            queue.AddRange(bufferedActions);
        }
        bufferedActions.Clear();
    }

    private static bool IsAsyncEventThreadAlive()
    {
        var thread = EventThreadRef();
        return thread != null && thread.IsAlive;
    }
}
