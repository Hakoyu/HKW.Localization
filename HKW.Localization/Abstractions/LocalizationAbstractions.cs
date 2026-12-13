using System.Globalization;

namespace HKW.Localization;

/// <summary>
/// 语言包元信息
/// </summary>
public sealed class LanguageMetadata
{
    /// <summary>
    /// 区域文化代码 (如 zh-Hans, en-US, ja-JP)
    /// </summary>
    public string CultureCode { get; }

    /// <summary>
    /// 语言本地名称 (如 简体中文, English, 日本語)
    /// </summary>
    public string NativeName { get; }

    /// <summary>
    /// 语言英文名称
    /// </summary>
    public string EnglishName { get; }

    /// <summary>
    /// 是否为从右向左书写 (RTL) 语言
    /// </summary>
    public bool IsRightToLeft { get; }

    /// <summary>
    /// 可选显式父级回退文化代码 (例如 zh-Hant -> zh-Hans)
    /// </summary>
    public string? ParentCulture { get; }

    /// <summary>
    /// 是否来自外部覆盖源 (例如磁盘目录或插件)
    /// </summary>
    public bool IsExternal { get; }

    /// <summary>
    /// 初始化语言包元信息
    /// </summary>
    /// <param name="cultureCode">区域文化代码</param>
    /// <param name="nativeName">语言本地名称</param>
    /// <param name="englishName">可选英文名称</param>
    /// <param name="isRightToLeft">是否为 RTL 语言</param>
    /// <param name="parentCulture">可选显式父级回退文化代码</param>
    /// <param name="isExternal">是否来自外部覆盖源</param>
    public LanguageMetadata(
        string cultureCode,
        string nativeName,
        string? englishName = null,
        bool isRightToLeft = false,
        string? parentCulture = null,
        bool isExternal = false
    )
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            throw new ArgumentException(
                "Culture code cannot be null or whitespace.",
                nameof(cultureCode)
            );

        CultureCode = cultureCode.Trim();
        NativeName = string.IsNullOrWhiteSpace(nativeName) is false
            ? nativeName!.Trim()
            : CultureCode;
        EnglishName = string.IsNullOrWhiteSpace(englishName) is false
            ? englishName!.Trim()
            : NativeName;
        IsRightToLeft = isRightToLeft;
        ParentCulture = string.IsNullOrWhiteSpace(parentCulture) is false
            ? parentCulture!.Trim()
            : null;
        IsExternal = isExternal;
    }

    /// <summary>
    /// 返回包含本地名称与文化代码的字符串表示
    /// </summary>
    public override string ToString() => $"{NativeName} ({CultureCode})";

    /// <summary>
    /// 比较两个语言元信息是否完全一致
    /// </summary>
    internal bool ContentEquals(LanguageMetadata? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;

        return string.Equals(CultureCode, other.CultureCode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(NativeName, other.NativeName, StringComparison.Ordinal)
            && string.Equals(EnglishName, other.EnglishName, StringComparison.Ordinal)
            && IsRightToLeft == other.IsRightToLeft
            && string.Equals(ParentCulture, other.ParentCulture, StringComparison.OrdinalIgnoreCase)
            && IsExternal == other.IsExternal;
    }
}

/// <summary>
/// 文化变更事件参数
/// </summary>
public sealed class CultureChangedEventArgs : EventArgs
{
    /// <summary>
    /// 变更前的文化代码
    /// </summary>
    public string OldCultureCode { get; }

    /// <summary>
    /// 变更后的文化代码
    /// </summary>
    public string NewCultureCode { get; }

    /// <summary>
    /// 变更后的 CultureInfo 对象
    /// </summary>
    public CultureInfo NewCultureInfo { get; }

    /// <summary>
    /// 变更后语言的元信息 (若存在)
    /// </summary>
    public LanguageMetadata? Metadata { get; }

    /// <summary>
    /// 初始化文化变更事件参数
    /// </summary>
    /// <param name="oldCultureCode">变更前的文化代码</param>
    /// <param name="newCultureCode">变更后的文化代码</param>
    /// <param name="newCultureInfo">变更后的区域文化对象</param>
    /// <param name="metadata">变更后语言的元信息</param>
    public CultureChangedEventArgs(
        string oldCultureCode,
        string newCultureCode,
        CultureInfo newCultureInfo,
        LanguageMetadata? metadata
    )
    {
        OldCultureCode = oldCultureCode;
        NewCultureCode = newCultureCode;
        NewCultureInfo = newCultureInfo;
        Metadata = metadata;
    }
}

/// <summary>
/// 缺失本地化键诊断事件参数
/// </summary>
public sealed class MissingKeyEventArgs : EventArgs
{
    /// <summary>
    /// 所属作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 当前文化代码
    /// </summary>
    public string CultureCode { get; }

    /// <summary>
    /// 未命中的键名
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// 使用的回退文本
    /// </summary>
    public string Fallback { get; }

