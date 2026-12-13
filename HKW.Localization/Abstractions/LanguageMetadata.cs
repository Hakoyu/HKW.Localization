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
