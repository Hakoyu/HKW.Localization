namespace HKW.Localization;

/// <summary>
/// 可插拔语言包文本解析器接口 (支持自定义 TOML, YAML, INI 等任意文本格式接入磁盘目录, 单文件, 内嵌资源与内存数据源)
/// </summary>
public interface ILanguagePackParser
{
    /// <summary>
    /// 此解析器支持的文件扩展名列表 (如 ".json", ".toml", ".yaml"; 大小写不敏感)
    /// </summary>
    IReadOnlyList<string> FileExtensions { get; }

    /// <summary>
    /// 将语言包原始文本解析为包含元信息与展平键值表的 <see cref="LanguagePack"/>
    /// </summary>
    /// <param name="content">语言包原始文本内容</param>
    /// <param name="fallbackCultureCode">当内容未显式声明区域代码时使用的回退文化代码 (通常来自文件名或资源名)</param>
    /// <param name="isExternal">是否标记为外部语言包</param>
    /// <param name="metadataWarningReporter">可选的元信息字段非致命告警回调</param>
    /// <returns>解析后的语言包实例</returns>
    LanguagePack Parse(
        string content,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    );
}
