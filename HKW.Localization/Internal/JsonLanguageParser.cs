using System.Text.Json;

namespace HKW.Localization.Internal;

/// <summary>
/// 嵌套 JSON 语言包解析结果
/// </summary>
internal sealed class ParsedLanguagePack
{
    public LanguageMetadata Metadata { get; }
    public Dictionary<string, string> Entries { get; }

    public ParsedLanguagePack(LanguageMetadata metadata, Dictionary<string, string> entries)
    {
        Metadata = metadata;
        Entries = entries;
    }
}

/// <summary>
/// 嵌套 JSON 语言文件解析器 (支持 $meta 元数据与点号自动展平)
/// </summary>
internal static class JsonLanguageParser
{
    public static ParsedLanguagePack Parse(
        string jsonContent,
        string fallbackCultureCode,
        bool isExternal
    )
    {
        if (jsonContent is null)
            throw new ArgumentNullException(nameof(jsonContent));

        if (jsonContent.Length > 0 && jsonContent[0] == '\uFEFF')
            jsonContent = jsonContent.Substring(1);

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        string code = fallbackCultureCode;
        string nativeName = fallbackCultureCode;
        string? englishName = null;
        bool isRtl = false;
        string? parentCulture = null;

        using var doc = JsonDocument.Parse(
            jsonContent,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }
        );

        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Localization JSON root must be an object.");

        var rootKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (rootKeys.Add(prop.Name) is false)
                throw new InvalidDataException($"Duplicate JSON key '{prop.Name}'.");

            if (string.Equals(prop.Name, "$meta", StringComparison.Ordinal))
            {
                ValidateMetadataDuplicateKeys(prop.Value);
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    if (
                        prop.Value.TryGetProperty("code", out var cp)
                        && cp.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(cp.GetString()) is false
                    )
                        code = cp.GetString()!.Trim();

                    if (
                        prop.Value.TryGetProperty("nativeName", out var np)
                        && np.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(np.GetString()) is false
                    )
                        nativeName = np.GetString()!.Trim();

                    if (
                        prop.Value.TryGetProperty("englishName", out var ep)
                        && ep.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(ep.GetString()) is false
                    )
                        englishName = ep.GetString()!.Trim();

                    if (
                        prop.Value.TryGetProperty("isRtl", out var rp)
                        && (
                            rp.ValueKind == JsonValueKind.True
                            || rp.ValueKind == JsonValueKind.False
                        )
                    )
                        isRtl = rp.GetBoolean();

                    if (
                        prop.Value.TryGetProperty("parent", out var pp)
                        && pp.ValueKind == JsonValueKind.String
                        && string.IsNullOrWhiteSpace(pp.GetString()) is false
                    )
                        parentCulture = pp.GetString()!.Trim();
                }
                continue;
            }

            if (string.IsNullOrEmpty(prop.Name))
                throw new InvalidDataException("Localization JSON key cannot be empty.");

            FlattenElement(prop.Name, prop.Value, entries);
        }

        var metadata = new LanguageMetadata(
            code,
            nativeName,
            englishName,
            isRtl,
            parentCulture,
            isExternal
        );
        return new ParsedLanguagePack(metadata, entries);
    }

    private static void ValidateMetadataDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in element.EnumerateObject())
            {
                if (keys.Add(child.Name) is false)
                    throw new InvalidDataException(
                        $"Duplicate JSON key '{child.Name}' in metadata."
                    );
                ValidateMetadataDuplicateKeys(child.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                ValidateMetadataDuplicateKeys(item);
        }
    }

    private static void FlattenElement(
        string prefix,
        JsonElement element,
        Dictionary<string, string> entries
    )
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            if (entries.ContainsKey(prefix))
                throw new InvalidDataException($"Duplicate flattened localization key '{prefix}'.");

            entries[prefix] = element.GetString() ?? string.Empty;
            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            var objectKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in element.EnumerateObject())
            {
                if (string.IsNullOrEmpty(child.Name))
                    throw new InvalidDataException("Localization JSON key cannot be empty.");

                if (objectKeys.Add(child.Name) is false)
                {
                    var dupKey = string.IsNullOrEmpty(prefix)
                        ? child.Name
                        : $"{prefix}.{child.Name}";
                    throw new InvalidDataException($"Duplicate JSON key '{dupKey}'.");
                }

                var key = string.IsNullOrEmpty(prefix) ? child.Name : $"{prefix}.{child.Name}";
                FlattenElement(key, child.Value, entries);
            }
            return;
        }

        throw new InvalidDataException(
            $"Localization leaf '{prefix}' must be a JSON string or nested object, got '{element.ValueKind}'."
        );
    }
}
