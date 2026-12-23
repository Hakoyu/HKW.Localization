using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using HKW.Localization.SourceGenerator;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.Tests.Generators;

[TestClass]
public class LocalizationSourceGeneratorTests
{
    [TestMethod]
    public void Generator_WhenSiblingFilesHaveMissingKeyOrPlaceholderMismatchOrOrphan_ShouldReportDiagnosticsWithLocations()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json", Scope = "Demo", ValidateSiblingFiles = true)]
            public partial class DemoLang;
            """;

        const string primaryJson = """
            {
              "$meta": { "code": "zh-Hans", "nativeName": "简体中文" },
              "Common": {
                "Ok": "确定",
                "Progress": "进度 {0}/{1}"
              }
            }
            """;

        const string brokenSiblingJson = """
            {
              "$meta": { "code": "en-US", "nativeName": "English" },
              "Common": {
                "Progress": "Progress {0}",
                "OldUnusedKey": "Legacy"
              }
            }
            """;

        var result = RunGenerator(
            sourceCode,
            [
                new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", primaryJson),
                new InMemoryAdditionalText(@"C:\fake\Lang\en-US.json", brokenSiblingJson),
            ]
        );

        var diagMap = result.Diagnostics.ToDictionary(d => d.Id, d => d);
        Assert.IsTrue(
            diagMap.ContainsKey("HKWLOC0003"),
            "Expected placeholder mismatch diagnostic HKWLOC0003."
        );
        Assert.IsTrue(
            diagMap.ContainsKey("HKWLOC0004"),
            "Expected missing key diagnostic HKWLOC0004."
        );
        Assert.IsTrue(
            diagMap.ContainsKey("HKWLOC0005"),
            "Expected orphan key diagnostic HKWLOC0005."
        );
        Assert.AreNotEqual(Location.None, diagMap["HKWLOC0003"].Location);
        Assert.AreNotEqual(Location.None, diagMap["HKWLOC0005"].Location);
        Assert.HasCount(1, result.GeneratedTrees);

        var generatedText = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(
            generatedText.Contains(
                "public string Format_Common_Progress(object? arg0, object? arg1)"
            )
        );
        Assert.IsTrue(generatedText.Contains("/// 确定"));
        Assert.IsTrue(
            generatedText.Contains("LocalizationKeyRegistry.RegisterEnum<global::Demo.DemoLangKey>")
        );
    }

    [TestMethod]
    public void Generator_WhenJsonIsInvalidOrHasDuplicateKeyOrUnterminatedComment_ShouldReportHkwLoc0001()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public partial class BadLang;
            """;

        var invalidCases = new[]
        {
            """{ "Broken": 12345 }""",
            """{ "Dup": "a", "Dup": "b" }""",
            """{ /* unterminated comment "A": "b" }""",
            """{ "$meta": { "bad": truexyz }, "A": "b" }""",
        };

        foreach (var json in invalidCases)
        {
            var result = RunGenerator(
                sourceCode,
                [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", json)]
            );

            var diag = result.Diagnostics.FirstOrDefault(d => d.Id == "HKWLOC0001");
            Assert.IsNotNull(diag, $"Expected HKWLOC0001 for JSON: {json}");
            Assert.AreNotEqual(Location.None, diag.Location);
        }
    }

