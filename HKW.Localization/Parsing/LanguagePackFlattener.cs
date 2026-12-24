using System.Collections;

namespace HKW.Localization.Parsing;

/// <summary>
/// 通用嵌套键值字典提取与点号展平工具 (方便 Tomlyn, YamlDotNet 等第三方反序列化模型快速构建 <see cref="LanguagePack"/>)
/// </summary>
public static class LanguagePackFlattener
{
    /// <summary>
    /// 从非空值键值对集合 (例如 Tomlyn 的 <c>TomlTable</c> 或 <c>IDictionary&lt;string, object&gt;</c>) 中提取顶层 <c>$meta</c> 元信息并将嵌套节点按点号 (<c>.</c>) 展平为 <see cref="LanguagePack"/>
    /// </summary>
    /// <param name="root">反序列化后的顶层键值集合 (叶子节点必须为 <see cref="string"/>)</param>
    /// <param name="fallbackCultureCode">当 <c>$meta.code</c> 未提供时使用的回退文化代码</param>
    /// <param name="isExternal">是否标记为外部语言包</param>
    /// <param name="metadataWarningReporter">可选的元信息字段类型告警回调</param>
    /// <returns>包含提取元信息与展平词条字典的 <see cref="LanguagePack"/></returns>
    public static LanguagePack FromNestedDictionary(
        IEnumerable<KeyValuePair<string, object>> root,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (root is null)
            throw new ArgumentNullException(nameof(root));

        return FromNestedObject(
            (object)root,
            fallbackCultureCode,
            isExternal,
            metadataWarningReporter
        );
    }

    /// <summary>
    /// 从非泛型或任意键值字典 (例如 <see cref="IDictionary"/> 或 <c>IDictionary&lt;object, object&gt;</c>) 中提取顶层 <c>$meta</c> 元信息并按点号 (<c>.</c>) 展平为 <see cref="LanguagePack"/>
    /// </summary>
    /// <param name="root">反序列化后的顶层字典对象 (键必须为 <see cref="string"/>, 叶子节点必须为 <see cref="string"/>)</param>
    /// <param name="fallbackCultureCode">当 <c>$meta.code</c> 未提供时使用的回退文化代码</param>
    /// <param name="isExternal">是否标记为外部语言包</param>
    /// <param name="metadataWarningReporter">可选的元信息字段类型告警回调</param>
    /// <returns>包含提取元信息与展平词条字典的 <see cref="LanguagePack"/></returns>
    public static LanguagePack FromNestedObject(
        object root,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (root is null)
            throw new ArgumentNullException(nameof(root));
        if (root is IEnumerable<KeyValuePair<string, object?>> typedPairs)
            return FromNestedObject(
                typedPairs,
                fallbackCultureCode,
                isExternal,
                metadataWarningReporter
            );
        if (TryEnumerateMap(root, out var pairs) is false)
            throw new InvalidDataException(
                $"Localization root must be a dictionary/map, got '{GetTypeName(root)}'."
            );

        return FromNestedObject(pairs, fallbackCultureCode, isExternal, metadataWarningReporter);
    }

