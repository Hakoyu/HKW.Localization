namespace HKW.Localization.Internal;

/// <summary>
/// 区域文化回退链与语言元数据优先级解析辅助类
/// </summary>
internal static class CultureFallbackResolver
{
    public static List<string> BuildFallbackChain(
        string cultureCode,
        string defaultFallbackCulture,
        bool includeDefault,
        IReadOnlyDictionary<string, LanguageMetadata> metadataMap
    )
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AppendFallbackCandidates(cultureCode, metadataMap, chain, seen);

        if (includeDefault)
            AppendFallbackCandidates(defaultFallbackCulture, metadataMap, chain, seen);

        return chain;
    }

    public static Dictionary<string, LanguageMetadata> BuildLanguageMetadataMap(
        IEnumerable<LocalizationScope> scopes
    )
    {
        var ranked = new Dictionary<
            string,
            (LanguageMetadata Metadata, int Priority, string ScopeName)
        >(StringComparer.OrdinalIgnoreCase);

        foreach (var scope in scopes.OrderBy(s => s.ScopeName, StringComparer.Ordinal))
        {
            foreach (var entry in scope.DiscoverLanguagesWithPriority())
            {
                var candidate = entry.Metadata;
                if (ranked.TryGetValue(candidate.CultureCode, out var existing) is false)
                {
                    ranked[candidate.CultureCode] = (candidate, entry.Priority, scope.ScopeName);
                    continue;
                }

                if (
                    ShouldReplaceMetadata(
                        existing.Metadata,
                        existing.Priority,
                        existing.ScopeName,
                        candidate,
                        entry.Priority,
                        scope.ScopeName
                    )
                )
                {
                    ranked[candidate.CultureCode] = (candidate, entry.Priority, scope.ScopeName);
                }
            }
        }

        var map = new Dictionary<string, LanguageMetadata>(
            ranked.Count,
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var kv in ranked)
            map[kv.Key] = kv.Value.Metadata;
        return map;
    }

    public static string ExtractPrimaryLanguageSubtag(string cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            return string.Empty;

        var trimmed = cultureCode.Trim();
        var dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed.Substring(0, dash) : trimmed;
    }

    private static void AppendFallbackCandidates(
        string cultureCode,
        IReadOnlyDictionary<string, LanguageMetadata> resolvedMetaMap,
        List<string> chain,
        HashSet<string> seen
    )
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            return;

        var normalized = cultureCode.Trim();

        void AddIfNew(string? c)
        {
            if (string.IsNullOrWhiteSpace(c) is false && seen.Add(c!.Trim()))
                chain.Add(c!.Trim());
        }

        AddIfNew(normalized);

        // 递归展开元信息中显式声明的多级 ParentCulture (使用 visited 防止循环, 单次查找复用快照字典)
        var currentMetaCode = normalized;
        var parentVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalized };
        for (var depth = 0; depth < 16; depth++)
        {
            if (
                resolvedMetaMap.TryGetValue(currentMetaCode, out var meta) is false
                || meta.ParentCulture is null
            )
                break;

            var parentCode = meta.ParentCulture;
            if (parentVisited.Add(parentCode) is false)
                break;

            AddIfNew(parentCode);
            currentMetaCode = parentCode;
        }

        void AddDefaultRegionForNeutral(string candidate)
        {
            if (string.Equals(candidate, "en", StringComparison.OrdinalIgnoreCase))
                AddIfNew("en-US");
            else if (string.Equals(candidate, "ja", StringComparison.OrdinalIgnoreCase))
                AddIfNew("ja-JP");
            else if (string.Equals(candidate, "ko", StringComparison.OrdinalIgnoreCase))
                AddIfNew("ko-KR");
            else if (string.Equals(candidate, "fr", StringComparison.OrdinalIgnoreCase))
                AddIfNew("fr-FR");
            else if (string.Equals(candidate, "de", StringComparison.OrdinalIgnoreCase))
                AddIfNew("de-DE");
            else if (string.Equals(candidate, "es", StringComparison.OrdinalIgnoreCase))
                AddIfNew("es-ES");
            else if (string.Equals(candidate, "pt", StringComparison.OrdinalIgnoreCase))
                AddIfNew("pt-BR");
            else if (string.Equals(candidate, "ru", StringComparison.OrdinalIgnoreCase))
                AddIfNew("ru-RU");
            else if (string.Equals(candidate, "ar", StringComparison.OrdinalIgnoreCase))
                AddIfNew("ar-SA");
        }

        // 中文区域特殊回退映射
        if (
            normalized.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
        )
        {
            AddIfNew("zh-Hant");
            AddIfNew("zh-TW");
            AddIfNew("zh-Hans");
            AddIfNew("zh");
        }
        else if (
            normalized.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "zh", StringComparison.OrdinalIgnoreCase)
        )
        {
            AddIfNew("zh-Hans");
            AddIfNew("zh-CN");
            AddIfNew("zh");
        }
        else
        {
            AddDefaultRegionForNeutral(normalized);
        }

        // 标准父文化逐级截断 (如 ja-JP -> ja -> ja-JP, en-GB -> en -> en-US)
        var dash = normalized.LastIndexOf('-');
        while (dash > 0)
        {
            var parent = normalized.Substring(0, dash);
            AddIfNew(parent);
            AddDefaultRegionForNeutral(parent);
            dash = parent.LastIndexOf('-');
        }

        // 同语言族回退 (使用已发现语言表匹配如 fr-CA -> fr -> fr-FR, ar-EG -> ar -> ar-SA)
        var primaryLanguage = ExtractPrimaryLanguageSubtag(normalized);
        if (string.IsNullOrEmpty(primaryLanguage) is false)
        {
            var familyMatches = new List<string>();
            foreach (var candidateCode in resolvedMetaMap.Keys)
            {
                if (
                    string.Equals(
                        ExtractPrimaryLanguageSubtag(candidateCode),
                        primaryLanguage,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    familyMatches.Add(candidateCode);
                }
            }
            familyMatches.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var match in familyMatches)
                AddIfNew(match);
        }
    }

    private static bool ShouldReplaceMetadata(
        LanguageMetadata existing,
        int existingPriority,
        string existingScope,
        LanguageMetadata candidate,
        int candidatePriority,
        string candidateScope
    )
    {
        if (candidatePriority != existingPriority)
            return candidatePriority > existingPriority;
        if (candidate.IsExternal != existing.IsExternal)
            return candidate.IsExternal;
        return string.Compare(candidateScope, existingScope, StringComparison.Ordinal) >= 0;
    }
}
