#if NET10_0_OR_GREATER
using System.Text;
using HKW.Localization.Providers;
using REDox;
using REDox.Cbor;
using REDox.Ini;
using REDox.Json;
using REDox.MessagePack;
using REDox.Toml;

namespace HKW.Localization.Tests.ThirdPartyParsers;

/// <summary>
/// CAPCOM RE:Dox (JSON5 / INI / TOML / CBOR / MessagePack / DOX) 解析器与跨格式 Token DOM 集成测试
/// </summary>
[TestClass]
public sealed class CapcomRedoxParserIntegrationTests
{
    /// <summary>
    /// 基于 CAPCOM RE:Dox 统一 64-bit Token DOM (DElement) 的零中间对象树转换器:
    /// JSON / JSON5 / INI / TOML / CBOR / MessagePack / DOX 共享同一套 Token IR 遍历逻辑直接生成 LanguagePack
    /// </summary>
    private static class RedoxTokenDomPackConverter
    {
        public static LanguagePack FromRootElement(
            DElement root,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter
        )
        {
            if (root.Token.Type != DTokenType.Map)
                throw new InvalidDataException("RE:Dox localization root must be a map/object.");

            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            var code = fallbackCultureCode.Trim();
            var nativeName = code;
            string? englishName = null;
            var isRtl = false;
            string? parentCulture = null;

            var seenRoot = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in root.EnumerateObject())
            {
                var name = prop.Name;
                if (seenRoot.Add(name) is false)
                    throw new InvalidDataException($"Duplicate RE:Dox key '{name}'.");

                if (string.Equals(name, "$meta", StringComparison.Ordinal))
                {
                    ReadMetadata(
                        prop.Value,
                        ref code,
                        ref nativeName,
                        ref englishName,
                        ref isRtl,
                        ref parentCulture,
                        metadataWarningReporter
                    );
                    continue;
                }

                FlattenElement(name, prop.Value, entries);
            }

            return new LanguagePack(
                new LanguageMetadata(
                    code,
                    nativeName,
                    englishName,
                    isRtl,
                    parentCulture,
                    isExternal
                ),
                entries
            );
        }

        private static void ReadMetadata(
            DElement meta,
            ref string code,
            ref string nativeName,
            ref string? englishName,
            ref bool isRtl,
            ref string? parentCulture,
            Action<string>? metadataWarningReporter
        )
        {
            if (meta.Token.Type != DTokenType.Map)
            {
                metadataWarningReporter?.Invoke(
                    $"Invalid '$meta' token kind '{meta.Token.Kind}'; expected Map."
                );
                return;
            }

            foreach (var prop in meta.EnumerateObject())
            {
                var val = prop.Value;
                if (prop.NameEquals("code"))
                {
                    if (val.Token.Kind.IsStringEncoded && val.GetString() is { Length: > 0 } s)
                        code = s.Trim();
                }
                else if (prop.NameEquals("nativeName"))
                {
                    if (val.Token.Kind.IsStringEncoded && val.GetString() is { Length: > 0 } s)
                        nativeName = s.Trim();
                }
                else if (prop.NameEquals("englishName"))
                {
                    if (val.Token.Kind.IsStringEncoded && val.GetString() is { Length: > 0 } s)
                        englishName = s.Trim();
                }
                else if (prop.NameEquals("isRtl"))
                {
                    if (val.Token.Kind == DTokenKind.Boolean)
                        isRtl = val.GetBoolean();
                    else if (
                        val.Token.Kind.IsStringEncoded
                        && bool.TryParse(val.GetString(), out var parsedBool)
                    )
                        isRtl = parsedBool;
                    else
                        metadataWarningReporter?.Invoke(
                            $"Invalid '$meta.isRtl' token kind '{val.Token.Kind}'; expected Boolean."
                        );
                }
                else if (prop.NameEquals("parent"))
                {
                    if (val.Token.Kind.IsStringEncoded && val.GetString() is { Length: > 0 } s)
                        parentCulture = s.Trim();
                }
            }
        }

