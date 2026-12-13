using System.Globalization;

namespace HKW.Localization;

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