    /// <summary>
    /// 从嵌套键值结构中提取顶层 <c>$meta</c> 元信息并将嵌套节点按点号 (<c>.</c>) 展平为 <see cref="LanguagePack"/>
    /// </summary>
    /// <param name="root">反序列化后的顶层键值集合 (嵌套子节点支持 <see cref="IEnumerable{T}"/> 键值对或非泛型 <see cref="IDictionary"/>, 叶子节点必须为 <see cref="string"/>)</param>
    /// <param name="fallbackCultureCode">当 <c>$meta.code</c> 未提供时使用的回退文化代码</param>
    /// <param name="isExternal">是否标记为外部语言包</param>
    /// <param name="metadataWarningReporter">可选的元信息字段类型告警回调</param>
    /// <returns>包含提取元信息与展平词条字典的 <see cref="LanguagePack"/></returns>
    public static LanguagePack FromNestedObject(
        IEnumerable<KeyValuePair<string, object?>> root,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (root is null)
            throw new ArgumentNullException(nameof(root));
        if (string.IsNullOrWhiteSpace(fallbackCultureCode))
            throw new ArgumentException(
                "Fallback culture code cannot be null or whitespace.",
                nameof(fallbackCultureCode)
            );

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        var code = fallbackCultureCode.Trim();
        var nativeName = code;
        string? englishName = null;
        var isRtl = false;
        string? parentCulture = null;

        var rootKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in root)
        {
            if (prop.Key is null)
                throw new InvalidDataException("Localization key cannot be null.");

            if (rootKeys.Add(prop.Key) is false)
                throw new InvalidDataException($"Duplicate localization key '{prop.Key}'.");

            if (string.Equals(prop.Key, "$meta", StringComparison.Ordinal))
            {
                ExtractMetadata(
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

            if (prop.Key.Length == 0)
                throw new InvalidDataException("Localization key cannot be empty.");

            FlattenNode(prop.Key, prop.Value, entries);
        }

        var metadata = new LanguageMetadata(
            code,
            nativeName,
            englishName,
            isRtl,
            parentCulture,
            isExternal
        );
        return new LanguagePack(metadata, entries);
    }

    private static void ExtractMetadata(
        object? metaValue,
        ref string code,
        ref string nativeName,
        ref string? englishName,
        ref bool isRtl,
        ref string? parentCulture,
        Action<string>? metadataWarningReporter
    )
    {
        if (TryEnumerateMap(metaValue, out var metaPairs) is false)
        {
            var actualType = metaValue?.GetType().Name ?? "null";
            metadataWarningReporter?.Invoke(
                $"Invalid '$meta' value type '{actualType}'; expected dictionary/object."
            );
            return;
        }

        var metaKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in metaPairs)
        {
            if (metaKeys.Add(item.Key) is false)
                throw new InvalidDataException($"Duplicate key '{item.Key}' in metadata.");

            ValidateNestedMetadataDuplicates(item.Value);

            if (string.Equals(item.Key, "code", StringComparison.Ordinal))
            {
                if (TryUnwrapStringLeaf(item.Value, out var codeText) is false)
                    metadataWarningReporter?.Invoke(
                        $"Invalid '$meta.code' value type '{GetTypeName(item.Value)}'; expected String."
                    );
                else if (string.IsNullOrWhiteSpace(codeText) is false)
                    code = codeText.Trim();
            }
            else if (string.Equals(item.Key, "nativeName", StringComparison.Ordinal))
            {
                if (TryUnwrapStringLeaf(item.Value, out var nativeText) is false)
                    metadataWarningReporter?.Invoke(
                        $"Invalid '$meta.nativeName' value type '{GetTypeName(item.Value)}'; expected String."
                    );
                else if (string.IsNullOrWhiteSpace(nativeText) is false)
                    nativeName = nativeText.Trim();
            }
            else if (string.Equals(item.Key, "englishName", StringComparison.Ordinal))
            {
                if (TryUnwrapStringLeaf(item.Value, out var englishText))
                {
                    if (string.IsNullOrWhiteSpace(englishText) is false)
                        englishName = englishText.Trim();
                }
                else if (IsNullLikeValue(item.Value) is false)
                {
                    metadataWarningReporter?.Invoke(
                        $"Invalid '$meta.englishName' value type '{GetTypeName(item.Value)}'; expected String."
                    );
                }
            }
            else if (string.Equals(item.Key, "isRtl", StringComparison.Ordinal))
            {
                if (TryUnwrapBooleanValue(item.Value, out var rtlValue))
                    isRtl = rtlValue;
                else
                    metadataWarningReporter?.Invoke(
                        $"Invalid '$meta.isRtl' value type '{GetTypeName(item.Value)}'; expected Boolean."
                    );
            }
            else if (string.Equals(item.Key, "parent", StringComparison.Ordinal))
            {
                if (TryUnwrapStringLeaf(item.Value, out var parentText))
                {
                    if (string.IsNullOrWhiteSpace(parentText) is false)
                        parentCulture = parentText.Trim();
                }
                else if (IsNullLikeValue(item.Value) is false)
                {
                    metadataWarningReporter?.Invoke(
                        $"Invalid '$meta.parent' value type '{GetTypeName(item.Value)}'; expected String."
                    );
                }
            }
        }
    }

