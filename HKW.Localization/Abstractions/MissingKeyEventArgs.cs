namespace HKW.Localization;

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
