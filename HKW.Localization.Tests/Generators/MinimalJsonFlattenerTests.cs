using System.Text;
using HKW.Localization.Internal;
using HKW.Localization.SourceGenerator;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.Tests.Generators;

[TestClass]
public sealed class MinimalJsonFlattenerTests
{
    [TestMethod]
    public void Parse_ValidNestedDocument_ShouldFlattenEntriesAndDecodeEscapes()
    {
        const string json = """
            {
              "$meta": {
                "code": "zh-Hans",
                "features": [true, null, -1.25e+2],
              },
              // 注释
              "Common": {
                "Save": "保存",
                "Message": "line\n\"quoted\"\\slash\/\t",
              },
              "Empty": {
              }
            }
            """;

        var result = MinimalJsonFlattener.Parse(json);

        Assert.IsTrue(result.Succeed, result.ErrorMessage);
        Assert.HasCount(2, result.Entries);
        Assert.AreEqual("Common.Save", result.Entries[0].RawKey);
        Assert.AreEqual("保存", result.Entries[0].Value);
        Assert.AreEqual("Common.Message", result.Entries[1].RawKey);
        Assert.AreEqual("line\n\"quoted\"\\slash/\t", result.Entries[1].Value);
    }

    [TestMethod]
    public void Parse_UnicodeSurrogatePairs_ShouldDecodeKeysAndValues()
    {
        const string validJson = """{ "\uD83D\uDE00": "\uD83D\uDE00" }""";
        const string duplicateJson = """{ "Duplicate": "one", "\u0044uplicate": "two" }""";

        var validResult = MinimalJsonFlattener.Parse(validJson);
        var duplicateResult = MinimalJsonFlattener.Parse(duplicateJson);

        Assert.IsTrue(validResult.Succeed, validResult.ErrorMessage);
        Assert.AreEqual("😀", validResult.Entries[0].RawKey);
        Assert.AreEqual("😀", validResult.Entries[0].Value);
        Assert.IsFalse(duplicateResult.Succeed);
        StringAssert.Contains(duplicateResult.ErrorMessage, "Duplicate JSON key 'Duplicate'");
        Assert.AreEqual(
            duplicateJson.IndexOf("\"\\u0044uplicate\"", StringComparison.Ordinal),
            duplicateResult.ErrorSpan.Start
        );
    }

    [TestMethod]
    public void Parse_InvalidUnicodeSurrogatePairs_ShouldFailAtEscape()
    {
        string[] invalidDocuments =
        [
            """{ "A": "\uD83D" }""",
            """{ "A": "\uDE00" }""",
            """{ "A": "\uD83D\u0041" }""",
            """{ "A": "\uD83D\uD83D\uDE00" }""",
        ];

        foreach (var document in invalidDocuments)
        {
            var result = MinimalJsonFlattener.Parse(document);

            Assert.IsFalse(result.Succeed, $"Expected parse failure for: {document}");
            Assert.IsNotNull(result.ErrorMessage);
            StringAssert.Contains(result.ErrorMessage, "surrogate");
            Assert.IsTrue(result.ErrorSpan.Length > 0);
        }
    }

    [TestMethod]
    public void Parse_CrlfDocument_ShouldReportExactKeyAndValueSourceLocations()
    {
        const string json =
            "{\r\n"
            + "  \"$meta\": { \"code\": \"zh-Hans\" },\r\n"
            + "  \"Common\": {\r\n"
            + "    \"Save\": \"保存\"\r\n"
            + "  }\r\n"
            + "}\r\n";

        var result = MinimalJsonFlattener.Parse(json);

        Assert.IsTrue(result.Succeed, result.ErrorMessage);
        Assert.HasCount(1, result.Entries);
        var entry = result.Entries[0];
        Assert.AreEqual(
            new TextSpan(json.IndexOf("\"Save\"", StringComparison.Ordinal), "\"Save\"".Length),
            entry.KeySpan
        );
        Assert.AreEqual(
            new TextSpan(json.IndexOf("\"保存\"", StringComparison.Ordinal), "\"保存\"".Length),
            entry.ValueSpan
        );
        Assert.AreEqual(
            new LinePositionSpan(new LinePosition(3, 4), new LinePosition(3, 10)),
            entry.KeyLineSpan
        );
        Assert.AreEqual(
            new LinePositionSpan(new LinePosition(3, 12), new LinePosition(3, 16)),
            entry.ValueLineSpan
        );
    }

