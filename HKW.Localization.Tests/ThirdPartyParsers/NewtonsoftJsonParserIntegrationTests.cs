using HKW.Localization.Parsing;
using HKW.Localization.Providers;
using Newtonsoft.Json.Linq;

namespace HKW.Localization.Tests.ThirdPartyParsers;

/// <summary>
/// Newtonsoft.Json (JSON / JS 风格宽松 JSON) 解析器集成测试
/// </summary>
[TestClass]
public sealed class NewtonsoftJsonParserIntegrationTests
{
    private sealed class NewtonsoftJsonLanguagePackParser : ILanguagePackParser
    {
        private static readonly string[] Extensions = [".json"];

        public IReadOnlyList<string> FileExtensions => Extensions;

        public LanguagePack Parse(
            string content,
            string fallbackCultureCode,
            bool isExternal,
            Action<string>? metadataWarningReporter = null
        )
        {
            var jObject = JObject.Parse(content);
            return LanguagePackFlattener.FromNestedObject(
                EnumerateJObject(jObject),
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        }

        private static Dictionary<string, object?> EnumerateJObject(JObject obj)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var prop in obj.Properties())
            {
                dict[prop.Name] =
                    prop.Value.Type == JTokenType.Object
                        ? EnumerateJObject((JObject)prop.Value)
                        : prop.Value;
            }
            return dict;
        }
    }

    [TestMethod]
    public void NewtonsoftJson_JValueUnwrapping_AndNonStringLeafRejection_ShouldWork()
    {
        var parser = new NewtonsoftJsonLanguagePackParser();
        var manager = new LocalizationManager();
        var memory = new MemoryLocalizationProvider(TestLang.ScopeName).LoadFromText(
            """
            {
              // Newtonsoft.Json supports JS-style comments and unquoted properties
              '$meta': {
                code: 'es-ES',
                nativeName: 'Español',
                isRtl: false
              },
              Common: {
                Save: 'Guardar',
                Summary: 'Éxito {0} / Fallo {1}'
              }
            }
            """,
            fallbackCultureCode: "es",
            parser: parser
        );

        manager.RegisterProvider(memory);
        using var lang = TestLang.Create(manager);

        manager.SetCulture("es-ES");
        Assert.AreEqual("Guardar", lang.Common_Save);
        Assert.AreEqual("Éxito 8 / Fallo 2", lang.Format_Common_Summary(8, 2));

        // JValue 整数叶子绝不能被隐式 ToString 当作字符串放行, 必须抛出 InvalidDataException
        Assert.ThrowsExactly<InvalidDataException>(() =>
            parser.Parse("""{ "Common": { "Save": 12345 } }""", "es-ES", isExternal: true)
        );
    }
}
