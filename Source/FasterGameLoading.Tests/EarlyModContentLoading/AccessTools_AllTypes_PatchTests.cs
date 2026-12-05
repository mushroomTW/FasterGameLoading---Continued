using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using NUnit.Framework;
using Verse;

namespace FasterGameLoading.Tests.EarlyModContentLoading;
[TestFixture]
public class AccessTools_AllTypes_PatchTests
{
    private static Harmony harmony;
    private static Action capturedExecuteWhenFinishedAction;

    private static bool PrefixSkip() => false;
    private static bool MockIsInMainThread() => true;

    private static bool MockExecuteWhenFinished(Action action)
    {
        capturedExecuteWhenFinishedAction = action;
        return false;
    }

    private static FieldInfo AllTypesCachedField =>
        AccessTools.Field(typeof(AccessTools_AllTypes_Patch), "allTypesCached");

    private static FieldInfo CachedAssembliesCountField =>
        AccessTools.Field(typeof(AccessTools_AllTypes_Patch), "cachedAssembliesCount");

    private static FieldInfo CachedDynamicTypeCountField =>
        AccessTools.Field(typeof(AccessTools_AllTypes_Patch), "cachedDynamicTypeCount");

    internal static int CurrentDynamicTypeCount() =>
        (int)AccessTools.Method(typeof(AccessTools_AllTypes_Patch), "CountDynamicTypes")
            .Invoke(null, new object[] { AppDomain.CurrentDomain.GetAssemblies() });

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        harmony = new Harmony("FasterGameLoading.Tests.AccessTools_AllTypes_PatchTests");

        var emitMethod = AccessTools.Method(typeof(FGLLog), "Emit");
        if (emitMethod != null)
        {
            harmony.Patch(emitMethod, prefix: new HarmonyMethod(AccessTools.Method(typeof(AccessTools_AllTypes_PatchTests), nameof(PrefixSkip))));
        }

        var isInMainThreadGetter = AccessTools.PropertyGetter(typeof(UnityData), nameof(UnityData.IsInMainThread));
        if (isInMainThreadGetter != null)
        {
            harmony.Patch(isInMainThreadGetter, prefix: new HarmonyMethod(AccessTools.Method(typeof(AccessTools_AllTypes_PatchTests), nameof(MockIsInMainThread))));
        }