        private static void FlattenElement(
            string prefix,
            DElement element,
            Dictionary<string, string> entries
        )
        {
            if (element.Token.Kind.IsStringEncoded)
            {
                if (entries.ContainsKey(prefix))
                    throw new InvalidDataException(
                        $"Duplicate flattened localization key '{prefix}'."
                    );
                entries[prefix] = element.GetString() ?? string.Empty;
                return;
            }

            if (element.Token.Type == DTokenType.Map)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in element.EnumerateObject())
                {
                    var childName = child.Name;
                    if (seen.Add(childName) is false)
                        throw new InvalidDataException(
                            $"Duplicate RE:Dox key '{prefix}.{childName}'."
                        );

                    FlattenElement($"{prefix}.{childName}", child.Value, entries);
                }
                return;
            }

            throw new InvalidDataException(
                $"RE:Dox localization leaf '{prefix}' must be string or map, got '{element.Token.Kind}'."
            );
        }
    }

    private sealed class RedoxJson5LanguagePackParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".json5"];

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            using var doc = Json5Document.Parse(content);
            return RedoxTokenDomPackConverter.FromRootElement(
                doc.RootElement,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }
    }

    private sealed class RedoxIniLanguagePackParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".ini"];

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            using var doc = IniDocument.Parse(content);
            return RedoxTokenDomPackConverter.FromRootElement(
                doc.RootElement,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }
    }

    private sealed class RedoxTomlLanguagePackParser : ILanguagePackParser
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
            using var doc = TomlDocument.Parse(content);
            return RedoxTokenDomPackConverter.FromRootElement(
                doc.RootElement,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }
    }

    [TestMethod]
    public void CapcomRedox_Json5IniAndToml_SharedTokenDomAndHotReload_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocRedox_{Guid.NewGuid():N}");
        var json5Dir = Path.Combine(tempDir, "json5");
        var iniDir = Path.Combine(tempDir, "ini");
        Directory.CreateDirectory(json5Dir);
        Directory.CreateDirectory(iniDir);

        try
        {
            // 1. RE:Dox JSON5 (单引号, 无引号键, 块注释/行注释, 尾随逗号)
            var json5File = Path.Combine(json5Dir, "ja-JP.json5");
            File.WriteAllText(
                json5File,
                """
                {
                  // RE:Dox JSON5 language pack
                  $meta: {
                    code: 'ja-JP',
                    nativeName: '日本語 (RE:Dox JSON5)',
                    isRtl: false,
                  },
                  Common: {
                    Save: '保存 (JSON5)',
                    FoundItems: '{0} 件のアイテム',
                  },
                }
                """,
                Encoding.UTF8
            );

            // 2. RE:Dox INI ([Section] 自动映射为 Token DOM 子 Map, 如 [Common] Save = ... -> Common.Save)
            var iniFile = Path.Combine(iniDir, "ru-RU.ini");
            File.WriteAllText(
                iniFile,
                """
                ; RE:Dox INI language pack
                [$meta]
                code = ru-RU
                nativeName = Русский
                englishName = Russian

                [Common]
                Save = Сохранить
                FilePlural = {0, plural, one{# файл} few{# файла} many{# файлов} other{# файлов}}

                [Nav]
                Home = Главная
                """,
                Encoding.UTF8
            );

            // 3. RE:Dox TOML (通过 MemoryLocalizationProvider 从文本流导入)
            const string redoxToml =
                "# RE:Dox TOML language pack\n"
                + "[\"$meta\"]\n"
                + "code = \"fr-FR\"\n"
                + "nativeName = \"Français (RE:Dox TOML)\"\n\n"
                + "[Common]\n"
                + "Save = \"Enregistrer (RE:Dox)\"\n"
                + "Summary = \"Succès {0} / Échec {1}\"\n";

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var json5Provider = manager.RegisterDirectory(
                TestLang.ScopeName,
                json5Dir,
                new RedoxJson5LanguagePackParser(),
                priority: 100,
                enableHotReload: true
            );
            using var iniProvider = manager.RegisterFile(
                TestLang.ScopeName,
                iniFile,
                priority: 100,
                parser: new RedoxIniLanguagePackParser(),
                enableHotReload: false
            );
            var tomlMemory = new MemoryLocalizationProvider(
                TestLang.ScopeName,
                priority: 100
            ).LoadFromText(
                redoxToml,
                fallbackCultureCode: "fr",
                parser: new RedoxTomlLanguagePackParser()
            );
            manager.RegisterProvider(tomlMemory);

            using var lang = TestLang.Create(manager);

            // 验证 RE:Dox JSON5
            manager.SetCulture("ja-JP");
            Assert.AreEqual("保存 (JSON5)", lang.Common_Save);
            Assert.AreEqual("9 件のアイテム", lang.Format_Common_FoundItems(9));

            // 验证 RE:Dox INI + 俄语 CLDR 复数规则
            manager.SetCulture("ru-RU");
            Assert.AreEqual("Сохранить", lang.Common_Save);
            Assert.AreEqual("Главная", lang.Nav_Home);
            Assert.AreEqual("1 файл", lang.Format_Common_FilePlural(1));
            Assert.AreEqual("3 файла", lang.Format_Common_FilePlural(3));
            Assert.AreEqual("5 файлов", lang.Format_Common_FilePlural(5));

            // 验证 RE:Dox TOML
            manager.SetCulture("fr-FR");
            Assert.AreEqual("Enregistrer (RE:Dox)", lang.Common_Save);
            Assert.AreEqual("Succès 10 / Échec 0", lang.Format_Common_Summary(10, 0));

            // 验证 RE:Dox Mutable Token DOM 原地编辑并重新编码为 JSON5 后触发实时热重载
            using var changedSignal = new ManualResetEventSlim(false);
            manager.GetScope(TestLang.ScopeName).CultureChanged += (_, _) => changedSignal.Set();
            manager.SetCulture("ja-JP");
            changedSignal.Reset();

            using (
                var editableDoc = Json5Document.Parse(
                    File.ReadAllText(json5File, Encoding.UTF8),
                    options: new Json5DocumentOptions { PreserveTrivia = true }
                )
            )
            {
                editableDoc.RootElement.GetProperty("Common").AsObject()["Save"] =
                    "上書き保存 (RE:Dox Edited)";
                var updatedJson5 = Json5Document.EncodeToString(
                    editableDoc.RootElement,
                    new Json5WriteOptions { PreserveTrivia = true }
                );
                File.WriteAllText(json5File, updatedJson5, Encoding.UTF8);
            }

            Assert.IsTrue(
                changedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected hot-reload after RE:Dox Json5Document edit."
            );
            Assert.AreEqual("上書き保存 (RE:Dox Edited)", lang.Common_Save);
            Assert.IsEmpty(errors);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void CapcomRedox_BinaryFormats_CborMessagePackAndDox_CrossFormatTokenConversion_ShouldWork()
    {
        // 利用 RE:Dox 跨格式 Token IR 将 JSON5 语言包分别转码为 CBOR, MessagePack 与原生 DOX 二进制包, 再直接解析为 LanguagePack 注入运行时
        const string sourceJson5 = """
            {
              $meta: {
                code: 'ko-KR',
                nativeName: '한국어 (RE:Dox Binary)',
                isRtl: false,
              },
              Common: {
                Save: '저장 (Binary)',
                FoundItems: '{0}개 항목 발견',
              },
              Nav: {
                Home: '홈',
              },
            }
            """;

        byte[] cborBytes;
        byte[] msgPackBytes;
        byte[] doxBytes;
        using (var srcDoc = Json5Document.Parse(sourceJson5))
        {
            cborBytes = CborDocument.Encode(srcDoc.RootElement);
            msgPackBytes = MessagePackDocument.Encode(srcDoc.RootElement);
            doxBytes = DoxDocument.Encode(srcDoc.RootElement);
        }

        LanguagePack cborPack;
        using (var cborDoc = CborDocument.Parse(cborBytes))
        {
            cborPack = RedoxTokenDomPackConverter.FromRootElement(
                cborDoc.RootElement,
                "ko",
                isExternal: true,
                metadataWarningReporter: null
            );
        }

        LanguagePack msgPack;
        using (var mpDoc = MessagePackDocument.Parse(msgPackBytes))
        {
            msgPack = RedoxTokenDomPackConverter.FromRootElement(
                mpDoc.RootElement,
                "ko",
                isExternal: true,
                metadataWarningReporter: null
            );
        }

        LanguagePack doxPack;
        using (var doxDoc = DoxDocument.Parse(doxBytes))
        {
            doxPack = RedoxTokenDomPackConverter.FromRootElement(
                doxDoc.RootElement,
                "ko",
                isExternal: true,
                metadataWarningReporter: null
            );
        }

        Assert.AreEqual(cborPack.Entries["Common.Save"], msgPack.Entries["Common.Save"]);
        Assert.AreEqual(cborPack.Entries["Common.Save"], doxPack.Entries["Common.Save"]);
        Assert.AreEqual("홈", doxPack.Entries["Nav.Home"]);

        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider(TestLang.ScopeName).AddLanguage(doxPack)
        );
        using var lang = TestLang.Create(manager);

        manager.SetCulture("ko-KR");
        Assert.AreEqual("저장 (Binary)", lang.Common_Save);
        Assert.AreEqual("홈", lang.Nav_Home);
        Assert.AreEqual("15개 항목 발견", lang.Format_Common_FoundItems(15));
    }
}
#endif