    [TestMethod]
    public void Generator_ShouldReportHkwLoc0002_0006_0007_0008_0009()
    {
        // HKWLOC0002 (标识符冲突 + 保留成员名) & HKWLOC0008 (超上限占位符)
        const string conflictSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public partial class ConflictLang;
            """;
        const string conflictJson = """
            {
              "A-B": "one",
              "A_B": "two",
              "Instance": "reserved",
              "TooMany": "Index {99}"
            }
            """;
        var conflictResult = RunGenerator(
            conflictSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", conflictJson)]
        );
        Assert.IsGreaterThanOrEqualTo(
            2,
            conflictResult.Diagnostics.Count(d => d.Id == "HKWLOC0002")
        );
        Assert.IsTrue(conflictResult.Diagnostics.Any(d => d.Id == "HKWLOC0008"));

        // HKWLOC0006 (主文件缺失)
        const string missingFileSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "not-found.json")]
            public partial class MissingFileLang;
            """;
        var missingResult = RunGenerator(missingFileSource, []);
        var missingDiag = missingResult.Diagnostics.FirstOrDefault(d => d.Id == "HKWLOC0006");
        Assert.IsNotNull(missingDiag);
        Assert.AreNotEqual(Location.None, missingDiag.Location);

        // HKWLOC0007 (非 partial / static / 泛型 / 嵌套类)
        const string invalidClassesSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public class NotPartialLang;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public static partial class StaticLang;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public partial class GenericLang<T>;
            public partial class Outer
            {
                [LocalizationClass(SourceFile = "zh-Hans.json")]
                public partial class NestedLang;
            }
            """;
        var invalidClassesResult = RunGenerator(
            invalidClassesSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", """{ "Ok": "确定" }""")]
        );
        Assert.AreEqual(4, invalidClassesResult.Diagnostics.Count(d => d.Id == "HKWLOC0007"));
        Assert.IsEmpty(invalidClassesResult.GeneratedTrees);

        // HKWLOC0007 (abstract partial class)
        const string abstractClassSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public abstract partial class AbstractLang;
            """;
        var abstractResult = RunGenerator(
            abstractClassSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", """{ "Ok": "确定" }""")]
        );
        Assert.AreEqual(1, abstractResult.Diagnostics.Count(d => d.Id == "HKWLOC0007"));
        Assert.IsEmpty(abstractResult.GeneratedTrees);

        // HKWLOC0009 (多个同名主文件歧义)
        const string ambiguousSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json")]
            public partial class AmbiguousLang;
            """;
        var ambiguousResult = RunGenerator(
            ambiguousSource,
            [
                new InMemoryAdditionalText(@"C:\fake\ModA\zh-Hans.json", """{ "Ok": "确定" }"""),
                new InMemoryAdditionalText(@"C:\fake\ModB\zh-Hans.json", """{ "Ok": "确定" }"""),
            ]
        );
        Assert.IsTrue(ambiguousResult.Diagnostics.Any(d => d.Id == "HKWLOC0009"));
    }

    [TestMethod]
    public void Generator_WhenKeyIsCSharpKeyword_ShouldEmitCompilableCodeWithoutIllegalFormatIdentifier()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json", Scope = "KeywordDemo")]
            public partial class KeywordLang;
            """;
        const string json = """
            {
              "class": "类 {0}",
              "event": "事件"
            }
            """;

        var compilation = CreateCompilation(sourceCode);
        var generator = new LocalizationSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", json)]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var genDiagnostics
        );

        Assert.IsEmpty(genDiagnostics);
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );

        var generatedText = driver.GetRunResult().GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generatedText.Contains("public string @class =>"));
        Assert.IsTrue(generatedText.Contains("public string Format_class(object? arg0) =>"));
        Assert.IsFalse(generatedText.Contains("Format_@class"));
    }

    [TestMethod]
    public void Generator_MsBuildPropertyMode_ShouldGenerateWithoutAttribute()
    {
        const string sourceCode = """
            namespace Demo;
            public class Dummy;
            """;
        const string json = """{ "Greeting": "Hello {0}" }""";

        var optionsProvider = new InMemoryAnalyzerConfigOptionsProvider(
            new Dictionary<string, string>
            {
                ["build_property.HkwLocalizationPrimaryFile"] = "en-US.json",
                ["build_property.HkwLocalizationNamespace"] = "MyApp.I18n",
                ["build_property.HkwLocalizationClassName"] = "AppText",
                ["build_property.HkwLocalizationScope"] = "AppScope",
                ["build_property.HkwLocalizationKeyEnumName"] = "AppTextKey",
            }
        );

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en-US.json", json)],
            optionsProvider
        );

        Assert.IsEmpty(result.Diagnostics);
        Assert.HasCount(1, result.GeneratedTrees);
        var generated = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("namespace MyApp.I18n"));
        Assert.IsTrue(generated.Contains("public enum AppTextKey"));
        Assert.IsTrue(generated.Contains("public partial class AppText"));
        Assert.IsTrue(generated.Contains("public const string ScopeName = \"AppScope\";"));
    }

    [TestMethod]
    public void Generator_IncrementalCaching_ShouldHitCacheOnUnrelatedSyntaxEdit()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "zh-Hans.json", Scope = "CacheDemo")]
            public partial class CacheLang;
            """;
        const string json = """{ "Common": { "Save": "保存" } }""";

        var secondRun = TestHelper.VerifyIncrementalCaching<LocalizationSourceGenerator>(
            sources: [sourceCode],
            trackedStepNames: ["LocalizationCodeGen", "LocalizationDiagnostics"],
            additionalReferences: GetLocalizationReferences(),
            checkObjectGraphForRoslynTypes: true,
            verifySameTreeEdit: true,
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", json)],
            requireCachedOutputs: true
        );

        Assert.HasCount(1, secondRun.GeneratedTrees);
    }