    /// <summary>
    /// 初始化缺失本地化键事件参数
    /// </summary>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="cultureCode">当前文化代码</param>
    /// <param name="key">未命中的键名</param>
    /// <param name="fallback">使用的回退文本</param>
    public MissingKeyEventArgs(string scope, string cultureCode, string key, string fallback)
    {
        Scope = scope;
        CultureCode = cultureCode;
        Key = key;
        Fallback = fallback;
    }
}

/// <summary>
/// 本地化运行时错误诊断事件参数 (用于捕获资源加载失败, 磁盘读取异常或模板格式化错误)
/// </summary>
public sealed class LocalizationErrorEventArgs : EventArgs
{
    /// <summary>
    /// 发生错误的作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 错误来源标识 (例如资源名, 文件路径或键名)
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// 错误说明消息
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// 关联的异常对象 (若存在)
    /// </summary>
    public Exception? Exception { get; }

    /// <summary>
    /// 初始化本地化错误事件参数
    /// </summary>
    /// <param name="scope">作用域名称</param>
    /// <param name="source">错误来源标识</param>
    /// <param name="message">错误说明消息</param>
    /// <param name="exception">关联异常对象</param>
    public LocalizationErrorEventArgs(
        string scope,
        string source,
        string message,
        Exception? exception = null
    )
    {
        Scope = scope;
        Source = source;
        Message = message;
        Exception = exception;
    }
}

/// <summary>
/// 标记分部类由 HKW.Localization.SourceGenerator 自动生成强类型本地化代码
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class LocalizationClassAttribute : Attribute
{
    /// <summary>
    /// 主语言 JSON 文件名或相对后缀 (默认 "en.json")
    /// </summary>
    public string SourceFile { get; set; } = "en.json";

    /// <summary>
    /// 绑定的本地化作用域名称 (默认为类名)
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// 自动生成的强类型 Key 枚举名称 (默认为 "{ClassName}Key")
    /// </summary>
    public string? KeyEnumName { get; set; }

    /// <summary>
    /// 是否在编译期校验同目录下其他 *.json 附属语言文件的缺键, 占位符与孤儿键 (默认 true)
    /// </summary>
    public bool ValidateSiblingFiles { get; set; } = true;
}

/// <summary>
/// 可插拔本地化数据源接口 (支持内嵌资源, 文件系统, 内存, 插件/Mod 覆盖)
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

/// <summary>
/// 可插拔文本格式化器接口 (默认支持索引格式与轻量 plural 复数语法)
/// </summary>
public interface ITextFormatter
{
    /// <summary>
    /// 使用指定文化格式化模板文本
    /// </summary>
    string Format(string template, CultureInfo culture, object?[] args);
}

/// <summary>
/// 跨线程通知调度器接口 (用于 UI 框架封送到 UI 线程)
/// </summary>
public interface ILocalizationDispatcher
{
    /// <summary>
    /// 在目标线程上执行操作
    /// </summary>
    void Dispatch(Action action);
}

/// <summary>
/// 单个模块作用域的运行时查询与订阅接口
/// </summary>
public interface ILocalizationScope
{
    /// <summary>
    /// 作用域名称
    /// </summary>
    string ScopeName { get; }

    /// <summary>
    /// 当前生效的文化代码
    /// </summary>
    string CurrentCultureCode { get; }

    /// <summary>
    /// 当前生效的 CultureInfo
    /// </summary>
    CultureInfo CurrentCultureInfo { get; }

    /// <summary>
    /// 当前文化或数据源变更时触发
    /// </summary>
    event EventHandler<CultureChangedEventArgs>? CultureChanged;

    /// <summary>
    /// 获取本地化文本, 未命中时返回回退原文
    /// </summary>
    string Get(string key, string fallback);

    /// <summary>
    /// 获取并格式化本地化文本
    /// </summary>
    string Format(string key, string fallback, params object?[] args);

    /// <summary>
    /// 使用当前作用域的文化与格式化器格式化给定模板文本
    /// </summary>
    string FormatTemplate(string template, params object?[] args);

    /// <summary>
    /// 订阅指定键的响应式文本流 (支持热切换)
    /// </summary>
    IObservable<string> Observe(string key, string fallback);

    /// <summary>
    /// 订阅指定键的格式化响应式文本流 (支持热切换)
    /// </summary>
    IObservable<string> ObserveFormat(string key, string fallback, params object?[] args);

    /// <summary>
    /// 尝试查询当前快照中的译文 (不触发缺失回调)
    /// </summary>
    bool TryGet(string key, out string value);

    /// <summary>
    /// 索引器查询当前作用域本地化文本, 未命中时回退为键名本身
    /// </summary>
    /// <param name="key">展平后的键名</param>
    string this[string key] { get; }

    /// <summary>
    /// 获取当前快照中已加载的全部本地化键集合
    /// </summary>
    IReadOnlyCollection<string> GetAllKeys();

    /// <summary>
    /// 重新加载本作用域的所有数据源快照并广播通知
    /// </summary>
    void Reload();

    /// <summary>
    /// 重新加载本作用域的所有数据源快照, 可选择是否广播变更通知
    /// </summary>
    /// <param name="notify">重载快照后是否触发作用域变更通知</param>
    void Reload(bool notify);
}
