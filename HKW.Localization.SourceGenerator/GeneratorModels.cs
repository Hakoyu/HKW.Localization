using System.Collections.Immutable;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 附带纯值位置锚点的本地化生成目标 (支持 #pragma warning disable 抑制追踪)
/// </summary>
internal readonly record struct LocalizationTargetWithLocation(
    LocalizationTarget Target,
    DiagnosticLocationInfo Location
);

/// <summary>
/// 剥离源码行号位置的纯值本地化生成目标 (保证行号偏移不触发代码重算)
/// </summary>
internal readonly record struct LocalizationTarget(
    string Namespace,
    string ClassName,
    string Accessibility,
    string SourceFile,
    string Scope,
    string KeyEnumName,
    bool ValidateSiblingFiles,
    bool SupportsNullableAnnotations,
    bool SupportsModuleInitializer,
    string? InvalidReason
);

/// <summary>
/// 单个 JSON 语言文件的纯值增量解析缓存模型
/// </summary>
internal readonly record struct ParsedJsonFile(
    string Path,
    bool Succeed,
    string? ErrorMessage,
    TextSpan ErrorSpan,
    LinePositionSpan ErrorLineSpan,
    EquatableArray<MinimalJsonFlattener.JsonEntry> Entries
)
{
    public static ParsedJsonFile Create(string path, string content)
    {
        var parsed = MinimalJsonFlattener.Parse(content);
        var entries = parsed.Succeed
            ? new EquatableArray<MinimalJsonFlattener.JsonEntry>(parsed.Entries.ToImmutableArray())
            : EquatableArray<MinimalJsonFlattener.JsonEntry>.Empty;

        return new ParsedJsonFile(
            path,
            parsed.Succeed,
            parsed.ErrorMessage,
            parsed.ErrorSpan,
            parsed.ErrorLineSpan,
            entries
        );
    }
}

internal sealed class GeneratedItem
{
    public string RawKey { get; }
    public string Identifier { get; }
    public string FormatSuffix { get; }
    public string DefaultValue { get; }
    public List<int> Placeholders { get; }

    public GeneratedItem(
        string rawKey,
        string identifier,
        string formatSuffix,
        string defaultValue,
        List<int> placeholders
    )
    {
        RawKey = rawKey;
        Identifier = identifier;
        FormatSuffix = formatSuffix;
        DefaultValue = defaultValue;
        Placeholders = placeholders;
    }
}
