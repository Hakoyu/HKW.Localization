using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace HKW.Localization.Formatting;

/// <summary>
/// 默认文本格式化器: 支持标准 .NET 索引格式 ({0}, {0:N2}) 与轻量 ICU 风格复数语法 ({0, plural, =0{无} one{1项} other{{0}项}} 或 other{#项})
/// </summary>
public sealed class DefaultTextFormatter : ITextFormatter
{
    private const int MaxParsedCacheEntries = 512;

    private readonly ConcurrentDictionary<
        string,
        LocalizationTemplateParser.ParsedTemplate
    > _parsedCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 全局共享的默认格式化器单例
    /// </summary>
    public static DefaultTextFormatter Instance { get; } = new();

    /// <summary>
    /// 使用指定文化格式化模板文本, 遇到格式错误时回退为原始模板
    /// </summary>
    /// <param name="template">待格式化的模板字符串</param>
    /// <param name="culture">目标区域文化</param>
    /// <param name="args">格式化参数数组</param>
    public string Format(string template, CultureInfo culture, object?[] args)
    {
        TryFormat(template, culture, args, out var result, out _);
        return result;
    }

    /// <summary>
    /// 尝试格式化模板文本, 若发生格式错误则返回 false 并输出异常与回退模板
    /// </summary>
    /// <param name="template">待格式化的模板字符串</param>
    /// <param name="culture">目标区域文化</param>
    /// <param name="args">格式化参数数组</param>
    /// <param name="formatted">格式化成功时的结果文本, 失败时回退为原始模板</param>
    /// <param name="error">发生格式错误时的异常对象</param>
    public bool TryFormat(
        string template,
        CultureInfo culture,
        object?[] args,
        out string formatted,
        out Exception? error
    )
    {
        error = null;
        if (string.IsNullOrEmpty(template))
        {
            formatted = template;
            return true;
        }

        var safeArgs = args ?? [];
        var hasBraces = template.IndexOf('{') >= 0 || template.IndexOf('}') >= 0;
        if (hasBraces is false)
        {
            formatted = template;
            return true;
        }

        var hasPluralKeyword =
            template.IndexOf('{') >= 0
            && template.IndexOf(',') >= 0
            && template.IndexOf("plural", StringComparison.OrdinalIgnoreCase) >= 0;

        try
        {
            string processed;
            if (hasPluralKeyword)
            {
                var parsed = GetOrParseTemplate(template);
                processed = parsed.HasPlural
                    ? RenderParsedNodes(parsed.Nodes, culture, safeArgs)
                    : template;
            }
            else
            {
                processed = template;
            }

            formatted = string.Format(culture, processed, safeArgs);
            return true;
        }
        catch (FormatException ex)
        {
            error = ex;
            formatted = template;
            return false;
        }
    }

    private LocalizationTemplateParser.ParsedTemplate GetOrParseTemplate(string template)
    {
        if (_parsedCache.TryGetValue(template, out var cached))
            return cached;

        if (
            LocalizationTemplateParser.TryParse(
                template,
                maxPlaceholderIndex: null,
                out var parsed,
                out var errorDetail
            )
            is false
        )
        {
            throw new FormatException(errorDetail ?? "Invalid localization template syntax.");
        }

        if (_parsedCache.Count >= MaxParsedCacheEntries)
            _parsedCache.Clear();

        _parsedCache.TryAdd(template, parsed!);
        return parsed!;
    }

    private static string RenderParsedNodes(
        IReadOnlyList<LocalizationTemplateParser.TemplateNode> nodes,
        CultureInfo culture,
        object?[] args
    )
    {
        var sb = new StringBuilder();
        AppendNodes(sb, nodes, culture, args);
        return sb.ToString();
    }