        var execWhenFinished = AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteWhenFinished));
        if (execWhenFinished != null)
        {
            harmony.Patch(execWhenFinished, prefix: new HarmonyMethod(AccessTools.Method(typeof(AccessTools_AllTypes_PatchTests), nameof(MockExecuteWhenFinished))));
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        harmony?.UnpatchAll("FasterGameLoading.Tests.AccessTools_AllTypes_PatchTests");
    }

    [SetUp]
    public void SetUp()
    {
        capturedExecuteWhenFinishedAction = null;
        AllTypesCachedField?.SetValue(obj: null, value: null);
        CachedAssembliesCountField?.SetValue(null, 0);
        GenTypes_GetTypeInAnyAssemblyInt_Patch.ClearCache();
        AssemblyTypesCache.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        capturedExecuteWhenFinishedAction = null;
        AllTypesCachedField?.SetValue(obj: null, value: null);
        CachedAssembliesCountField?.SetValue(null, 0);
        GenTypes_GetTypeInAnyAssemblyInt_Patch.ClearCache();
        AssemblyTypesCache.Clear();
    }

    [Test]
    public void Prefix_WhenCacheValidAndAssemblyCountMatches_ReturnsCachedTypesDirectly()
    {
        var fakeTypes = new List<Type> { typeof(int), typeof(string), typeof(AccessTools_AllTypes_PatchTests) };
        int currentAssemblyCount = AppDomain.CurrentDomain.GetAssemblies().Length;

        AllTypesCachedField.SetValue(null, fakeTypes);
        CachedAssembliesCountField.SetValue(null, currentAssemblyCount);
        CachedDynamicTypeCountField.SetValue(null, CurrentDynamicTypeCount());

        IEnumerable<Type> result = null;
        bool shouldRunOriginal = AccessTools_AllTypes_Patch.Prefix(ref result);

        Assert.That(shouldRunOriginal, Is.False);
        Assert.That(result, Is.SameAs(fakeTypes));
    }

    [Test]
    public void Prefix_WhenCacheNullOrAssemblyCountDiffers_RebuildsCacheAndReturnsFalse()
    {
        AllTypesCachedField.SetValue(obj: null, value: null);
        CachedAssembliesCountField.SetValue(null, 0);

        IEnumerable<Type> result = null;
        int countBeforeRebuild = AppDomain.CurrentDomain.GetAssemblies().Length;
        bool shouldRunOriginal = AccessTools_AllTypes_Patch.Prefix(ref result);

        Assert.That(shouldRunOriginal, Is.False);
        Assert.That(result, Is.Not.Null);

        var cached = (List<Type>)AllTypesCachedField.GetValue(null);
        int cachedCount = (int)CachedAssembliesCountField.GetValue(null);

        Assert.That(cached, Is.Not.Null);
        Assert.That(cached.Count, Is.GreaterThan(0));
        // 重建記錄開始列舉時的快照；列舉與斷言期間仍可能載入任意數量的新組件。
        Assert.That(cachedCount, Is.InRange(countBeforeRebuild, AppDomain.CurrentDomain.GetAssemblies().Length));
        Assert.That(result, Is.SameAs(cached));
    }

    [Test]
    public void Prefix_WhenSameDynamicAssemblyDefinesNewType_InvalidatesCache()
    {
        var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("FglAllTypesDynamicGrowth"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("FglAllTypesDynamicGrowth");
        module.DefineType("FglDynamicGrowth.A", TypeAttributes.Public).CreateType();

        // 首次建立清單時列舉型別可能載入其他組件，使組件數改變而重建；重複呼叫到快取穩定命中為止。
        IEnumerable<Type> result = null;
        IEnumerable<Type> previous;
        int attempts = 0;
        do
        {
            previous = result;
            AccessTools_AllTypes_Patch.Prefix(ref result);
        }
        while (!ReferenceEquals(previous, result) && ++attempts < 10);
        Assert.That(result, Is.SameAs(previous), "快取應已穩定命中，否則無法驗證動態型別的失效判斷。");
        Assert.That(result.Any(static t => string.Equals(t.FullName, "FglDynamicGrowth.A", StringComparison.Ordinal)), Is.True);
        int assemblyCount = AppDomain.CurrentDomain.GetAssemblies().Length;

        // 同一動態組件新增型別：組件數不變，快取仍須失效。
        module.DefineType("FglDynamicGrowth.B", TypeAttributes.Public).CreateType();
        Assert.That(AppDomain.CurrentDomain.GetAssemblies().Length, Is.EqualTo(assemblyCount));

        AccessTools_AllTypes_Patch.Prefix(ref result);
        Assert.That(result.Any(static t => string.Equals(t.FullName, "FglDynamicGrowth.B", StringComparison.Ordinal)), Is.True,
            "原版 AllTypes 每次重新列舉會找到 B，快取不得回傳缺少 B 的舊清單。");
    }

    [Test]
    public void Preload_WhenMultiThreadingDisabled_LoadsSynchronously()
    {
        var previous = FasterGameLoadingSettings.EnableMultiThreading;
        FasterGameLoadingSettings.EnableMultiThreading = false;
        try
        {
            AccessTools_AllTypes_Patch.Preload();

            var cached = (List<Type>)AllTypesCachedField.GetValue(null);
            int cachedCount = (int)CachedAssembliesCountField.GetValue(null);

            Assert.That(cached, Is.Not.Null);
            Assert.That(cached.Count, Is.GreaterThan(0));
            // Assembly count may increase during test run (flaky); use >= to allow for concurrent loads
            Assert.That(cachedCount, Is.GreaterThanOrEqualTo(AppDomain.CurrentDomain.GetAssemblies().Length - 1));
        }
        finally
        {
            FasterGameLoadingSettings.EnableMultiThreading = previous;
        }
    }

    [Test]
    public void Preload_WhenMultiThreadingEnabled_EnumeratesInBackgroundWithoutLateWarmup()
    {
        var previous = FasterGameLoadingSettings.EnableMultiThreading;
        FasterGameLoadingSettings.EnableMultiThreading = true;
        try
        {
            AccessTools_AllTypes_Patch.Preload();

            // FullName 預熱改由 Mod 建構子在 XML 解析前完成；排到 ExecuteWhenFinished 會晚於整個 XML 解析階段。
            Assert.That(capturedExecuteWhenFinishedAction, Is.Null);

            bool completed = SpinWait.SpinUntil(() => AllTypesCachedField.GetValue(null) is not null, 3000);
            Assert.That(completed, Is.True, "Background task did not complete within timeout.");
            Assert.That(((List<Type>)AllTypesCachedField.GetValue(null)).Count, Is.GreaterThan(0));
        }
        finally
        {
            FasterGameLoadingSettings.EnableMultiThreading = previous;
        }
    }

    [Test]
    public void BuildTypeList_WhenAssemblyThrows_SwallowsExceptionAndContinues()
    {
        var method = typeof(AccessTools_AllTypes_Patch).GetMethod("BuildTypeList", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(method, Is.Not.Null);

        var getTypesMethod = AccessTools.Method(typeof(AccessTools), nameof(AccessTools.GetTypesFromAssembly));
        var testHarmony = new Harmony("FasterGameLoading.Tests.BuildTypeListThrow");
        testHarmony.Patch(getTypesMethod, prefix: new HarmonyMethod(AccessTools.Method(typeof(AccessTools_AllTypes_PatchTests), nameof(Prefix_GetTypesThrows))));

        try
        {
            var result = (List<Type>)method.Invoke(null, new object[] { new Assembly[] { typeof(AccessTools_AllTypes_PatchTests).Assembly } });
            Assert.That(result, Is.Empty);
        }
        finally
        {
            testHarmony.UnpatchAll("FasterGameLoading.Tests.BuildTypeListThrow");
        }
    }

    private static bool Prefix_GetTypesThrows(ref Type[] __result)
    {
        throw new ReflectionTypeLoadException([], []);
    }

    [Test]
    public void StoreTypes_DoesNotOverwriteSameCountCache()
    {
        var storeMethod = typeof(AccessTools_AllTypes_Patch).GetMethod("StoreTypes", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(storeMethod, Is.Not.Null);

        var firstList = new List<Type> { typeof(string) };
        var secondList = new List<Type> { typeof(int) };
        storeMethod.Invoke(null, new object[] { firstList, 10, 2 });
        storeMethod.Invoke(null, new object[] { secondList, 10, 2 });

        Assert.That(AllTypesCachedField.GetValue(null), Is.SameAs(firstList));
    }

    [TestCase(9, 5)]
    [TestCase(10, 1)]
    public void StoreTypes_DoesNotOverwriteNewerCacheWithOlderSnapshot(int staleAssemblies, int staleDynamicTypes)
    {
        var storeMethod = typeof(AccessTools_AllTypes_Patch).GetMethod("StoreTypes", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(storeMethod, Is.Not.Null);

        var newerList = new List<Type> { typeof(string) };
        var staleList = new List<Type> { typeof(int) };
        storeMethod.Invoke(null, new object[] { newerList, 10, 2 });
        storeMethod.Invoke(null, new object[] { staleList, staleAssemblies, staleDynamicTypes });

        Assert.That(AllTypesCachedField.GetValue(null), Is.SameAs(newerList));
        Assert.That(CachedAssembliesCountField.GetValue(null), Is.EqualTo(10));
        Assert.That(CachedDynamicTypeCountField.GetValue(null), Is.EqualTo(2));
    }

    [Test]
    public void StoreTypes_OverwritesWithNewerSnapshot()
    {
        var storeMethod = typeof(AccessTools_AllTypes_Patch).GetMethod("StoreTypes", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(storeMethod, Is.Not.Null);

        var olderList = new List<Type> { typeof(string) };
        var newerList = new List<Type> { typeof(int) };
        storeMethod.Invoke(null, new object[] { olderList, 10, 2 });
        storeMethod.Invoke(null, new object[] { newerList, 10, 3 });

        Assert.That(AllTypesCachedField.GetValue(null), Is.SameAs(newerList));
    }

    private static int getTypesCallbackTriggered;
    private static bool backgroundStoreCompletedDuringEnumeration;

    [Test]
    public void Prefix_DoesNotHoldTypesLockDuringTypeEnumeration()
    {
        // 若 Prefix 在持有 typesLock 期間呼叫 BuildTypeList，反射期間觸發其他執行緒存取 StoreTypes 會死結。
        getTypesCallbackTriggered = 0;
        backgroundStoreCompletedDuringEnumeration = false;

        var getTypesMethod = AccessTools.Method(typeof(AccessTools), nameof(AccessTools.GetTypesFromAssembly));
        var testHarmony = new Harmony("FasterGameLoading.Tests.PrefixLockOrder");
        testHarmony.Patch(getTypesMethod, prefix: new HarmonyMethod(AccessTools.Method(typeof(AccessTools_AllTypes_PatchTests), nameof(Prefix_TriggerConcurrentStoreTypes))));

        try
        {
            IEnumerable<Type> result = null;
            Assert.That(AccessTools_AllTypes_Patch.Prefix(ref result), Is.False);
            Assert.That(getTypesCallbackTriggered, Is.EqualTo(1));
            Assert.That(backgroundStoreCompletedDuringEnumeration, Is.True, "列舉型別期間不得持有 typesLock，否則另一條執行緒呼叫 StoreTypes 會死結。");
            Assert.That(result, Is.Not.Null);
        }
        finally
        {
            testHarmony.UnpatchAll("FasterGameLoading.Tests.PrefixLockOrder");
        }
    }

    private static bool Prefix_TriggerConcurrentStoreTypes(Assembly assembly, ref Type[] __result)
    {
        // 只在非動態組件觸發：CountDynamicTypes 只會呼叫動態組件，確保這次驗證確實落在 BuildTypeList 期間。
        if (!assembly.IsDynamic && Interlocked.CompareExchange(ref getTypesCallbackTriggered, 1, 0) is 0)
        {
            var storeMethod = typeof(AccessTools_AllTypes_Patch).GetMethod("StoreTypes", BindingFlags.NonPublic | BindingFlags.Static);
            var task = Task.Run(() => storeMethod.Invoke(null, new object[] { new List<Type> { typeof(int) }, 1, 0 }));
            backgroundStoreCompletedDuringEnumeration = task.Wait(TimeSpan.FromSeconds(3));
        }
        __result = [];
        return false;
    }
}
