namespace HKW.Localization;

/// <summary>
/// 可插拔本地化数据源接口 (支持内嵌资源, 文件系统, 内存, 插件/Mod 覆盖).
/// 实现类在 <see cref="DiscoverLanguages"/> 与 <see cref="LoadTable"/> 中不得重入调用 <see cref="LocalizationManager"/> 或 <see cref="ILocalizationScope"/> 的变更 API (如 SetCulture, RegisterProvider, Reload 等).
/// </summary>
public interface ILocalizationProvider
{
    /// <summary>
    /// 所属模块作用域名称
    /// </summary>
    string Scope { get; }

    /// <summary>
    /// 覆盖优先级 (数值越大优先级越高, 例如内置=0, 插件=50, 用户目录=100)
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// 枚举此数据源支持的全部语言元信息
    /// </summary>
    IReadOnlyCollection<LanguageMetadata> DiscoverLanguages();

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不存在则返回 null
    /// </summary>
    IReadOnlyDictionary<string, string>? LoadTable(string cultureCode);
}

/// <summary>
/// 支持缓存失效与错误回调的可选数据源扩展接口
/// </summary>
public interface IReloadableLocalizationProvider : ILocalizationProvider
{
    /// <summary>
    /// 清除内部缓存以便下次读取重新加载外部数据
    /// </summary>
    void InvalidateCache();
}

/// <summary>
/// 支持向宿主上报加载错误的可选数据源接口
/// </summary>
public interface ILocalizationErrorSource
{
    /// <summary>
    /// 设置错误上报回调
    /// </summary>
    void SetErrorReporter(Action<LocalizationErrorEventArgs>? reporter);
}