    private static void AppendNodes(
        StringBuilder sb,
        IReadOnlyList<LocalizationTemplateParser.TemplateNode> nodes,
        CultureInfo culture,
        object?[] args
    )
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node is LocalizationTemplateParser.RawFormatNode raw)
            {
                sb.Append(raw.Text);
            }
            else if (node is LocalizationTemplateParser.PluralHashNode hash)
            {
                sb.Append('{');
                sb.Append(hash.ArgIndex.ToString(CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            else if (node is LocalizationTemplateParser.PluralBlockNode plural)
            {
                var rawValue =
                    plural.ArgIndex >= 0 && plural.ArgIndex < args.Length
                        ? args[plural.ArgIndex]
                        : null;
                var selected = SelectPluralCase(plural.Cases, rawValue, culture);
                AppendNodes(sb, selected.BodyNodes, culture, args);
            }
        }
    }

    private static LocalizationTemplateParser.PluralCaseNode SelectPluralCase(
        IReadOnlyList<LocalizationTemplateParser.PluralCaseNode> cases,
        object? rawValue,
        CultureInfo culture
    )
    {
        var hasNumber = TryConvertDouble(rawValue, out var num);

        // 1. 精确数字匹配 (=0, =1, =2), 使用解析阶段预计算的 ExactValue
        if (hasNumber)
        {
            for (var i = 0; i < cases.Count; i++)
            {
                var item = cases[i];
                if (item.ExactValue.HasValue && Math.Abs(num - item.ExactValue.Value) < 1e-9)
                    return item;
            }
        }

        // 2. 基于区域文化的 CLDR 复数分类匹配 (zero / one / two / few / many / other)
        var category = hasNumber ? ResolvePluralCategory(num, culture) : "other";
        for (var i = 0; i < cases.Count; i++)
        {
            var item = cases[i];
            if (
                item.ExactValue.HasValue is false
                && string.Equals(item.Selector, category, StringComparison.OrdinalIgnoreCase)
            )
            {
                return item;
            }
        }

        for (var i = 0; i < cases.Count; i++)
        {
            var item = cases[i];
            if (
                item.ExactValue.HasValue is false
                && string.Equals(item.Selector, "other", StringComparison.OrdinalIgnoreCase)
            )
            {
                return item;
            }
        }

        return cases[cases.Count - 1];
    }

    /// <summary>
    /// 轻量 CLDR 复数分类解析 (仅对整数值应用语言复数规则, 小数与非有限数值均归入 other)
    /// </summary>
    private static string ResolvePluralCategory(double value, CultureInfo culture)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return "other";

        var abs = Math.Abs(value);
        // 避免超过 long.MaxValue 边界的大浮点数强转为 long 溢出为负数
        const double maxSafeIntDouble = 9223372036854775808.0;
        var isInteger = abs < maxSafeIntDouble && Math.Abs(abs - Math.Truncate(abs)) < 1e-9;
        var intVal = isInteger ? (long)Math.Truncate(abs) : -1;
        var lang = culture?.TwoLetterISOLanguageName ?? string.Empty;

        // 东亚语言 (中/日/韩/越/泰等) 无语法复数分类, 仅靠精确 =0/=1 或 other
        if (
            string.Equals(lang, "zh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "ja", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "ko", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "vi", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "th", StringComparison.OrdinalIgnoreCase)
        )
        {
            // 兼顾常见简化模板 (如中文模板中写了 one{1 个文件} 时, 精确值为 1 仍允许命中 one)
            if (isInteger && intVal == 1)
                return "one";
            return "other";
        }

        // 法语 / 巴西葡萄牙语等: 0 与 1 归属 one
        if (
            string.Equals(lang, "fr", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "pt", StringComparison.OrdinalIgnoreCase)
        )
        {
            if (isInteger && (intVal == 0 || intVal == 1))
                return "one";
            return "other";
        }

        // 俄语 / 乌克兰语等东斯拉夫语族: one / few / many / other
        if (
            string.Equals(lang, "ru", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase)
        )
        {
            if (isInteger is false)
                return "other";
            var mod10 = intVal % 10;
            var mod100 = intVal % 100;
            if (mod10 == 1 && mod100 != 11)
                return "one";
            if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14))
                return "few";
            return "many";
        }

        // 波兰语: one / few / many / other
        if (string.Equals(lang, "pl", StringComparison.OrdinalIgnoreCase))
        {
            if (isInteger is false)
                return "other";
            if (intVal == 1)
                return "one";
            var mod10 = intVal % 10;
            var mod100 = intVal % 100;
            if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14))
                return "few";
            return "many";
        }

        // 阿拉伯语: zero / one / two / few / many / other
        if (string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase))
        {
            if (isInteger is false)
                return "other";
            if (intVal == 0)
                return "zero";
            if (intVal == 1)
                return "one";
            if (intVal == 2)
                return "two";
            var mod100 = intVal % 100;
            if (mod100 >= 3 && mod100 <= 10)
                return "few";
            if (mod100 >= 11 && mod100 <= 99)
                return "many";
            return "other";
        }

        // 默认英语/西欧规则: 整数 1 为 one, 其余 (含 0) 为 other
        if (isInteger && intVal == 1)
            return "one";
        return "other";
    }

    private static bool TryConvertDouble(object? value, out double number)
    {
        switch (value)
        {
            case int i:
                number = i;
                return true;
            case uint ui:
                number = ui;
                return true;
            case long l:
                number = l;
                return true;
            case ulong ul:
                number = ul;
                return true;
            case double d:
                number = d;
                return true;
            case float f:
                number = f;
                return true;
            case decimal m:
                number = (double)m;
                return true;
            case short s:
                number = s;
                return true;
            case ushort us:
                number = us;
                return true;
            case byte b:
                number = b;
                return true;
            case sbyte sb:
                number = sb;
                return true;
#if NET5_0_OR_GREATER
            case nint ni:
                number = ni;
                return true;
            case nuint nui:
                number = nui;
                return true;
#endif
            default:
                number = 0;
                return false;
        }
    }
}