    [TestMethod]
    public void Generator_ShouldEscapeUnicodeLineSeparatorsAndUseGlobalQualifiedFrameworkTypes()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo
            {
                [LocalizationClass(SourceFile = "zh-Hans.json")]
                public partial class SafeLang;
                public class LocalizationManager { }
            }
            """;
        const string json = """{ "Line": "A\u2028B\u2029C" }""";

        var compilation = CreateCompilation(sourceCode);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\zh-Hans.json", json)]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics
        );

        Assert.IsEmpty(generatorDiagnostics);
        Assert.IsEmpty(
            outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error),
            string.Join(
                Environment.NewLine,
                outputCompilation
                    .GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString())
            )
        );

        var generated = driver.GetRunResult().GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("\\u2028"));
        Assert.IsTrue(generated.Contains("\\u2029"));
        Assert.IsTrue(generated.Contains("global::HKW.Localization.LocalizationManager"));
        Assert.IsTrue(generated.Contains("public string GetText(global::Demo.SafeLangKey key)"));
    }

    [TestMethod]
    public void Generator_ShouldRejectMsBuildInvalidIdentifiersAndStrictJsonMeta()
    {
        const string sourceCode = "namespace Demo; public class Dummy;";
        var optionsProvider = new InMemoryAnalyzerConfigOptionsProvider(
            new Dictionary<string, string>
            {
                ["build_property.HkwLocalizationPrimaryFile"] = "en-US.json",
                ["build_property.HkwLocalizationClassName"] = "123Bad",
            }
        );
        var result = RunGenerator(
            sourceCode,
            [
                new InMemoryAdditionalText(
                    @"C:\fake\Lang\en-US.json",
                    """{ "$meta": { "code": 1, "broken": true "missingComma": false }, "Key": "Value" }"""
                ),
            ],
            optionsProvider
        );

        Assert.IsTrue(result.Diagnostics.Any(d => d.Id == "HKWLOC0007"));
        Assert.IsFalse(result.GeneratedTrees.Any());
    }

    [TestMethod]
    public void Generator_DefaultSourceFile_ShouldMatchAttributeDefaultEnJson()
    {
        Assert.AreEqual("en.json", new LocalizationClassAttribute().SourceFile);

        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass]
            public partial class DefaultFileLang;
            """;

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Hello": "World" }""")]
        );

        Assert.IsEmpty(result.Diagnostics);
        Assert.HasCount(1, result.GeneratedTrees);
        var generated = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("public string Hello =>"));
    }

    [TestMethod]
    public void Generator_ReservedInstanceMethodsAndFormatMethodCollision_ShouldReportHkwLoc0002AndCompile()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class CollisionLang;
            """;
        const string json = """
            {
              "GetText": "reserved1",
              "FormatText": "reserved2",
              "ObserveText": "reserved3",
              "ObserveFormatText": "reserved4",
              "Greeting": "Hello {0}",
              "Format_Greeting": "collides with generated Format_Greeting method",
              "Format_Welcome": "defined before Welcome",
              "Welcome": "Welcome {0}",
              "Safe": "OK"
            }
            """;

        var compilation = CreateCompilation(sourceCode);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var genDiagnostics
        );

        Assert.AreEqual(6, genDiagnostics.Count(d => d.Id == "HKWLOC0002"));
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );
    }

    [TestMethod]
    public void Generator_InvalidBracesAndMalformedPluralTemplates_ShouldReportHkwLoc0008()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class TemplateErrorLang;
            """;
        const string json = """
            {
              "StrayOpen": "Hello { world",
              "StrayClose": "Hello } world",
              "NamedToken": "Hello {name}",
              "UnclosedPlural": "{0, plural, one{1 item}",
              "EmptyPlural": "{0, plural, }",
              "BrokenInsidePlural": "{0, plural, one{bad {abc}} other{#}}",
              "ValidEscaped": "{{literal}} {0, plural, one{{{{0}}}} other{# items}}",
              "ValidAligned": "{0,-10:N2}"
            }
            """;

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.AreEqual(6, result.Diagnostics.Count(d => d.Id == "HKWLOC0008"));
        var generated = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("Format_ValidEscaped(object? arg0)"));
        Assert.IsTrue(generated.Contains("Format_ValidAligned(object? arg0)"));
        Assert.IsFalse(generated.Contains("StrayOpen"));
    }

    [TestMethod]
    public void Generator_IncrementalCodeGen_ShouldRemainCachedWhenLeadingLinesShift()
    {
        const string source1 = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json", Scope = "ShiftDemo")]
            public partial class ShiftLang;
            """;
        const string source2 = """
            // Leading comment line 1
            // Leading comment line 2

            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json", Scope = "ShiftDemo")]
            public partial class ShiftLang;
            """;
        const string json = """{ "Common": { "Save": "Save" } }""";

        var compilation1 = CreateCompilation(source1);
        var generator = new LocalizationSourceGenerator().AsSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true
            )
        );

        driver = driver.RunGenerators(compilation1);

        var tree1 = compilation1.SyntaxTrees.First();
        var tree2 = CSharpSyntaxTree.ParseText(source2, path: tree1.FilePath);
        var compilation2 = compilation1.ReplaceSyntaxTree(tree1, tree2);

        driver = driver.RunGenerators(compilation2);
        var secondRun = driver.GetRunResult().Results[0];

        Assert.IsTrue(
            secondRun.TrackedSteps.TryGetValue("LocalizationCodeGen", out var codeGenSteps)
        );
        foreach (var output in codeGenSteps.SelectMany(s => s.Outputs))
        {
            Assert.AreEqual(
                IncrementalStepRunReason.Cached,
                output.Reason,
                "Expected code generation pipeline to remain cached when only class line numbers shift."
            );
        }
    }

    [TestMethod]
    public void Generator_NumericPrefixKeys_ShouldPreserveLeadingDigitAndCompile()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json", Scope = "NumDemo")]
            public partial class NumLang;
            """;
        const string json = """
            {
              "123": "OneTwoThree {0}",
              "223": "TwoTwoThree",
              "0_item": "ZeroItem"
            }
            """;

        var compilation = CreateCompilation(sourceCode);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var genDiagnostics
        );

        Assert.IsEmpty(genDiagnostics);
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );

        var generated = driver.GetRunResult().GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("public string _123 =>"));
        Assert.IsTrue(generated.Contains("public string Format__123(object? arg0) =>"));
        Assert.IsTrue(generated.Contains("public string _223 =>"));
        Assert.IsTrue(generated.Contains("public string _0_item =>"));
        Assert.IsTrue(generated.Contains("_allPropertiesChangedEventArgs"));
    }

    [TestMethod]
    public void Generator_AmbiguousPrimaryFiles_ShouldSelectDeterministicallyRegardlessOfInputOrder()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class DetLang;
            """;

        var fileA = new InMemoryAdditionalText(@"C:\fake\Alpha\en.json", """{ "From": "Alpha" }""");
        var fileB = new InMemoryAdditionalText(@"C:\fake\Beta\en.json", """{ "From": "Beta" }""");

        var resultAB = RunGenerator(sourceCode, [fileA, fileB]);
        var resultBA = RunGenerator(sourceCode, [fileB, fileA]);

        Assert.AreEqual(
            resultAB.GeneratedTrees[0].GetText().ToString(),
            resultBA.GeneratedTrees[0].GetText().ToString()
        );
        Assert.IsTrue(resultBA.GeneratedTrees[0].GetText().ToString().Contains("\"Alpha\""));
    }

    [TestMethod]
    public void Generator_FileLocalClassAndDuplicateKeyEnumName_ShouldReportHkwLoc0007AndAvoidCompileErrors()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            file partial class FileLocalLang;
            [LocalizationClass(SourceFile = "en.json", KeyEnumName = "SharedLangKey")]
            public partial class FirstLang;
            [LocalizationClass(SourceFile = "en.json", KeyEnumName = "SharedLangKey")]
            public partial class SecondLang;
            """;

        var compilation = CreateCompilation(sourceCode);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts:
            [
                new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }"""),
            ]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var genDiagnostics
        );

        Assert.AreEqual(2, genDiagnostics.Count(d => d.Id == "HKWLOC0007"));
        Assert.HasCount(1, driver.GetRunResult().GeneratedTrees);
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );
    }

    [TestMethod]
    public void Generator_BoundScopeReservedNameAndUnbalancedEscapedBracesInPlural_ShouldReportDiagnostics()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class EdgeLang;
            """;
        const string json = """
            {
              "BoundScope": "reserved",
              "BadEscapedPlural": "{0, plural, other{{{unclosed}}",
              "Good": "OK"
            }
            """;

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.AreEqual(1, result.Diagnostics.Count(d => d.Id == "HKWLOC0002"));
        Assert.AreEqual(1, result.Diagnostics.Count(d => d.Id == "HKWLOC0008"));
        var generated = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(
            generated.Contains(
                "public static global::HKW.Localization.ILocalizationScope Scope => Instance._scope;"
            )
        );
        Assert.IsTrue(
            generated.Contains(
                "public global::HKW.Localization.ILocalizationScope BoundScope => _scope;"
            )
        );
    }

    [TestMethod]
    public void Generator_MultipleTargetsSharingBrokenPrimaryJson_ShouldReportHkwLoc0001Once()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "broken.json")]
            public partial class BrokenA;
            [LocalizationClass(SourceFile = "broken.json")]
            public partial class BrokenB;
            """;

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\broken.json", """{ "Bad": 123 }""")]
        );

        Assert.AreEqual(1, result.Diagnostics.Count(d => d.Id == "HKWLOC0001"));
    }

    [TestMethod]
    public void Generator_PrivateFieldReservedNamesAndDuplicatePartialAttribute_ShouldReportDiagnosticsAndCompile()
    {
        const string reservedSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class FieldReservedLang;
            """;
        const string reservedJson = """
            {
              "_scope": "scope",
              "_canDispose": "dispose",
              "_cultureChangedHandler": "handler",
              "_allPropertiesChangedEventArgs": "args",
              "Safe": "OK"
            }
            """;

        var compilation = CreateCompilation(reservedSource);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", reservedJson)]
        );
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var genDiagnostics
        );

        Assert.AreEqual(4, genDiagnostics.Count(d => d.Id == "HKWLOC0002"));
        var compileErrors = outputCompilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );

        const string duplicatePartialSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class DupPartialLang { }
            [LocalizationClass(SourceFile = "en.json")]
            public partial class DupPartialLang { }
            """;

        var dupResult = RunGenerator(
            duplicatePartialSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }""")]
        );
        var dupDiag = dupResult.Diagnostics.SingleOrDefault(d => d.Id == "HKWLOC0007");
        Assert.IsNotNull(dupDiag);
        StringAssert.Contains(dupDiag.GetMessage(), "duplicate [LocalizationClass] declaration");
        Assert.HasCount(1, dupResult.GeneratedTrees);
    }

    [TestMethod]
    public void Generator_StrictPluralSelectorsMissingOtherAndNestedEscapedBraces_ShouldValidate()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class StrictPluralLang;
            """;
        const string json = """
            {
              "MissingOther": "{0, plural, =0{none} one{1 item}}",
              "InvalidSelector": "{0, plural, bogus{bad} other{ok}}",
              "InvalidExactSelector": "{0, plural, =abc{bad} other{ok}}",
              "NestedEscapedValid": "{0, plural, other{{1, plural, one{{{{1}}}} other{{{lit}} #}}}}",
              "NestedEscapedBroken": "{0, plural, other{{1, plural, other{{{unclosed}}}}}"
            }
            """;

        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.AreEqual(4, result.Diagnostics.Count(d => d.Id == "HKWLOC0008"));
        var generated = result.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("Format_NestedEscapedValid(object? arg0, object? arg1)"));
        Assert.IsFalse(generated.Contains("MissingOther"));
        Assert.IsFalse(generated.Contains("InvalidSelector"));
        Assert.IsFalse(generated.Contains("InvalidExactSelector"));
        Assert.IsFalse(generated.Contains("NestedEscapedBroken"));
    }

    [TestMethod]
    public void Generator_KeyMatchingKeyEnumName_PlusAlignment_DuplicatePluralAndSparsePlaceholders_ShouldReportDiagnostics()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json", KeyEnumName = "MyCustomKey")]
            public partial class CustomEnumLang;
            """;
        const string json = """
            {
              "MyCustomKey": "collides with key enum name",
              "PlusAlign": "Value: {0,+10}",
              "DupPluralCat": "{0, plural, one{a} one{b} other{c}}",
              "DupPluralNum": "{0, plural, =1{a} =1.0{b} other{c}}",
              "Sparse": "Only index {2}",
              "SingleQuotePlural": "{0, plural, other{prefix '{' and '}' and '' and '#' and #}}",
              "Safe": "OK"
            }
            """;

        var run = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [sourceCode],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.AreEqual(1, run.Diagnostics.Count(d => d.Id == "HKWLOC0002"));
        Assert.AreEqual(3, run.Diagnostics.Count(d => d.Id == "HKWLOC0008"));
        Assert.AreEqual(1, run.Diagnostics.Count(d => d.Id == "HKWLOC0010"));

        var compileErrors = run
            .OutputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );

        var generated = run.RunResult.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains("Format_SingleQuotePlural(object? arg0)"));
        Assert.IsTrue(
            generated.Contains("Format_Sparse(object? arg0, object? arg1, object? arg2)")
        );
    }

    [TestMethod]
    public void Generator_CSharp73LanguageVersion_GlobalNamespace_InternalClass_AndLeadingDotSlash_ShouldCompileCleanly()
    {
        const string sourceCode = """
            using HKW.Localization;
            [LocalizationClass(SourceFile = "./Lang/en.json", Scope = "GlobalCs73")]
            internal partial class GlobalCs73Lang { }
            """;
        const string json = """
            {
              "Common": {
                "Save": "Save",
                "Count": "{0, plural, one{1 item} other{# items}}"
              }
            }
            """;

        var cs73Options = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var run = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [sourceCode],
            additionalReferences: GetLocalizationReferences(),
            parseOptions: cs73Options,
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.IsEmpty(run.Diagnostics);
        Assert.HasCount(1, run.RunResult.GeneratedTrees);
        var generated = run.RunResult.GeneratedTrees[0].GetText().ToString();
        Assert.IsFalse(generated.Contains("#nullable enable"));
        Assert.IsFalse(generated.Contains("object?"));
        Assert.IsTrue(generated.Contains("internal enum GlobalCs73LangKey"));
        Assert.IsTrue(generated.Contains("internal partial class GlobalCs73Lang"));
        Assert.IsTrue(generated.Contains("global::GlobalCs73LangKey"));

        var compileErrors = run
            .OutputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );
    }

    [TestMethod]
    public void Generator_LeadingSlashInSourceFile_ShouldMatchPrimaryFile()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "/Lang/en.json")]
            public partial class SlashPathLang;
            """;
        var result = RunGenerator(
            sourceCode,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }""")]
        );
        Assert.IsEmpty(result.Diagnostics);
        Assert.HasCount(1, result.GeneratedTrees);

        // 极端输入 "./" 或 "/" 规范化后为空, 不应误匹配任何 JSON 文件, 应报告 HKWLOC0006
        const string degeneratePathSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "./")]
            public partial class DegeneratePathLang;
            """;
        var degenerateResult = RunGenerator(
            degeneratePathSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }""")]
        );
        Assert.IsTrue(degenerateResult.Diagnostics.Any(d => d.Id == "HKWLOC0006"));
        Assert.IsEmpty(degenerateResult.GeneratedTrees);
    }

    [TestMethod]
    public void Generator_CSharp73And8WithNet5Symbol_ShouldOmitModuleInitializerAndCompileCleanly()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo
            {
                [LocalizationClass(SourceFile = "en.json", Scope = "LangVersionGuard")]
                public partial class GuardedLang { }
            }
            """;
        const string json = """{ "Ok": "OK" }""";

        foreach (
            var (langVersion, expectModuleInit) in new[]
            {
                (LanguageVersion.CSharp7_3, false),
                (LanguageVersion.CSharp8, false),
                (LanguageVersion.CSharp9, true),
                (LanguageVersion.Latest, true),
            }
        )
        {
            var parseOptions = new CSharpParseOptions(
                langVersion,
                preprocessorSymbols: ["NET5_0_OR_GREATER"]
            );
            var run = TestHelper.RunGenerator<LocalizationSourceGenerator>(
                sources: [sourceCode],
                additionalReferences: GetLocalizationReferences(),
                parseOptions: parseOptions,
                additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
            );

            Assert.IsEmpty(run.Diagnostics, $"Unexpected generator diagnostics for {langVersion}");
            Assert.HasCount(1, run.RunResult.GeneratedTrees);
            var generated = run.RunResult.GeneratedTrees[0].GetText().ToString();
            Assert.AreEqual(
                expectModuleInit,
                generated.Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]"),
                $"ModuleInitializer mismatch for {langVersion}"
            );
            if (expectModuleInit is false)
            {
                Assert.IsTrue(
                    generated.Contains("static GuardedLang()"),
                    $"Static registration fallback missing for {langVersion}"
                );
                Assert.IsFalse(
                    generated.Contains("#if !NET5_0_OR_GREATER"),
                    $"Static registration fallback is still framework-gated for {langVersion}"
                );
            }
            Assert.IsTrue(generated.Contains("public static void RegisterKeyMapping()"));

            var compileErrors = run
                .OutputCompilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToArray();
            Assert.IsEmpty(
                compileErrors,
                $"{langVersion}: {string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))}"
            );
        }
    }

    [TestMethod]
    public void Generator_NelCharacterAndControlCharsInJson_ShouldEscapeAndPreserveRuntimeFallback()
    {
        const string sourceCode = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json", Scope = "Nel\u0085Scope")]
            public partial class NelLang { }
            """;
        const string json = """
            {
              "K\u0085Name": "LineA\u0085LineB\u0007End"
            }
            """;

        var run = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [sourceCode],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );

        Assert.IsEmpty(run.Diagnostics);
        Assert.HasCount(1, run.RunResult.GeneratedTrees);
        var generated = run.RunResult.GeneratedTrees[0].GetText().ToString();
        Assert.IsTrue(generated.Contains(@"\u0085"));
        Assert.IsFalse(generated.Contains("\u0007"));

        var compileErrors = run
            .OutputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            compileErrors,
            string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
        );

        // 验证生成字符串字面量在语义上仍完整保留原始 U+0085 字符
        Assert.IsTrue(generated.Contains("\"LineA\\u0085LineB"));
        Assert.IsTrue(generated.Contains("ScopeName = \"Nel\\u0085Scope\""));
    }

    [TestMethod]
    public void Generator_CrossClassAndEnumCollision_AndValueReservedEnumMember_ShouldReportDiagnosticsAndCompile()
    {
        const string json = """{ "Ok": "OK" }""";

        // 1. 同命名空间内 Lang 的默认枚举 LangKey 与另一声明类 LangKey 冲突 (正向与反向声明顺序均应报 HKWLOC0007 且无 CS0101)
        const string forwardCollision = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class Lang { }
            [LocalizationClass(SourceFile = "en.json")]
            public partial class LangKey { }
            """;
        const string reverseCollision = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class LangKey { }
            [LocalizationClass(SourceFile = "en.json")]
            public partial class Lang { }
            """;

        foreach (var source in new[] { forwardCollision, reverseCollision })
        {
            var run = TestHelper.RunGenerator<LocalizationSourceGenerator>(
                sources: [source],
                additionalReferences: GetLocalizationReferences(),
                additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
            );
            Assert.IsTrue(run.Diagnostics.Any(d => d.Id == "HKWLOC0007"));
            Assert.HasCount(1, run.RunResult.GeneratedTrees);
            var compileErrors = run
                .OutputCompilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToArray();
            Assert.IsEmpty(
                compileErrors,
                string.Join(Environment.NewLine, compileErrors.Select(e => e.ToString()))
            );
        }

        // 2. 不同命名空间内同名类/枚举合法, 不应误报冲突
        const string distinctNamespaces = """
            using HKW.Localization;
            namespace DemoA
            {
                [LocalizationClass(SourceFile = "en.json")]
                public partial class Lang { }
            }
            namespace DemoB
            {
                [LocalizationClass(SourceFile = "en.json")]
                public partial class LangKey { }
            }
            """;
        var distinctRun = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [distinctNamespaces],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );
        Assert.IsEmpty(distinctRun.Diagnostics);
        Assert.HasCount(2, distinctRun.RunResult.GeneratedTrees);

        // 普通源码类型也会占用同一命名空间中的类型名, 不得生成同名键枚举
        const string existingUserType = """
            using HKW.Localization;
            namespace Demo;
            public sealed class ExistingKey { }
            [LocalizationClass(SourceFile = "en.json", KeyEnumName = "ExistingKey")]
            public partial class UserTypeConflictLang { }
            """;
        var existingUserTypeRun = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [existingUserType],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts: [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", json)]
        );
        Assert.IsTrue(existingUserTypeRun.Diagnostics.Any(d => d.Id == "HKWLOC0007"));
        Assert.IsEmpty(existingUserTypeRun.RunResult.GeneratedTrees);
        Assert.IsEmpty(
            existingUserTypeRun
                .OutputCompilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToArray()
        );

        // 3. 主文件包含枚举保留成员 "value__" 时应报告 HKWLOC0002 并跳过该键, 避免产生 CS0076
        const string valueReservedSource = """
            using HKW.Localization;
            namespace Demo;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class ValueReservedLang { }
            """;
        var valueReservedRun = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [valueReservedSource],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts:
            [
                new InMemoryAdditionalText(
                    @"C:\fake\Lang\en.json",
                    """{ "value__": "Bad", "ValidKey": "Good" }"""
                ),
            ]
        );
        Assert.IsTrue(valueReservedRun.Diagnostics.Any(d => d.Id == "HKWLOC0002"));
        Assert.HasCount(1, valueReservedRun.RunResult.GeneratedTrees);
        var valueCompileErrors = valueReservedRun
            .OutputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            valueCompileErrors,
            string.Join(Environment.NewLine, valueCompileErrors.Select(e => e.ToString()))
        );
    }

    [TestMethod]
    public void MsBuildTargets_HkwLocalizationDirectoryAndCustomMetadata_ShouldPreserveMetadataAndBuild()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocMsBuild_{Guid.NewGuid():N}");
        var langDir = Path.Combine(tempDir, "Lang");
        Directory.CreateDirectory(langDir);

        try
        {
            var coreDll = typeof(LocalizationManager).Assembly.Location;
            var genDll = typeof(LocalizationSourceGenerator).Assembly.Location;
            var targetsFile = Path.Combine(
                FindRepoRoot(),
                "HKW.Localization",
                "buildTransitive",
                "HKW.Localization.targets"
            );

            File.WriteAllText(Path.Combine(langDir, "en.json"), """{ "Hello": "Hello {0}" }""");
            File.WriteAllText(Path.Combine(langDir, "zh-Hans.json"), """{ "Hello": "你好 {0}" }""");
            File.WriteAllText(
                Path.Combine(tempDir, "Verify.cs"),
                """
                namespace MsBuildVerify;
                public static class Probe
                {
                    public static string Read() => MyLang.Instance.Format_Hello("World");
                }
                """
            );

            var targetFramework =
#if NET10_0_OR_GREATER
                "net10.0";
#else
                "net8.0";
#endif
            var csprojPath = Path.Combine(tempDir, "MsBuildVerify.csproj");
            File.WriteAllText(
                csprojPath,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>{targetFramework}</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <HkwLocalizationDirectory>Lang</HkwLocalizationDirectory>
                    <HkwLocalizationAutoEmbed>false</HkwLocalizationAutoEmbed>
                    <HkwLocalizationPrimaryFile>en.json</HkwLocalizationPrimaryFile>
                    <HkwLocalizationNamespace>MsBuildVerify</HkwLocalizationNamespace>
                    <HkwLocalizationClassName>MyLang</HkwLocalizationClassName>
                  </PropertyGroup>
                  <ItemGroup>
                    <AdditionalFiles Include="Lang\en.json" CustomTag="KeepMe" />
                  </ItemGroup>
                  <ItemGroup>
                    <Reference Include="HKW.Localization">
                      <HintPath>{coreDll}</HintPath>
                    </Reference>
                    <Analyzer Include="{genDll}" />
                  </ItemGroup>
                  <Import Project="{targetsFile}" />
                  <Target Name="CheckTargetsMetadata" AfterTargets="Build">
                    <Error Condition="'%(AdditionalFiles.Filename)' == 'en' and '%(AdditionalFiles.CustomTag)' != 'KeepMe'" Text="Custom metadata on AdditionalFiles was lost!" />
                    <Error Condition="'@(EmbeddedResource)' != ''" Text="HkwLocalizationAutoEmbed=false should not embed json files!" />
                  </Target>
                </Project>
                """
            );

            var (buildExit, buildOutput) = RunDotnetCommand(
                $"build \"{csprojPath}\" -c Release -nologo -m:1 --disable-build-servers"
            );
            Assert.AreEqual(0, buildExit, $"Build failed:\n{buildOutput}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void Generator_PragmaWarningDisableAndSafeHintNameAndSyntaxCollisionScan_ShouldWork()
    {
        // 1. #pragma warning disable 应能抑制类声明位置上的 Warning 诊断 (如 HKWLOC0006 / HKWLOC0009)
        const string suppressedSource = """
            using HKW.Localization;
            namespace Demo;
            #pragma warning disable HKWLOC0006
            [LocalizationClass(SourceFile = "missing.json")]
            public partial class SuppressedMissingLang;
            #pragma warning restore HKWLOC0006
            """;

        var suppressedResult = RunGenerator(suppressedSource, []);
        Assert.IsFalse(
            suppressedResult.Diagnostics.Any(d => d.Id == "HKWLOC0006"),
            "Expected HKWLOC0006 to be suppressed by #pragma warning disable."
        );

        // 2. 超长命名空间应使用带确定性哈希的 SafeHintName 截断以避免文件系统路径超长
        var longNamespace = string.Join(".", Enumerable.Repeat("VeryLongNamespaceSegment", 8));
        var longSource = $$"""
            using HKW.Localization;
            namespace {{longNamespace}}
            {
                [LocalizationClass(SourceFile = "en.json")]
                public partial class LongNamespaceLang;
            }
            """;
        var longResult = RunGenerator(
            longSource,
            [new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }""")]
        );
        Assert.IsEmpty(longResult.Diagnostics);
        Assert.HasCount(1, longResult.GeneratedTrees);
        var hintFileName = Path.GetFileName(longResult.GeneratedTrees[0].FilePath);
        Assert.IsTrue(
            hintFileName.Length <= 120,
            $"Expected safe hint name length <= 120, actual {hintFileName.Length}: {hintFileName}"
        );
        StringAssert.EndsWith(hintFileName, ".Localization.g.cs");

        // 2b. 带 @ 关键字转义的命名空间与类型声明应能正确识别命名冲突并报告 HKWLOC0007
        const string verbatimConflictSource = """
            using HKW.Localization;
            namespace @Demo.@event
            {
                public sealed class @VerbatimLangKey { }
                [LocalizationClass(SourceFile = "en.json")]
                public partial class VerbatimLang;
            }
            """;
        var verbatimConflictRun = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [verbatimConflictSource],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts:
            [
                new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }"""),
            ]
        );
        Assert.IsTrue(verbatimConflictRun.Diagnostics.Any(d => d.Id == "HKWLOC0007"));
        Assert.IsEmpty(verbatimConflictRun.RunResult.GeneratedTrees);

        const string verbatimValidSource = """
            using HKW.Localization;
            namespace @Demo.@event
            {
                [LocalizationClass(SourceFile = "en.json", KeyEnumName = "@return")]
                public partial class @class;
            }
            """;
        var verbatimValidRun = TestHelper.RunGenerator<LocalizationSourceGenerator>(
            sources: [verbatimValidSource],
            additionalReferences: GetLocalizationReferences(),
            additionalTexts:
            [
                new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }"""),
            ]
        );
        Assert.IsEmpty(verbatimValidRun.Diagnostics);
        Assert.HasCount(1, verbatimValidRun.RunResult.GeneratedTrees);
        var verbatimErrors = verbatimValidRun
            .OutputCompilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.IsEmpty(
            verbatimErrors,
            string.Join(Environment.NewLine, verbatimErrors.Select(e => e.ToString()))
        );

        // 3. 在其他语法树新增或修改无关普通类/嵌套类/泛型类时, LocalizationCodeGen 应命中增量缓存
        const string langTreeSource = """
            using HKW.Localization;
            namespace Demo.Sub;
            [LocalizationClass(SourceFile = "en.json")]
            public partial class IncrementalLang;
            """;
        const string businessTreeV1 = """
            namespace Demo.Sub
            {
                public sealed class BusinessService { public int Version => 1; }
                public sealed class IncrementalLangKey<T> { }
                public sealed class OuterContainer { public enum IncrementalLangKey { A } }
            }
            """;
        const string businessTreeV2 = """
            namespace Demo.Sub
            {
                public sealed class BusinessService { public int Version => 2; }
                public sealed class AnotherUnrelatedModel { public string Name { get; set; } = ""; }
                public sealed class IncrementalLangKey<T> { }
                public sealed class OuterContainer { public enum IncrementalLangKey { A, B } }
            }
            """;

        var treeLang = CSharpSyntaxTree.ParseText(langTreeSource, path: @"C:\fake\LangDecl.cs");
        var treeBiz1 = CSharpSyntaxTree.ParseText(businessTreeV1, path: @"C:\fake\Biz.cs");
        var compilation1 = TestHelper.CreateCompilation(
            syntaxTrees: [treeLang, treeBiz1],
            assemblyName: "IncrementalSyntaxScanAssembly",
            additionalReferences: GetLocalizationReferences()
        );

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new LocalizationSourceGenerator().AsSourceGenerator()],
            additionalTexts:
            [
                new InMemoryAdditionalText(@"C:\fake\Lang\en.json", """{ "Ok": "OK" }"""),
            ],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true
            )
        );
        driver = driver.RunGenerators(compilation1);
        Assert.IsEmpty(driver.GetRunResult().Diagnostics);

        var treeBiz2 = CSharpSyntaxTree.ParseText(businessTreeV2, path: @"C:\fake\Biz.cs");
        var compilation2 = compilation1.ReplaceSyntaxTree(treeBiz1, treeBiz2);
        driver = driver.RunGenerators(compilation2);
        var secondRun = driver.GetRunResult().Results[0];
        Assert.IsTrue(
            secondRun.TrackedSteps.TryGetValue("LocalizationCodeGen", out var codeGenSteps)
        );
        foreach (var output in codeGenSteps.SelectMany(s => s.Outputs))
        {
            Assert.AreEqual(
                IncrementalStepRunReason.Cached,
                output.Reason,
                "Expected LocalizationCodeGen to remain cached when unrelated business types change."
            );
        }
    }

    private static (int ExitCode, string Output) RunDotnetCommand(string arguments)
    {
        using var process = Process.Start(
            new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
        )!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.IsTrue(
            process.WaitForExit(30_000),
            $"dotnet {arguments} timed out after 30 seconds."
        );
        Task.WaitAll(stdoutTask, stderrTask);
        return (process.ExitCode, $"{stdoutTask.Result}\n{stderrTask.Result}");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "HKW.Localization.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate HKW.Localization.sln.");
    }

    private static MetadataReference[] GetLocalizationReferences() =>
        [
            MetadataReference.CreateFromFile(typeof(LocalizationClassAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(INotifyPropertyChanged).Assembly.Location),
        ];

    private static CSharpCompilation CreateCompilation(string sourceCode)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(sourceCode, path: @"C:\fake\Demo.cs");
        return TestHelper.CreateCompilation(
            syntaxTrees: [syntaxTree],
            assemblyName: "GeneratorTestAssembly",
            additionalReferences: GetLocalizationReferences()
        );
    }

    private static GeneratorDriverRunResult RunGenerator(
        string sourceCode,
        IEnumerable<AdditionalText> additionalTexts,
        AnalyzerConfigOptionsProvider? optionsProvider = null
    )
    {
        var compilation = CreateCompilation(sourceCode);
        var run = TestHelper.RunGeneratorFromCompilation<LocalizationSourceGenerator>(
            compilation,
            additionalTexts: additionalTexts,
            optionsProvider: optionsProvider
        );
        return run.RunResult;
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(content);
    }

    private sealed class InMemoryAnalyzerConfigOptionsProvider(
        Dictionary<string, string> globalValues
    ) : AnalyzerConfigOptionsProvider
    {
        private readonly InMemoryAnalyzerConfigOptions _global = new(globalValues);
        private readonly InMemoryAnalyzerConfigOptions _empty = new(
            new Dictionary<string, string>()
        );

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _empty;
    }

    private sealed class InMemoryAnalyzerConfigOptions(Dictionary<string, string> values)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) =>
            values.TryGetValue(key, out value!);
    }
}
