using HarmonyLib;
using NUnit.Framework;

namespace FasterGameLoading.Tests.Core;
/// <summary>
/// FasterGameLoadingMod 的 UI 與設定委派測試。
/// </summary>
[TestFixture]
public class FasterGameLoadingModTests
{
    [Test]
    public void SettingsCategory_ReturnsTranslatedCategory()
    {
        var mod = (FasterGameLoadingMod)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FasterGameLoadingMod));
        var category = mod.SettingsCategory();
        Assert.That(category, Is.Not.Null);
    }

    [Test]
    public void DoSettingsWindowContents_CallsSettings()
    {
        var mod = (FasterGameLoadingMod)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FasterGameLoadingMod));
        var method = AccessTools.Method(typeof(FasterGameLoadingSettings), nameof(FasterGameLoadingSettings.DoSettingsWindowContents));
        var testHarmony = new Harmony("test.mod.dosettings");
        testHarmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(FasterGameLoadingModTests), nameof(Prefix_DoSettingsStub))));
        try
        {
            mod.DoSettingsWindowContents(new UnityEngine.Rect(0, 0, 100, 100));
            Assert.That(calledSettingsWindow, Is.True);
        }
        finally
        {
            testHarmony.Unpatch(method, HarmonyPatchType.Prefix, testHarmony.Id);
            calledSettingsWindow = false;
        }
    }

    private static bool calledSettingsWindow;
    private static bool Prefix_DoSettingsStub()
    {
        calledSettingsWindow = true;
        return false;
    }
}
