using System.Globalization;
using System.Text;

namespace HKW.Localization.Formatting;

/// <summary>
/// 运行时与源生成器共享的本地化模板与复数块词法/语法解析器
/// </summary>
internal static class LocalizationTemplateParser
{
    public const int MaxPluralDepth = 8;
    public const int MaxAlignmentMagnitude = 1_000_000;

    internal sealed class ParsedTemplate
    {
        public IReadOnlyList<TemplateNode> Nodes { get; }
        public IReadOnlyList<int> PlaceholderIndexes { get; }
        public bool HasPlural { get; }

        public ParsedTemplate(
            IReadOnlyList<TemplateNode> nodes,
            IReadOnlyList<int> placeholderIndexes,
            bool hasPlural
        )
        {
            Nodes = nodes;
            PlaceholderIndexes = placeholderIndexes;
            HasPlural = hasPlural;
        }
    }

    internal abstract class TemplateNode;

    /// <summary>
    /// 原始可直接交给 string.Format 处理的文本片段 (包含字面文本, 已转义的 {{ / }} 与标准占位符)
    /// </summary>
    internal sealed class RawFormatNode : TemplateNode
    {
        public string Text { get; }

        public RawFormatNode(string text)
        {
            Text = text;
        }
    }

    /// <summary>
    /// 复数分支内的 # 占位符节点 (格式化时展开为对应复数参数的 {argIndex})
    /// </summary>
    internal sealed class PluralHashNode : TemplateNode
    {
        public int ArgIndex { get; }

        public PluralHashNode(int argIndex)
        {
            ArgIndex = argIndex;
        }
    }

    /// <summary>
    /// 结构化复数块节点
    /// </summary>
    internal sealed class PluralBlockNode : TemplateNode
    {
        public int ArgIndex { get; }
        public IReadOnlyList<PluralCaseNode> Cases { get; }

        public PluralBlockNode(int argIndex, IReadOnlyList<PluralCaseNode> cases)
        {
            ArgIndex = argIndex;
            Cases = cases;
        }
    }

