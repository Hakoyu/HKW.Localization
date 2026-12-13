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
                copy[kv.Key] = kv.Value;
            _tables[metadata.CultureCode] = (metadata, copy);
        }
        return this;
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
