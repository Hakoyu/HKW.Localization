using System.Globalization;

namespace HKW.Localization;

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
    /// 重新加载本作用域的所有数据源快照, 可选择是否广播当前作用域的变更通知
    /// </summary>
    /// <param name="notify">重载快照后是否触发当前作用域的文化变更通知 (设为 false 时若当前语言元信息或关联作用域回退链发生变化, 仍会同步通知管理器或受波及作用域)</param>
    void Reload(bool notify);
}