    private static void ValidateNestedMetadataDuplicates(object? value)
    {
        if (TryUnwrapStringLeaf(value, out _))
            return;

        if (TryEnumerateMap(value, out var mapPairs))
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in mapPairs)
            {
                if (keys.Add(child.Key) is false)
                    throw new InvalidDataException($"Duplicate key '{child.Key}' in metadata.");
                ValidateNestedMetadataDuplicates(child.Value);
            }
            return;
        }

        if (value is IEnumerable sequence)
        {
            foreach (var item in sequence)
                ValidateNestedMetadataDuplicates(item);
        }
    }

    private static void FlattenNode(string prefix, object? node, Dictionary<string, string> entries)
    {
        if (TryUnwrapStringLeaf(node, out var unwrappedText))
        {
            if (entries.ContainsKey(prefix))
                throw new InvalidDataException($"Duplicate flattened localization key '{prefix}'.");

            entries[prefix] = unwrappedText;
            return;
        }

        if (TryEnumerateMap(node, out var mapPairs))
        {
            var objectKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in mapPairs)
            {
                if (string.IsNullOrEmpty(child.Key))
                    throw new InvalidDataException("Localization key cannot be empty.");

                if (objectKeys.Add(child.Key) is false)
                {
                    var dupKey = string.IsNullOrEmpty(prefix) ? child.Key : $"{prefix}.{child.Key}";
                    throw new InvalidDataException($"Duplicate localization key '{dupKey}'.");
                }

                var key = string.IsNullOrEmpty(prefix) ? child.Key : $"{prefix}.{child.Key}";
                FlattenNode(key, child.Value, entries);
            }
            return;
        }

        throw new InvalidDataException(
            $"Localization leaf '{prefix}' must be a string or nested dictionary, got '{GetTypeName(node)}'."
        );
    }

    private static bool TryEnumerateMap(
        object? value,
        out List<KeyValuePair<string, object?>> pairs
    )
    {
        if (value is null || value is string)
        {
            pairs = [];
            return false;
        }

        if (value is IEnumerable<KeyValuePair<string, object?>> typedObjectPairs)
        {
            pairs = [];
            foreach (var kv in typedObjectPairs)
            {
                if (kv.Key is null)
                    throw new InvalidDataException("Localization key cannot be null.");
                pairs.Add(kv);
            }
            return true;
        }

        if (value is IEnumerable<KeyValuePair<string, object>> nonNullableObjectPairs)
        {
            pairs = [];
            foreach (var kv in nonNullableObjectPairs)
            {
                if (kv.Key is null)
                    throw new InvalidDataException("Localization key cannot be null.");
                pairs.Add(new KeyValuePair<string, object?>(kv.Key, kv.Value));
            }
            return true;
        }

        if (value is IEnumerable<KeyValuePair<string, string>> typedStringPairs)
        {
            pairs = [];
            foreach (var kv in typedStringPairs)
            {
                if (kv.Key is null)
                    throw new InvalidDataException("Localization key cannot be null.");
                pairs.Add(new KeyValuePair<string, object?>(kv.Key, kv.Value));
            }
            return true;
        }

        if (value is IEnumerable<KeyValuePair<object, object?>> objectKeyedNullablePairs)
        {
            pairs = [];
            foreach (var kv in objectKeyedNullablePairs)
            {
                if (kv.Key is not string stringKey)
                    throw new InvalidDataException(
                        $"Localization dictionary key must be a string, got '{GetTypeName(kv.Key)}'."
                    );
                pairs.Add(new KeyValuePair<string, object?>(stringKey, kv.Value));
            }
            return true;
        }

        if (value is IEnumerable<KeyValuePair<object, object>> objectKeyedNonNullablePairs)
        {
            pairs = [];
            foreach (var kv in objectKeyedNonNullablePairs)
            {
                if (kv.Key is not string stringKey)
                    throw new InvalidDataException(
                        $"Localization dictionary key must be a string, got '{GetTypeName(kv.Key)}'."
                    );
                pairs.Add(new KeyValuePair<string, object?>(stringKey, kv.Value));
            }
            return true;
        }

        if (value is IDictionary nonGenericDict)
        {
            pairs = [];
            foreach (DictionaryEntry entry in nonGenericDict)
            {
                if (entry.Key is not string stringKey)
                    throw new InvalidDataException(
                        $"Localization dictionary key must be a string, got '{GetTypeName(entry.Key)}'."
                    );
                pairs.Add(new KeyValuePair<string, object?>(stringKey, entry.Value));
            }
            return true;
        }

        pairs = [];
        return false;
    }

    private static bool TryUnwrapStringLeaf(object? value, out string text)
    {
        if (value is string direct)
        {
            text = direct;
            return true;
        }

        // 兼容 Newtonsoft.Json 等返回 IConvertible 字符串包装节点 (如 JValue(TokenType == String)) 的场景, 同时严格排除原始数值/布尔等类型
        if (
            value is IConvertible convertible
            && value is not Enum
            && convertible.GetTypeCode() == TypeCode.String
        )
        {
            text = convertible.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static bool TryUnwrapBooleanValue(object? value, out bool result)
    {
        if (value is bool direct)
        {
            result = direct;
            return true;
        }

        if (
            value is IConvertible convertible
            && value is not Enum
            && convertible.GetTypeCode() == TypeCode.Boolean
        )
        {
            result = convertible.ToBoolean(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        result = false;
        return false;
    }

    private static bool IsNullLikeValue(object? value) =>
        value is null
        || (
            value is IConvertible convertible
            && value is not Enum
            && (
                convertible.GetTypeCode() == TypeCode.Empty
                || convertible.GetTypeCode() == TypeCode.DBNull
            )
        );

    private static string GetTypeName(object? value) => value?.GetType().Name ?? "Null";
}
