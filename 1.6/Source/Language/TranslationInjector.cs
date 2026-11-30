using System;
using System.Collections.Generic;
using System.IO;
using Verse;

namespace FasterGameLoading
{
    internal static class TranslationInjector
    {
        /// <summary>
        /// 手動注入來自 1.6/LanguageData/ 資料夾的翻譯 Key。
        ///
        /// 此模組設定為先於 Core 載入；原版 LoadedLanguage.LoadMetadata 會採用載入順序中第一個
        /// 含有該語言資料夾的模組來讀 LanguageInfo.xml。若將翻譯放在原版自動掃描的 Languages/，
        /// 便會讀到本模組沒有 LanguageInfo.xml 的資料夾，退回預設的 LanguageWorker 並破壞大小寫規則。
        ///
        /// 為了避免這個問題，我們將 Languages/ 重新命名為 1.6/LanguageData/（RimWorld 不會自動載入此資料夾），
        /// 由 Startup.Postfix 呼叫此方法注入翻譯。其餘行為盡量比照原版：
        /// 目前語言與預設語言（英文）各自注入對應資料夾，缺少的 Key 由原版 Translate() 逐一退回預設語言。
        /// </summary>
        internal static void InjectTranslations()
        {
            try
            {
                var rootDir = LoadedModManager.GetMod<FasterGameLoadingMod>()?.Content?.RootDir;
                if (rootDir == null)
                    return;

                var languageDataDir = Path.Combine(rootDir, "1.6", "LanguageData");
                if (!Directory.Exists(languageDataDir))
                    return;

                InjectInto(LanguageDatabase.activeLanguage, LanguageDatabase.defaultLanguage, languageDataDir);
            }
            // 刻意拆成兩個 catch 而非 catch-when：Harmony 無法 patch 含例外篩選器的方法（遊戲內 Mono 與測試皆然）
            catch (IOException ex)
            {
                FGLLog.Error("Error injecting translations:", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                FGLLog.Error("Error injecting translations:", ex);
            }
        }

        // 注入目前語言；預設語言不同時也注入，讓原版 Translate() 能逐一退回。
        internal static void InjectInto(LoadedLanguage activeLanguage, LoadedLanguage defaultLanguage, string languageDataDir)
        {
            InjectInto(activeLanguage, languageDataDir);
            if (defaultLanguage != activeLanguage)
                InjectInto(defaultLanguage, languageDataDir);
        }

        // 比照原版 LoadedLanguage.AllDirectories：語言資料夾先找 folderName，再找 legacyFolderName；Keyed 底下的子資料夾一併載入。
        internal static void InjectInto(LoadedLanguage language, string languageDataDir)
        {
            if (language == null)
                return;

            foreach (var folderName in new[] { language.folderName, language.LegacyFolderName })
            {
                if (folderName.NullOrEmpty())
                    continue;

                var languageDir = Path.Combine(languageDataDir, folderName);
                if (!Directory.Exists(languageDir))
                    continue;

                var keyedDir = Path.Combine(languageDir, "Keyed");
                if (Directory.Exists(keyedDir))
                {
                    foreach (var xmlFile in Directory.GetFiles(keyedDir, "*.xml", SearchOption.AllDirectories))
                    {
                        LoadKeyedTranslationsFromFile(xmlFile, language);
                    }
                }
                return;
            }
        }

        // 直接以原版 DirectXmlLoaderSimple.ValuesFromXmlFile 解析（\n 跳脫、佔位值、重複 Key 與解析錯誤皆比照原版），
        // 不再暫時替換 language.keyedReplacements，避免重入時讀到空字典；此方法直接寫入非執行緒安全的字典，須在主執行緒呼叫。
        internal static void LoadKeyedTranslationsFromFile(string filePath, LoadedLanguage language)
        {
            string contents;
            // 個別捕捉讀取例外，避免單一無法讀取的翻譯檔案中斷整批注入
            try
            {
                contents = File.ReadAllText(filePath);
            }
            catch (Exception ex)
            {
                FGLLog.Warning($"Failed to load translation file (skipped): {filePath}\n{ex.Message}");
                return;
            }

            var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
            var lineNumbers = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                foreach (var item in DirectXmlLoaderSimple.ValuesFromXmlFile(contents))
                {
                    if (parsed.ContainsKey(item.key))
                    {
                        language.loadErrors?.Add($"Duplicate keyed translation key: {item.key} in language {language.folderName}");
                        continue;
                    }
                    parsed.Add(item.key, item.value);
                    lineNumbers.Add(item.key, item.lineNumber);
                }
            }
            catch (Exception ex)
            {
                // 比照原版：記入 loadErrors 並標記解析錯誤，整個檔案不注入
                language.loadErrors?.Add($"Exception loading from translation file {filePath}: {ex}");
                language.anyKeyedReplacementsXmlParseError = true;
                language.lastKeyedReplacementsXmlParseErrorInFile = Path.GetFileName(filePath);
                return;
            }

            var fileName = Path.GetFileName(filePath);
            // 注入發生在其他模組載入之後，只補上不存在的 Key，等同原版「後載入者優先」
            foreach (var pair in parsed)
            {
                if (language.keyedReplacements.ContainsKey(pair.Key))
                    continue;

                string text = pair.Value; // ValuesFromXmlFile 已處理 \n 跳脫
                var replacement = new LoadedLanguage.KeyedReplacement
                {
                    key = pair.Key,
                    value = text,
                    fileSource = fileName,
                    fileSourceFullPath = filePath,
                    fileSourceLine = lineNumbers[pair.Key],
                };
                if (string.Equals(text, "TODO", StringComparison.Ordinal))
                {
                    replacement.isPlaceholder = true;
                    replacement.value = string.Empty;
                }
                language.keyedReplacements[pair.Key] = replacement;
            }
        }
    }
}
