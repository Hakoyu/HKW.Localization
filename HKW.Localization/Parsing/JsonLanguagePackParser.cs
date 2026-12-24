using HKW.Localization.Internal;

namespace HKW.Localization.Parsing;

/// <summary>
/// 内置嵌套 JSON 语言包解析器 (支持 $meta 元信息, UTF-8 BOM, 注释, 尾随逗号与点号自动展平)
/// </summary>
public sealed class JsonLanguagePackParser : ILanguagePackParser
{
    private static readonly string[] SupportedExtensions = [".json"];

    /// <summary>
    /// 全局默认单例
    /// </summary>
    public static JsonLanguagePackParser Instance { get; } = new();

    /// <summary>
    /// 支持的文件扩展名 ([".json"])
    /// </summary>
    public IReadOnlyList<string> FileExtensions => SupportedExtensions;

    /// <summary>
    /// 创建嵌套 JSON 语言包解析器实例
    /// </summary>
    public JsonLanguagePackParser() { }

    /// <inheritdoc />
    public LanguagePack Parse(
        string content,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    )
    {
        return JsonLanguageParser.Parse(
            content,
            fallbackCultureCode,
            isExternal,
            metadataWarningReporter
        );
    }
}
