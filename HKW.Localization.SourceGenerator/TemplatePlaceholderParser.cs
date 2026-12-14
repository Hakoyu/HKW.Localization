using HKW.Localization.Formatting;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 本地化模板占位符与复数块语法扫描器 (复用运行时共享解析器)
/// </summary>
internal static class TemplatePlaceholderParser
{
    public const int MaxPlaceholderCount = 32;

    public static List<int> ExtractPlaceholders(string template, out string? invalidDetail)
    {
        if (
            LocalizationTemplateParser.TryParse(
                template,
                maxPlaceholderIndex: MaxPlaceholderCount - 1,
                out var parsed,
                out invalidDetail
            )
            is false
        )
        {
            return [];
        }

        return parsed is null ? [] : parsed.PlaceholderIndexes.ToList();
    }

    public static bool HasSparsePlaceholders(IReadOnlyList<int> placeholders)
    {
        if (placeholders.Count == 0)
            return false;

        for (var i = 0; i < placeholders.Count; i++)
        {
            if (placeholders[i] != i)
                return true;
        }

        return false;
    }
}