    /// <summary>
    /// 复数块精确数值选择器值 (优先十进制精确表示, 超出 decimal 范围时回退有限 double)
    /// </summary>
    internal readonly struct PluralExactValue : IEquatable<PluralExactValue>
    {
        public bool IsDecimal { get; }
        public decimal DecimalValue { get; }
        public double DoubleValue { get; }

        private PluralExactValue(decimal value)
        {
            IsDecimal = true;
            DecimalValue = value == 0m ? 0m : value;
            DoubleValue = 0;
        }

        private PluralExactValue(double value)
        {
            IsDecimal = false;
            DecimalValue = 0m;
            DoubleValue = value == 0d ? 0d : value;
        }

        public static PluralExactValue FromDecimal(decimal value) => new(value);

        public static PluralExactValue FromDouble(double value) => new(value);

        public bool Equals(PluralExactValue other)
        {
            if (IsDecimal && other.IsDecimal)
                return DecimalValue == other.DecimalValue;
            if (IsDecimal is false && other.IsDecimal is false)
                return DoubleValue == other.DoubleValue;

            var dec = IsDecimal ? DecimalValue : other.DecimalValue;
            var dbl = IsDecimal ? other.DoubleValue : DoubleValue;
            return EqualsDecimalAndDouble(dec, dbl);
        }

        public override bool Equals(object? obj) => obj is PluralExactValue other && Equals(other);

        public override int GetHashCode() =>
            IsDecimal ? DecimalValue.GetHashCode() : DoubleValue.GetHashCode();

        internal static bool EqualsDecimalAndDouble(decimal dec, double dbl)
        {
            if (double.IsNaN(dbl) || double.IsInfinity(dbl))
                return false;
            if (dbl == 0d)
                return dec == 0m;

            // 先检查是否在 decimal 可表示范围内; 对于大值/极小值, 直接转换成 decimal 再比对, 并逆转核验避免 double 舍入假相等
            try
            {
                var dblAsDecimal = (decimal)dbl;
                if (dblAsDecimal != dec)
                    return false;
                return (double)dec == dbl;
            }
            catch (OverflowException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 复数块单个分支节点 (预解析精确数值选择器与分支内部节点列表)
    /// </summary>
    internal sealed class PluralCaseNode
    {
        public string Selector { get; }
        public PluralExactValue? ExactValue { get; }
        public IReadOnlyList<TemplateNode> BodyNodes { get; }

        public PluralCaseNode(
            string selector,
            PluralExactValue? exactValue,
            IReadOnlyList<TemplateNode> bodyNodes
        )
        {
            Selector = selector;
            ExactValue = exactValue;
            BodyNodes = bodyNodes;
        }
    }

    public static bool TryParse(
        string template,
        int? maxPlaceholderIndex,
        out ParsedTemplate? result,
        out string? errorDetail
    )
    {
        errorDetail = null;
        if (string.IsNullOrEmpty(template))
        {
            result = new ParsedTemplate([], [], false);
            return true;
        }

        var indexes = new SortedSet<int>();
        var hasPlural = false;
        var pos = 0;

        if (
            TryParseNodes(
                template,
                ref pos,
                stopAtCloseBrace: false,
                pluralArgIndex: null,
                depth: 0,
                maxPlaceholderIndex: maxPlaceholderIndex,
                indexes: indexes,
                hasPlural: ref hasPlural,
                out var nodes,
                out errorDetail
            )
            is false
        )
        {
            result = null;
            return false;
        }

        result = new ParsedTemplate(nodes, indexes.ToArray(), hasPlural);
        return true;
    }

    private static bool TryParseNodes(
        string text,
        ref int pos,
        bool stopAtCloseBrace,
        int? pluralArgIndex,
        int depth,
        int? maxPlaceholderIndex,
        SortedSet<int> indexes,
        ref bool hasPlural,
        out List<TemplateNode> nodes,
        out string? errorDetail
    )
    {
        var resultNodes = new List<TemplateNode>();
        nodes = resultNodes;
        errorDetail = null;
        var raw = new StringBuilder();
        var escapedBraceDepth = 0;

        void FlushRaw()
        {
            if (raw.Length > 0)
            {
                resultNodes.Add(new RawFormatNode(raw.ToString()));
                raw.Length = 0;
            }
        }

        while (pos < text.Length)
        {
            var ch = text[pos];

            if (pluralArgIndex.HasValue)
            {
                // 复数分支内的单引号 ICU 转义: '' -> ', '{' -> {{, '}' -> }}, '#' -> #
                if (ch == '\'')
                {
                    if (pos + 1 < text.Length && text[pos + 1] == '\'')
                    {
                        raw.Append('\'');
                        pos += 2;
                        continue;
                    }

                    if (
                        pos + 2 < text.Length
                        && (text[pos + 1] == '{' || text[pos + 1] == '}' || text[pos + 1] == '#')
                        && text[pos + 2] == '\''
                    )
                    {
                        var escapedChar = text[pos + 1];
                        if (escapedChar == '{')
                            raw.Append("{{");
                        else if (escapedChar == '}')
                            raw.Append("}}");
                        else
                            raw.Append('#');
                        pos += 3;
                        continue;
                    }
                }

                // 兼容 \# 字面转义
                if (ch == '\\' && pos + 1 < text.Length && text[pos + 1] == '#')
                {
                    raw.Append('#');
                    pos += 2;
                    continue;
                }

                if (ch == '#')
                {
                    FlushRaw();
                    resultNodes.Add(new PluralHashNode(pluralArgIndex.Value));
                    pos++;
                    continue;
                }
            }

            if (ch == '{')
            {
                if (pos + 1 < text.Length && text[pos + 1] == '{')
                {
                    if (stopAtCloseBrace)
                        escapedBraceDepth++;
                    raw.Append("{{");
                    pos += 2;
                    continue;
                }

                if (
                    TryParsePluralBlock(
                        text,
                        pos,
                        depth,
                        maxPlaceholderIndex,
                        indexes,
                        ref hasPlural,
                        out var pluralNode,
                        out var pluralEnd,
                        out var pluralError
                    )
                )
                {
                    FlushRaw();
                    resultNodes.Add(pluralNode!);
                    hasPlural = true;
                    pos = pluralEnd + 1;
                    continue;
                }

                if (pluralError is not null)
                {
                    errorDetail = pluralError;
                    return false;
                }

                if (
                    TryScanStandardPlaceholder(
                        text,
                        pos,
                        maxPlaceholderIndex,
                        indexes,
                        out var placeholderEnd,
                        out var placeholderError
                    )
                )
                {
                    raw.Append(text, pos, placeholderEnd - pos + 1);
                    pos = placeholderEnd + 1;
                    continue;
                }

                errorDetail = placeholderError ?? "{";
                return false;
            }

            if (ch == '}')
            {
                if (stopAtCloseBrace)
                {
                    if (escapedBraceDepth > 0 && pos + 1 < text.Length && text[pos + 1] == '}')
                    {
                        escapedBraceDepth--;
                        raw.Append("}}");
                        pos += 2;
                        continue;
                    }

                    if (escapedBraceDepth != 0)
                    {
                        errorDetail = "Unbalanced escaped braces inside plural branch.";
                        return false;
                    }

                    FlushRaw();
                    pos++;
                    return true;
                }

                if (pos + 1 < text.Length && text[pos + 1] == '}')
                {
                    raw.Append("}}");
                    pos += 2;
                    continue;
                }

                errorDetail = "}";
                return false;
            }

            raw.Append(ch);
            pos++;
        }

        if (stopAtCloseBrace)
        {
            errorDetail = "Unbalanced braces inside plural branch.";
            return false;
        }

        FlushRaw();
        return true;
    }

    private static bool TryScanStandardPlaceholder(
        string template,
        int startBrace,
        int? maxPlaceholderIndex,
        SortedSet<int> indexes,
        out int closingBrace,
        out string? error
    )
    {
        closingBrace = -1;
        error = null;

        var start = startBrace + 1;
        var pos = start;
        var digitStart = pos;
        while (pos < template.Length && IsAsciiDigit(template[pos]))
            pos++;

        if (pos == digitStart)
        {
            var previewEnd = template.IndexOf('}', start);
            error =
                previewEnd >= 0
                    ? template.Substring(startBrace, previewEnd - startBrace + 1)
                    : template.Substring(startBrace);
            return false;
        }

        var token = template.Substring(start, pos - start);
        if (
            int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                is false
            || idx < 0
            || (maxPlaceholderIndex.HasValue && idx > maxPlaceholderIndex.Value)
        )
        {
            error = token;
            return false;
        }

        // 标准 .NET 复合格式: {index[,alignment][:formatString]} (仅支持可选负号 '-', 不允许 '+')
        // 对齐值前后允许空白 (遵循 .NET CompositeFormat / string.Format 规则, 索引后紧跟的空白需先跳过)
        while (pos < template.Length && template[pos] == ' ')
            pos++;

        if (pos < template.Length && template[pos] == ',')
        {
            pos++;
            while (pos < template.Length && template[pos] == ' ')
                pos++;
            var alignTokenStart = pos;
            if (pos < template.Length && template[pos] == '-')
                pos++;
            var alignDigitStart = pos;
            while (pos < template.Length && IsAsciiDigit(template[pos]))
                pos++;
            if (pos == alignDigitStart)
            {
                error = template.Substring(startBrace, Math.Min(24, template.Length - startBrace));
                return false;
            }

            var alignToken = template.Substring(alignTokenStart, pos - alignTokenStart);
            if (
                int.TryParse(
                    alignToken,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var alignVal
                )
                    is false
                || Math.Abs((long)alignVal) > MaxAlignmentMagnitude
            )
            {
                error = template.Substring(startBrace, Math.Min(24, template.Length - startBrace));
                return false;
            }

            while (pos < template.Length && template[pos] == ' ')
                pos++;
        }

        if (pos < template.Length && template[pos] == ':')
        {
            pos++;
            while (pos < template.Length && template[pos] != '}')
            {
                if (template[pos] == '{')
                {
                    error = template.Substring(
                        startBrace,
                        Math.Min(24, template.Length - startBrace)
                    );
                    return false;
                }
                pos++;
            }
        }

        if (pos >= template.Length || template[pos] != '}')
        {
            error = template.Substring(startBrace);
            return false;
        }

        indexes.Add(idx);
        closingBrace = pos;
        return true;
    }

    private static bool TryParsePluralBlock(
        string text,
        int startBrace,
        int depth,
        int? maxPlaceholderIndex,
        SortedSet<int> indexes,
        ref bool hasPlural,
        out PluralBlockNode? pluralNode,
        out int closingBrace,
        out string? error
    )
    {
        pluralNode = null;
        closingBrace = -1;
        error = null;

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

        // 单次解析最多允许 MaxPluralDepth 层嵌套 (depth 范围 0..MaxPluralDepth)
        if (depth > MaxPluralDepth)
        {
            error = $"Maximum plural nesting depth ({MaxPluralDepth}) exceeded.";
            return false;
        }

        if (
            int.TryParse(
                idxToken,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var argIndex
            )
                is false
            || argIndex < 0
            || (maxPlaceholderIndex.HasValue && argIndex > maxPlaceholderIndex.Value)
        )
        {
            error = idxToken;
            return false;
        }

        indexes.Add(argIndex);
        var pos = comma2 + 1;
        var cases = new List<PluralCaseNode>();
        var seenCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExactValues = new List<PluralExactValue>();
        var hasOtherCase = false;

        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos < text.Length && text[pos] == '}')
            {
                if (cases.Count == 0 || hasOtherCase is false)
                {
                    error = "Plural block must define an 'other' branch.";
                    return false;
                }

                closingBrace = pos;
                pluralNode = new PluralBlockNode(argIndex, cases);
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

            if (TryValidatePluralSelector(selector, out var exactValue) is false)
            {
                error = selector;
                return false;
            }

            if (exactValue.HasValue)
            {
                var value = exactValue.Value;
                foreach (var existing in seenExactValues)
                {
                    if (existing.Equals(value))
                    {
                        error = $"Duplicate plural selector '{selector}'.";
                        return false;
                    }
                }
                seenExactValues.Add(value);
            }
            else if (seenCategories.Add(selector) is false)
            {
                error = $"Duplicate plural selector '{selector}'.";
                return false;
            }

            if (string.Equals(selector, "other", StringComparison.OrdinalIgnoreCase))
                hasOtherCase = true;

            // 跳过分支左大括号 '{' 并直接单遍递归解析分支体
            pos++;
            if (
                TryParseNodes(
                    text,
                    ref pos,
                    stopAtCloseBrace: true,
                    pluralArgIndex: argIndex,
                    depth: depth + 1,
                    maxPlaceholderIndex: maxPlaceholderIndex,
                    indexes: indexes,
                    hasPlural: ref hasPlural,
                    out var bodyNodes,
                    out var bodyError
                )
                is false
            )
            {
                error = bodyError ?? "Unbalanced braces inside plural branch.";
                return false;
            }

            cases.Add(new PluralCaseNode(selector, exactValue, bodyNodes));
        }

        error = "Unterminated plural block.";
        return false;
    }

    private static bool TryValidatePluralSelector(string selector, out PluralExactValue? exactValue)
    {
        exactValue = null;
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
            var numericToken = selector.Substring(1);
            var mantissa = numericToken;
            var exponentIndex = mantissa.IndexOfAny(['e', 'E']);
            if (exponentIndex >= 0)
                mantissa = mantissa.Substring(0, exponentIndex);
            var hasNonZeroSignificand = mantissa.Any(ch => ch is >= '1' and <= '9');

            if (
                decimal.TryParse(
                    numericToken,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var decParsed
                )
            )
            {
                if (decParsed == 0m && hasNonZeroSignificand)
                    return false;

                exactValue = PluralExactValue.FromDecimal(decParsed);
                return true;
            }

            if (
                double.TryParse(
                    numericToken,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var doubleParsed
                )
                && double.IsNaN(doubleParsed) is false
                && double.IsInfinity(doubleParsed) is false
            )
            {
                if (doubleParsed == 0d && hasNonZeroSignificand)
                    return false;

                exactValue = PluralExactValue.FromDouble(doubleParsed);
                return true;
            }
        }

        return false;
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

    private static bool IsAsciiDigit(char ch) => ch >= '0' && ch <= '9';
}
