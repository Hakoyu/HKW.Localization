using System.Collections.ObjectModel;

namespace HKW.Localization;

/// <summary>
/// 已解析的语言包模型 (包含语言元信息与点号展平后的键值翻译字典)
/// </summary>
public sealed class LanguagePack
{
    /// <summary>
    /// 语言包元信息
    /// </summary>
    public LanguageMetadata Metadata { get; }

    /// <summary>
    /// 点号展平后的键值翻译字典 (区分大小写 Ordinal)
    /// </summary>
    public IReadOnlyDictionary<string, string> Entries { get; }

    /// <summary>
    /// 初始化已解析的语言包模型
    /// </summary>
    /// <param name="metadata">语言包元信息</param>
    /// <param name="entries">展平后的键值翻译字典</param>
    public LanguagePack(LanguageMetadata metadata, IReadOnlyDictionary<string, string> entries)
    {
        Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        if (entries is null)
            throw new ArgumentNullException(nameof(entries));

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

        Entries = new ReadOnlyDictionary<string, string>(copy);
    }

    internal LanguagePack(LanguageMetadata metadata, Dictionary<string, string> ownedOrdinalEntries)
    {
        Metadata = metadata;
        Entries = new ReadOnlyDictionary<string, string>(ownedOrdinalEntries);
    }
}
