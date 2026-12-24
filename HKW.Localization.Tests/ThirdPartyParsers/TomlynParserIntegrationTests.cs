using System.Text;
using HKW.Localization.Parsing;
using Tomlyn;
using Tomlyn.Model;

namespace HKW.Localization.Tests.ThirdPartyParsers;

/// <summary>
/// Tomlyn (TOML) 解析器集成测试
/// </summary>
[TestClass]
public sealed class TomlynParserIntegrationTests
{
    private sealed class TomlynLanguagePackParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".toml"];

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            var model = TomlSerializer.Deserialize<TomlTable>(content)
                ?? throw new InvalidDataException("TOML localization document cannot be empty.");
            return LanguagePackFlattener.FromNestedDictionary(
                model,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }
    }

    [TestMethod]
    public void Tomlyn_DirectoryHotReload_PluralTemplatesAndStrongTypes_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocTomlyn_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var tomlPath = Path.Combine(tempDir, "de-DE.toml");
            File.WriteAllText(
                tomlPath,
                """
                ["$meta"]
                code = "de-DE"
                nativeName = "Deutsch"
                englishName = "German"
                isRtl = false

                [Common]
                Save = "Speichern"
                FoundItems = "{0} Elemente gefunden"
                FilePlural = "{0, plural, =0{Keine Dateien} one{1 Datei} other{# Dateien}}"

                [Nav]
                Home = "Startseite"
                """,
                Encoding.UTF8
            );

            var manager = new LocalizationManager();
            using var changedSignal = new ManualResetEventSlim(false);
            manager.GetScope(TestLang.ScopeName).CultureChanged += (_, _) => changedSignal.Set();

            using var provider = manager.RegisterDirectory(
                TestLang.ScopeName,
                tempDir,
                new TomlynLanguagePackParser(),
                priority: 100,
                enableHotReload: true
            );
            using var lang = TestLang.Create(manager);

            manager.SetCulture("de-DE");
            Assert.AreEqual("Speichern", lang.Common_Save);
            Assert.AreEqual("Startseite", lang.Nav_Home);
            Assert.AreEqual("7 Elemente gefunden", lang.Format_Common_FoundItems(7));
            Assert.AreEqual("Keine Dateien", lang.Format_Common_FilePlural(0));
            Assert.AreEqual("1 Datei", lang.Format_Common_FilePlural(1));
            Assert.AreEqual("4 Dateien", lang.Format_Common_FilePlural(4));

            // 热更新 TOML 文件验证自动重载生效
            changedSignal.Reset();
            File.WriteAllText(
                tomlPath,
                """
                ["$meta"]
                code = "de-DE"
                nativeName = "Deutsch"

                [Common]
                Save = "Jetzt speichern"
                """,
                Encoding.UTF8
            );

            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected hot reload for Tomlyn TOML directory provider."
            );
            Assert.AreEqual("Jetzt speichern", lang.Common_Save);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