    [TestMethod]
    public void Parse_DuplicateAndFlattenedCollidingKeys_ShouldFailAtDuplicateKey()
    {
        var sameObject = MinimalJsonFlattener.Parse("""{ "A": "one", "A": "two" }""");
        AssertFailedWith(sameObject, "Duplicate JSON key 'A'");

        const string flattenedDocument = """{ "A.B": "one", "A": { "B": "two" } }""";
        var flattenedCollision = MinimalJsonFlattener.Parse(flattenedDocument);
        AssertFailedWith(flattenedCollision, "Duplicate flattened JSON key 'A.B'");
        Assert.AreEqual(
            new TextSpan(
                flattenedDocument.LastIndexOf("\"B\"", StringComparison.Ordinal),
                "\"B\"".Length
            ),
            flattenedCollision.ErrorSpan
        );
    }

    [TestMethod]
    public void Parse_InvalidMetadataSyntaxAndNumbers_ShouldFail()
    {
        string[] invalidDocuments =
        [
            """{ "$meta": { "code": 1 "name": "bad" }, "A": "value" }""",
            """{ "$meta": [1,,2], "A": "value" }""",
            """{ "$meta": { "bad": NaN }, "A": "value" }""",
            """{ "$meta": { "bad": +1 }, "A": "value" }""",
            """{ "$meta": { "bad": .5 }, "A": "value" }""",
            """{ "$meta": { "bad": 01 }, "A": "value" }""",
            """{ "$meta": { "bad": 1. }, "A": "value" }""",
            """{ "$meta": { "bad": 1e }, "A": "value" }""",
        ];

        foreach (var document in invalidDocuments)
        {
            var result = MinimalJsonFlattener.Parse(document);
            Assert.IsFalse(result.Succeed, $"Expected parse failure for: {document}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.AreNotEqual(default, result.ErrorLineSpan);
        }
    }

    [TestMethod]
    public void Parse_InvalidLocalizationLeafAndStringSyntax_ShouldFailAtSource()
    {
        var nonStringLeaf = MinimalJsonFlattener.Parse("""{ "Count": 1 }""");
        AssertFailedWith(nonStringLeaf, "must be a JSON string or nested object");

        var unsupportedEscape = MinimalJsonFlattener.Parse("""{ "A": "\x41" }""");
        AssertFailedWith(unsupportedEscape, "Unsupported escape");

        var controlCharacter = MinimalJsonFlattener.Parse("{ \"A\": \"line\nbreak\" }");
        AssertFailedWith(controlCharacter, "Unescaped control character");

        var unterminatedString = MinimalJsonFlattener.Parse("""{ "A": "value }""");
        AssertFailedWith(unterminatedString, "Unterminated JSON string");
    }

    [TestMethod]
    public void Parse_MaximumDepth_ShouldFailWithoutStackOverflow()
    {
        const int nestedLevels = 70;
        var jsonBuilder = new StringBuilder();
        for (var i = 0; i < nestedLevels; i++)
            jsonBuilder.Append("{\"Level").Append(i).Append("\":");
        jsonBuilder.Append("\"value\"");
        for (var i = 0; i < nestedLevels; i++)
            jsonBuilder.Append('}');
        var json = jsonBuilder.ToString();
        var result = MinimalJsonFlattener.Parse(json);

        Assert.IsFalse(result.Succeed);
        Assert.IsNotNull(result.ErrorMessage);
        StringAssert.Contains(result.ErrorMessage, "Maximum JSON nesting depth");
    }

    [TestMethod]
    public void Parse_MaximumDepth_ShouldAllowExactly64Containers()
    {
        var allowedJson = BuildNestedJson(MaxNestingDepth);
        var rejectedJson = BuildNestedJson(MaxNestingDepth + 1);
        var allowedMetadataJson = BuildNestedMetadataJson(MaxNestingDepth);
        var rejectedMetadataJson = BuildNestedMetadataJson(MaxNestingDepth + 1);

        var allowed = MinimalJsonFlattener.Parse(allowedJson);
        var rejected = MinimalJsonFlattener.Parse(rejectedJson);
        var allowedMetadata = MinimalJsonFlattener.Parse(allowedMetadataJson);
        var rejectedMetadata = MinimalJsonFlattener.Parse(rejectedMetadataJson);

        Assert.IsTrue(allowed.Succeed, allowed.ErrorMessage);
        Assert.HasCount(1, allowed.Entries);
        Assert.IsFalse(rejected.Succeed);
        Assert.IsNotNull(rejected.ErrorMessage);
        StringAssert.Contains(rejected.ErrorMessage, "Maximum JSON nesting depth");
        Assert.IsTrue(allowedMetadata.Succeed, allowedMetadata.ErrorMessage);
        Assert.HasCount(0, allowedMetadata.Entries);
        Assert.IsFalse(rejectedMetadata.Succeed);
        Assert.IsNotNull(rejectedMetadata.ErrorMessage);
        StringAssert.Contains(rejectedMetadata.ErrorMessage, "Maximum JSON nesting depth");
    }

    [TestMethod]
    public void Parse_BomCommentsAndTrailingContent_ShouldHandleBoundaries()
    {
        var withBomAndComments = MinimalJsonFlattener.Parse(
            "\uFEFF/* leading */ { \"A\": /* value */ \"value\" } // trailing\n"
        );
        Assert.IsTrue(withBomAndComments.Succeed, withBomAndComments.ErrorMessage);
        Assert.HasCount(1, withBomAndComments.Entries);

        var trailingContent = MinimalJsonFlattener.Parse("""{ "A": "value" } false""");
        AssertFailedWith(trailingContent, "Unexpected trailing character");
        Assert.AreEqual(
            """{ "A": "value" } false""".IndexOf("false", StringComparison.Ordinal),
            trailingContent.ErrorSpan.Start
        );
    }

    [TestMethod]
    public void Parse_MetadataLiteralFollowedByComment_ShouldSkipComment()
    {
        const string json =
            "{\n"
            + "  \"$meta\": {\n"
            + "    \"enabled\": true/* inline */,\n"
            + "    \"count\": -12// line\n"
            + "  },\n"
            + "  \"A\": \"value\"\n"
            + "}";

        var result = MinimalJsonFlattener.Parse(json);

        Assert.IsTrue(result.Succeed, result.ErrorMessage);
        Assert.HasCount(1, result.Entries);
        Assert.AreEqual("A", result.Entries[0].RawKey);
    }

    [TestMethod]
    public void Parse_EmptyDocuments_ShouldReportZeroWidthEofLocation()
    {
        (string Text, LinePosition Position)[] emptyDocuments =
        [
            ("", new LinePosition(0, 0)),
            (" \r\n\t", new LinePosition(1, 1)),
            ("\uFEFF", new LinePosition(0, 1)),
        ];

        foreach (var (document, position) in emptyDocuments)
        {
            var result = MinimalJsonFlattener.Parse(document);

            Assert.IsFalse(result.Succeed);
            Assert.IsNotNull(result.ErrorMessage);
            StringAssert.Contains(result.ErrorMessage, "Expected '{' at end of input");
            Assert.AreEqual(document.Length, result.ErrorSpan.Start);
            Assert.AreEqual(0, result.ErrorSpan.Length);
            Assert.AreEqual(position, result.ErrorLineSpan.End);
        }
    }

    [TestMethod]
    public void Parse_EmptyKey_ShouldFailInBothMinimalFlattenerAndRuntimeJsonParser()
    {
        string[] emptyKeyDocuments = ["""{ "": "value" }""", """{ "Common": { "": "value" } }"""];

        foreach (var document in emptyKeyDocuments)
        {
            var genResult = MinimalJsonFlattener.Parse(document);
            AssertFailedWith(genResult, "key cannot be empty");

            Assert.ThrowsExactly<InvalidDataException>(() =>
                JsonLanguageParser.Parse(document, "en-US", isExternal: false)
            );
        }
    }

    [TestMethod]
    public void Parse_CrossParserParity_BomNestedEscapesAndInvalidDocuments_ShouldMatch()
    {
        const string validWithBom =
            "\uFEFF{\r\n"
            + "  \"$meta\": { \"code\": \"en-US\", \"nativeName\": \"English\", \"isRtl\": false },\r\n"
            + "  // comment\n"
            + "  \"Common\": { \"Save\": \"Save\\nNow\", \"Emoji\": \"\\uD83D\\uDE00\", },\r\n"
            + "}";

        var genValid = MinimalJsonFlattener.Parse(validWithBom);
        Assert.IsTrue(genValid.Succeed, genValid.ErrorMessage);
        var runtimeValid = JsonLanguageParser.Parse(validWithBom, "fallback", isExternal: false);

        Assert.AreEqual("en-US", runtimeValid.Metadata.CultureCode);
        Assert.HasCount(genValid.Entries.Count, runtimeValid.Entries);
        foreach (var entry in genValid.Entries)
        {
            Assert.IsTrue(runtimeValid.Entries.TryGetValue(entry.RawKey, out var runtimeVal));
            Assert.AreEqual(entry.Value, runtimeVal);
        }

        string[] invalidDocuments =
        [
            """{ "Dup": "a", "Dup": "b" }""",
            """{ "A.B": "a", "A": { "B": "b" } }""",
            """{ "$meta": { "code": "en-US", "code": "zh-Hans" }, "Ok": "OK" }""",
            """{ "Count": 42 }""",
            """{ "": "empty" }""",
        ];

        foreach (var invalid in invalidDocuments)
        {
            var genInvalid = MinimalJsonFlattener.Parse(invalid);
            Assert.IsFalse(genInvalid.Succeed, $"MinimalJsonFlattener should reject: {invalid}");

            var runtimeThrew = false;
            try
            {
                JsonLanguageParser.Parse(invalid, "en-US", isExternal: false);
            }
            catch (Exception)
            {
                runtimeThrew = true;
            }
            Assert.IsTrue(runtimeThrew, $"JsonLanguageParser should reject: {invalid}");
        }
    }

    private const int MaxNestingDepth = 64;

    private static string BuildNestedJson(int nestedLevels)
    {
        var jsonBuilder = new StringBuilder();
        for (var i = 0; i < nestedLevels - 1; i++)
            jsonBuilder.Append("{\"Level").Append(i).Append("\":");
        jsonBuilder.Append("{\"Value\":\"text\"}");
        for (var i = 0; i < nestedLevels - 1; i++)
            jsonBuilder.Append('}');
        return jsonBuilder.ToString();
    }

    private static string BuildNestedMetadataJson(int totalContainers)
    {
        var jsonBuilder = new StringBuilder("{\"$meta\":");
        for (var i = 0; i < totalContainers - 2; i++)
            jsonBuilder.Append("{\"Level").Append(i).Append("\":");
        jsonBuilder.Append("{\"Value\":true}");
        for (var i = 0; i < totalContainers - 2; i++)
            jsonBuilder.Append('}');
        jsonBuilder.Append('}');
        return jsonBuilder.ToString();
    }

    private static void AssertFailedWith(
        MinimalJsonFlattener.ParseResult result,
        string expectedMessage
    )
    {
        Assert.IsFalse(result.Succeed);
        Assert.IsNotNull(result.ErrorMessage);
        StringAssert.Contains(result.ErrorMessage, expectedMessage);
        Assert.IsTrue(result.ErrorSpan.Length > 0);
    }
}
