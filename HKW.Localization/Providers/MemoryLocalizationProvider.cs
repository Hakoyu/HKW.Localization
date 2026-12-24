using System.Text;
using HKW.Localization.Internal;
using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 内存字典本地化数据源 (适用于测试, 插件动态注册或运行时覆盖; 注册后修改字典需调用 Scope.Reload() 或 Manager.ReloadAllScopes() 生效)
/// </summary>
public sealed class MemoryLocalizationProvider : ILocalizationProvider
{
    private readonly Dictionary<
        string,
        (LanguageMetadata Meta, Dictionary<string, string> Table)
    > _tables = new(StringComparer.OrdinalIgnoreCase);
#if NET10_0_OR_GREATER
    private readonly Lock _lock = new();
#else
    private readonly object _lock = new();
#endif

    /// <summary>
    /// 所属模块作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 覆盖优先级
    /// </summary>
    public int Priority { get; }

    /// <summary>
    /// 创建内存字典数据源
    /// </summary>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="priority">优先级 (默认 50)</param>
    public MemoryLocalizationProvider(string scope, int priority = 50)
    {
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        Priority = priority;
    }

    /// <summary>
    /// 添加或更新一种语言的内存翻译表
    /// </summary>
    /// <param name="metadata">语言元信息</param>
    /// <param name="entries">展平后的键值翻译字典</param>
    public MemoryLocalizationProvider AddLanguage(
        LanguageMetadata metadata,
        IReadOnlyDictionary<string, string> entries
    )
    {
        if (metadata is null)
            throw new ArgumentNullException(nameof(metadata));
        if (entries is null)
            throw new ArgumentNullException(nameof(entries));

        lock (_lock)
        {
            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in entries)
            {
                if (string.IsNullOrEmpty(kv.Key))
                    throw new ArgumentException(
                        "Localization entry key cannot be null or empty.",
                        nameof(entries)
                    );
                copy[kv.Key] = kv.Value ?? string.Empty;
            }
            _tables[metadata.CultureCode] = (metadata, copy);
        }
        return this;
    }

    /// <summary>
    /// 添加或更新已解析的 <see cref="LanguagePack"/> 到内存翻译表
    /// </summary>
    /// <param name="pack">已解析的语言包实例</param>
    public MemoryLocalizationProvider AddLanguage(LanguagePack pack)
    {
        if (pack is null)
            throw new ArgumentNullException(nameof(pack));

        return AddLanguage(pack.Metadata, pack.Entries);
    }

    /// <summary>
    /// 使用指定 <see cref="ILanguagePackParser"/> 从文本内容解析并导入语言包
    /// </summary>
    /// <param name="content">语言包原始文本内容</param>
    /// <param name="fallbackCultureCode">当内容未显式声明区域代码时使用的回退文化代码</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="isExternal">是否标记为外部语言包 (默认 true)</param>
    /// <param name="metadataWarningReporter">可选的元信息字段非致命告警回调</param>
    public MemoryLocalizationProvider LoadFromText(
        string content,
        string fallbackCultureCode,
        ILanguagePackParser? parser = null,
        bool isExternal = true,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (content is null)
            throw new ArgumentNullException(nameof(content));
        if (string.IsNullOrWhiteSpace(fallbackCultureCode))
            throw new ArgumentException(
                "Fallback culture code cannot be null or whitespace.",
                nameof(fallbackCultureCode)
            );

        var activeParser = parser ?? JsonLanguagePackParser.Instance;
        var pack = activeParser.Parse(
            content,
            fallbackCultureCode.Trim(),
            isExternal,
            metadataWarningReporter
        )
            ?? throw new InvalidDataException(
                $"Language pack parser '{activeParser.GetType().Name}' returned null."
            );
        return AddLanguage(pack);
    }

    /// <summary>
    /// 使用指定 <see cref="ILanguagePackParser"/> 从可读流解析并导入语言包 (不关闭调用方传入的流)
    /// </summary>
    /// <param name="stream">可读的语言包数据流</param>
    /// <param name="fallbackCultureCode">当内容未显式声明区域代码时使用的回退文化代码</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="isExternal">是否标记为外部语言包 (默认 true)</param>
    /// <param name="encoding">可选文本编码 (默认 UTF-8 并自动识别 BOM)</param>
    /// <param name="metadataWarningReporter">可选的元信息字段非致命告警回调</param>
    public MemoryLocalizationProvider LoadFromStream(
        Stream stream,
        string fallbackCultureCode,
        ILanguagePackParser? parser = null,
        bool isExternal = true,
        Encoding? encoding = null,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (stream is null)
            throw new ArgumentNullException(nameof(stream));
        if (string.IsNullOrWhiteSpace(fallbackCultureCode))
            throw new ArgumentException(
                "Fallback culture code cannot be null or whitespace.",
                nameof(fallbackCultureCode)
            );

        using var reader = new StreamReader(
            stream,
            encoding ?? Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 1024,
            leaveOpen: true
        );
        var content = reader.ReadToEnd();
        return LoadFromText(
            content,
            fallbackCultureCode,
            parser,
            isExternal,
            metadataWarningReporter
        );
    }

    /// <summary>
    /// 使用指定 <see cref="ILanguagePackParser"/> 从磁盘文件一次性读取快照并导入内存翻译表
    /// </summary>
    /// <param name="filePath">磁盘语言包文件路径</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="isExternal">是否标记为外部语言包 (默认 true)</param>
    /// <param name="metadataWarningReporter">可选的元信息字段非致命告警回调</param>
    public MemoryLocalizationProvider LoadFromFile(
        string filePath,
        ILanguagePackParser? parser = null,
        bool isExternal = true,
        Action<string>? metadataWarningReporter = null
    )
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException(
                "File path cannot be null or whitespace.",
                nameof(filePath)
            );

        var activeParser = parser ?? JsonLanguagePackParser.Instance;
        var extensions = LanguagePackFileHelpers.NormalizeExtensions(activeParser, nameof(parser));
        var fallbackCode = LanguagePackFileHelpers.ExtractFallbackCultureFromPath(
            filePath,
            extensions
        );
        var content = LanguagePackFileHelpers.ReadAllTextWithRetry(filePath);
        return LoadFromText(
            content,
            fallbackCode,
            activeParser,
            isExternal,
            metadataWarningReporter
        );
    }

    /// <summary>
    /// 移除指定文化代码的内存翻译表
    /// </summary>
    /// <param name="cultureCode">区域文化代码</param>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public bool RemoveLanguage(string cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            return false;

        lock (_lock)
            return _tables.Remove(cultureCode.Trim());
    }

    /// <summary>
    /// 清空此内存数据源中的全部语言表
    /// </summary>
    public void Clear()
    {
        lock (_lock)
            _tables.Clear();
    }

    /// <summary>
    /// 枚举此内存数据源支持的全部语言元信息
    /// </summary>
    public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages()
    {
        lock (_lock)
        {
            return _tables.Values.Select(x => x.Meta).ToArray();
        }
    }

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不存在则返回 null
    /// </summary>
    public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode)
    {
        lock (_lock)
        {
            return _tables.TryGetValue(cultureCode, out var pair) ? pair.Table : null;
        }
    }
}
