using System.Globalization;
using System.Text;

namespace HKW.Localization.Formatting;

/// <summary>
/// 默认文本格式化器: 支持标准 .NET 索引格式 ({0}, {0:N2}) 与轻量 ICU 风格复数语法 ({0, plural, =0{无} one{1项} other{{0}项}} 或 other{#项})
/// </summary>
public sealed class DefaultTextFormatter : ITextFormatter
{
    private const int MaxPluralDepth = 8;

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
        var hasPluralKeyword =
            template.IndexOf('{') >= 0
            && template.IndexOf(',') >= 0
            && template.IndexOf("plural", StringComparison.OrdinalIgnoreCase) >= 0;

        if (safeArgs.Length == 0 && hasPluralKeyword is false)
        {
            if (template.IndexOf('{') < 0 && template.IndexOf('}') < 0)
            {
                formatted = template;
                return true;
            }

            try
            {
                formatted = string.Format(culture, template, safeArgs);
                return true;
            }
            catch (FormatException ex)
            {
                error = ex;
                formatted = template;
                return false;
            }
        }

        try
        {
            var processed = hasPluralKeyword
                ? ExpandPluralBlocks(template, culture, safeArgs, depth: 0)
                : template;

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

    private static string ExpandPluralBlocks(
        string template,
        CultureInfo culture,
        object?[] args,
        int depth
    )
    {
        if (depth > MaxPluralDepth)
            throw new FormatException($"Maximum plural nesting depth ({MaxPluralDepth}) exceeded.");

        var sb = new StringBuilder(template.Length);
        var i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    sb.Append("{{");
                    i += 2;
                    continue;
                }

                if (
                    TryParsePluralBlock(
                        template,
                        i,
                        out var argIndex,
                        out var cases,
                        out var endIdx,
                        out var pluralError
                    )
                )
                {
                    var selected = SelectPluralCase(
                        cases,
                        argIndex >= 0 && argIndex < args.Length ? args[argIndex] : null,
                        culture
                    );
                    var expanded = ReplaceHashPlaceholder(selected, argIndex, depth);
                    if (
                        expanded.IndexOf('{') >= 0
                        && expanded.IndexOf(',') >= 0
                        && expanded.IndexOf("plural", StringComparison.OrdinalIgnoreCase) >= 0
                    )
                        expanded = ExpandPluralBlocks(expanded, culture, args, depth + 1);
                    sb.Append(expanded);
                    i = endIdx + 1;
                    continue;
                }

                if (pluralError is not null)
                    throw new FormatException(pluralError);
            }
            else if (template[i] == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                sb.Append("}}");
                i += 2;
                continue;
            }

