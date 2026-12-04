using System;
using Verse;

namespace FasterGameLoading;

/// <summary>
/// 判斷目前是否由 FGL 負責載入 Mod 貼圖（若 Graphics Settings+ 已啟用則完全讓開）。
/// mod 清單在遊戲執行期間不會改變，第一次查詢成功後就定案，
/// 貼圖補丁的熱路徑不必每張貼圖都查一次 ModsConfig。
/// </summary>
public static class TextureOwnership
{
    /// <summary>
    /// Graphics Settings+ 的 Harmony ID；FGL 的 LoadTexture 補丁排在它之前。
    /// </summary>
    public const string GraphicsSettingsHarmonyId = "com.telefonmast.graphicssettings.rimworld.mod";

    internal const string GraphicsSettingsPackageId = "Telefonmast.GraphicsSettings";

    private static bool? fglOwns;

    /// <summary>
    /// FGL 的降質快取與貼圖登記是否生效；Graphics Settings+ 啟用時為 false。
    /// </summary>
    public static bool FglOwnsTextureLoading
    {
        get
        {
            if (fglOwns is { } cached)
            {
                return cached;
            }
            bool owns;
            try
            {
                owns = !IsActiveIgnoringSteamSuffix(GraphicsSettingsPackageId);
            }
            catch (Exception)
            {
                // ModsConfig 尚未就緒：這次當作 FGL 自己載入，但不定案，下次再查。
                return true;
            }
            fglOwns = owns;
            return owns;
        }
    }

    /// <summary>
    /// 同一個 mod 同時有本機與 Workshop 副本時，Workshop 版的 PackageId 會帶 "_steam" 後綴，
    /// ModsConfig.IsActive 的精確比對會漏掉它；改以忽略後綴的查詢判斷。
    /// </summary>
    private static bool IsActiveIgnoringSteamSuffix(string packageId)
        => ModLister.GetActiveModWithIdentifier(packageId, ignorePostfix: true) != null;

    /// <summary>
    /// 測試用：直接指定是否由 FGL 擁有貼圖載入權；傳 null 回到自動偵測。
    /// </summary>
    internal static void OverrideForTests(bool? owns)
    {
        fglOwns = owns;
    }
}
