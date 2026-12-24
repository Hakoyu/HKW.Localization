using System.Text;
using HKW.Localization.Parsing;
using YamlDotNet.Serialization;

namespace HKW.Localization.Tests.ThirdPartyParsers;

/// <summary>
/// YamlDotNet (YAML) 解析器集成测试
/// </summary>
[TestClass]
public sealed class YamlDotNetParserIntegrationTests
{
    private sealed class YamlDotNetLanguagePackParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".yaml", ".yml"];
        private readonly IDeserializer _deserializer = new DeserializerBuilder().Build();

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            var root = _deserializer.Deserialize<Dictionary<string, object?>>(content);
            if (root is null)
                throw new InvalidDataException("YAML localization document cannot be empty.");

            // YamlDotNet 无类型标量默认反序列化为 string (如 isRtl: true -> "true"), 在顶层 $meta 中规范化布尔值
            if (
                root.TryGetValue("$meta", out var metaObj)
                && metaObj is IDictionary<object, object> yamlMeta
                && yamlMeta.TryGetValue("isRtl", out var rtlRaw)
                && rtlRaw is string rtlText
                && bool.TryParse(rtlText, out var parsedBool)
            )
            {
                yamlMeta["isRtl"] = parsedBool;
            }

            return LanguagePackFlattener.FromNestedObject(
                root,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }
    }

    [TestMethod]
    public void YamlDotNet_NestedObjectKeyDictionaries_RtlMetadataAndSingleFileProvider_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocYaml_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var yamlPath = Path.Combine(tempDir, "ar-SA.yml");
            File.WriteAllText(
                yamlPath,
                """
                $meta:
                  code: ar-SA
                  nativeName: العربية
                  englishName: Arabic
                  isRtl: true
                Common:
                  Save: حفظ
                  FoundItems: "تم العثور على {0} عنصر"
                Nav:
                  Settings: الإعدادات
                """,
                Encoding.UTF8
            );

            var manager = new LocalizationManager();
            using var provider = manager.RegisterFile(
                TestLang.ScopeName,
                yamlPath,
                priority: 100,
                parser: new YamlDotNetLanguagePackParser(),
                enableHotReload: false
            );
            using var lang = TestLang.Create(manager);

            manager.SetCulture("ar-SA");
            Assert.IsTrue(manager.CurrentLanguageMetadata?.IsRightToLeft);
            Assert.AreEqual("العربية", manager.CurrentLanguageMetadata?.NativeName);
            Assert.AreEqual("حفظ", lang.Common_Save);
            Assert.AreEqual("الإعدادات", lang.Nav_Settings);
            Assert.AreEqual("تم العثور على 3 عنصر", lang.Format_Common_FoundItems(3));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