            sb.Append(template[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string ReplaceHashPlaceholder(string body, int argIndex, int depth)
    {
        if (body.IndexOf('#') < 0)
            return body;

        var replacement = "{" + argIndex.ToString(CultureInfo.InvariantCulture) + "}";
        var sb = new StringBuilder(body.Length + 8);
        var i = 0;

        while (i < body.Length)
        {
            var ch = body[i];

            // 支持 \# 与 ICU '#' 字面转义, 避免破坏字面 # 字符
            if (ch == '\\' && i + 1 < body.Length && body[i + 1] == '#')
            {
                sb.Append('#');
                i += 2;
                continue;
            }

            if (ch == '\'' && i + 2 < body.Length && body[i + 1] == '#' && body[i + 2] == '\'')
            {
                sb.Append('#');
                i += 3;
                continue;
            }

            if (ch == '#')
            {
                sb.Append(replacement);
                i++;
                continue;
            }

            if (ch == '{')
            {
                if (i + 1 < body.Length && body[i + 1] == '{')
                {
                    sb.Append("{{");
                    i += 2;
                    continue;
                }

                // 遇到内层复数块时完整原样保留, 避免把内层的 # 替换成外层参数索引
                if (TryParsePluralBlock(body, i, out _, out _, out var nestedEnd, out _, depth + 1))
                {
                    sb.Append(body, i, nestedEnd - i + 1);
                    i = nestedEnd + 1;
                    continue;
                }

                // 普通内层占位符 (如 {0:#.##}) 原样保留至闭合 '}'
                var closeIdx = i + 1;
                while (closeIdx < body.Length && body[closeIdx] != '}' && body[closeIdx] != '{')
                    closeIdx++;

                if (closeIdx < body.Length && body[closeIdx] == '}')
                {
                    sb.Append(body, i, closeIdx - i + 1);
                    i = closeIdx + 1;
                    continue;
                }

                sb.Append(ch);
                i++;
                continue;
            }

            if (ch == '}' && i + 1 < body.Length && body[i + 1] == '}')
            {
                sb.Append("}}");
                i += 2;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryParsePluralBlock(
        string text,
        int startBrace,
        out int argIndex,
        out List<(string Selector, string Body)> cases,
        out int closingBrace,
        out string? error,
        int depth = 0
    )
    {
        argIndex = -1;
        cases = [];
        closingBrace = -1;
        error = null;

        if (depth > MaxPluralDepth)
        {
            error = $"Maximum plural nesting depth ({MaxPluralDepth}) exceeded.";
            return false;
        }

        var comma1 = FindCommaBeforeCloseBrace(text, startBrace + 1);
        if (comma1 < 0)
            return false;

        var idxToken = text.Substring(startBrace + 1, comma1 - startBrace - 1).Trim();
        if (string.IsNullOrEmpty(idxToken))
            return false;

        var comma2 = FindCommaBeforeCloseBrace(text, comma1 + 1);
        if (comma2 < 0)
            return false;

        var kindToken = text.Substring(comma1 + 1, comma2 - comma1 - 1).Trim();
        if (string.Equals(kindToken, "plural", StringComparison.OrdinalIgnoreCase) is false)
            return false;

        if (
            int.TryParse(idxToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out argIndex)
                is false
            || argIndex < 0
        )
        {
            error = $"Invalid plural argument index '{idxToken}'.";
            return false;
        }

        var pos = comma2 + 1;
        var hasOtherCase = false;
        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos < text.Length && text[pos] == '}')
            {
                if (cases.Count == 0)
                {
                    error = "Plural block must contain at least an 'other' branch.";
                    return false;
                }
                if (hasOtherCase is false)
                {
                    error = "Plural block must define an 'other' branch.";
                    return false;
                }

                closingBrace = pos;
                return true;
            }

            var selStart = pos;
            while (
                pos < text.Length
                && text[pos] != '{'
                && text[pos] != '}'
                && char.IsWhiteSpace(text[pos]) is false
            )
                pos++;
            var selector = text.Substring(selStart, pos - selStart).Trim();

            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos >= text.Length || text[pos] != '{' || string.IsNullOrEmpty(selector))
            {
                error = "Malformed plural case syntax.";
                return false;
            }

            if (IsValidPluralSelector(selector) is false)
            {
                error = $"Invalid plural selector '{selector}'.";
                return false;
            }

            if (string.Equals(selector, "other", StringComparison.OrdinalIgnoreCase))
                hasOtherCase = true;

            // 读取嵌套平衡大括号内部文本, 遇到内层复数块时递归完整跳过以隔离不同层级的转义大括号
            if (TryReadPluralCaseBody(text, pos, depth, out var body, out var nextPos) is false)
            {
                error = "Unbalanced braces inside plural branch.";
                return false;
            }

            pos = nextPos;
            cases.Add((selector, body));
        }

        error = "Unterminated plural block.";
        return false;
    }

    private static bool TryReadPluralCaseBody(
        string text,
        int openBraceIndex,
        int depth,
        out string body,
        out int nextPosition
    )
    {
        body = string.Empty;
        nextPosition = openBraceIndex;
        var pos = openBraceIndex + 1;
        var bodyStart = pos;
        var escapedCount = 0;

        while (pos < text.Length)
        {
            var ch = text[pos];
            if (ch == '{')
            {
                if (pos + 1 < text.Length && text[pos + 1] == '{')
                {
                    escapedCount++;
                    pos += 2;
                    continue;
                }

                // 若遇到内层嵌套复数块, 递归完整跳过该复数块以避免其分支语法与外层转义大括号混淆
                if (
                    TryParsePluralBlock(
                        text,
                        pos,
                        out _,
                        out _,
                        out var nestedPluralEnd,
                        out var nestedError,
                        depth + 1
                    )
                )
                {
                    pos = nestedPluralEnd + 1;
                    continue;
                }
                if (nestedError is not null)
                    return false;

                // 普通内层占位符 (如 {0}, {0:N2}), 查找到对应闭合 '}'
                var closeIdx = pos + 1;
                while (closeIdx < text.Length && text[closeIdx] != '}' && text[closeIdx] != '{')
                    closeIdx++;

                if (closeIdx >= text.Length || text[closeIdx] != '}')
                    return false;

                pos = closeIdx + 1;
                continue;
            }

            if (ch == '}')
            {
                if (escapedCount > 0 && pos + 1 < text.Length && text[pos + 1] == '}')
                {
                    escapedCount--;
                    pos += 2;
                    continue;
                }

                if (escapedCount != 0)
                    return false;

                body = text.Substring(bodyStart, pos - bodyStart);
                nextPosition = pos + 1;
                return true;
            }

            pos++;
        }

        return false;
    }

    private static bool IsValidPluralSelector(string selector)
    {
        if (
            string.Equals(selector, "zero", StringComparison.OrdinalIgnoreCase)
            || string.Equals(selector, "one", StringComparison.OrdinalIgnoreCase)
            || string.Equals(selector, "two", StringComparison.OrdinalIgnoreCase)
            || string.Equals(selector, "few", StringComparison.OrdinalIgnoreCase)
            || string.Equals(selector, "many", StringComparison.OrdinalIgnoreCase)
            || string.Equals(selector, "other", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        if (selector.Length > 1 && selector[0] == '=')
        {
            return double.TryParse(
                    selector.Substring(1),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var parsed
                )
                && double.IsNaN(parsed) is false
                && double.IsInfinity(parsed) is false;
        }

        return false;
    }

    private static string SelectPluralCase(
        List<(string Selector, string Body)> cases,
        object? rawValue,
        CultureInfo culture
    )
    {
        var hasNumber = TryConvertDouble(rawValue, out var num);

        // 1. 精确数字匹配 (=0, =1, =2)
        if (hasNumber)
        {
            foreach (var (selector, body) in cases)
            {
                if (
                    selector.Length > 1
                    && selector[0] == '='
                    && double.TryParse(
                        selector.Substring(1),
                        NumberStyles.Any,
                        CultureInfo.InvariantCulture,
                        out var target
                    )
                    && Math.Abs(num - target) < 1e-9
                )
                {
                    return body;
                }
            }
        }

        // 2. 基于区域文化的 CLDR 复数分类匹配 (zero / one / two / few / many / other)
        var category = hasNumber ? ResolvePluralCategory(num, culture) : "other";
        foreach (var (selector, body) in cases)
        {
            if (string.Equals(selector, category, StringComparison.OrdinalIgnoreCase))
                return body;
        }

        foreach (var (selector, body) in cases)
        {
            if (string.Equals(selector, "other", StringComparison.OrdinalIgnoreCase))
                return body;
        }

        return cases[cases.Count - 1].Body;
    }

    private static int FindCommaBeforeCloseBrace(string text, int startIndex)
    {
        for (var i = startIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == ',')
                return i;
            if (ch == '}' || ch == '{')
                return -1;
        }
        return -1;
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
