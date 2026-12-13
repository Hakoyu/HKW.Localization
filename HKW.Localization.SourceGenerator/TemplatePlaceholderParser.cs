using System.Globalization;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 本地化模板占位符与复数块语法扫描器
/// </summary>
internal static class TemplatePlaceholderParser
{
    public const int MaxPlaceholderCount = 32;

    public static List<int> ExtractPlaceholders(string template, out string? invalidDetail)
    {
        invalidDetail = null;
        var indexes = new SortedSet<int>();
        if (string.IsNullOrEmpty(template))
            return [];

        if (ScanTemplateSegment(template, indexes, out invalidDetail) is false)
            return [];

        return indexes.ToList();
    }

    private static bool ScanTemplateSegment(
        string template,
        SortedSet<int> indexes,
        out string? invalidDetail
    )
    {
        invalidDetail = null;
        var i = 0;
        while (i < template.Length)
        {
            var ch = template[i];
            if (ch == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                if (
                    TryScanPluralBlock(template, i, indexes, out var pluralEnd, out var pluralError)
                )
                {
                    i = pluralEnd + 1;
                    continue;
                }

                if (pluralError is not null)
                {
                    invalidDetail = pluralError;
                    return false;
                }

                if (
                    TryScanStandardPlaceholder(
                        template,
                        i,
                        indexes,
                        out var placeholderEnd,
                        out var placeholderError
                    )
                )
                {
                    i = placeholderEnd + 1;
                    continue;
                }

                invalidDetail = placeholderError ?? "{";
                return false;
            }

            if (ch == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}')
                {
                    i += 2;
                    continue;
                }

                invalidDetail = "}";
                return false;
            }

            i++;
        }

        return true;
    }

    private static bool TryScanStandardPlaceholder(
        string template,
        int startBrace,
        SortedSet<int> indexes,
        out int closingBrace,
        out string? error
    )
    {
        closingBrace = -1;
        error = null;

        var start = startBrace + 1;
        var pos = start;
        if (pos < template.Length && template[pos] == '-')
            pos++;
        var digitStart = pos;
        while (pos < template.Length && char.IsDigit(template[pos]))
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
            || idx >= MaxPlaceholderCount
        )
        {
            error = token;
            return false;
        }

        // 标准 .NET 复合格式: {index[,alignment][:formatString]}
        if (pos < template.Length && template[pos] == ',')
        {
            pos++;
            while (pos < template.Length && char.IsWhiteSpace(template[pos]))
                pos++;
            if (pos < template.Length && (template[pos] == '+' || template[pos] == '-'))
                pos++;
            var alignStart = pos;
            while (pos < template.Length && char.IsDigit(template[pos]))
                pos++;
            if (pos == alignStart)
            {
                error = template.Substring(startBrace, Math.Min(24, template.Length - startBrace));
                return false;
            }
            while (pos < template.Length && char.IsWhiteSpace(template[pos]))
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

    private static bool TryScanPluralBlock(
        string text,
        int startBrace,
        SortedSet<int> indexes,
        out int closingBrace,
        out string? error
    )
    {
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

        if (
            int.TryParse(
                idxToken,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var argIndex
            )
                is false
            || argIndex < 0
            || argIndex >= MaxPlaceholderCount
        )
        {
            error = idxToken;
            return false;
        }

        indexes.Add(argIndex);
        var pos = comma2 + 1;
        var caseCount = 0;

        while (pos < text.Length)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                pos++;

            if (pos < text.Length && text[pos] == '}')
            {
                if (caseCount == 0)
                {
                    error = text.Substring(startBrace, pos - startBrace + 1);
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
                error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
                return false;
            }

            pos++;
            var bodyStart = pos;
            var depth = 1;
            var escapedBraceBalance = 0;
            while (pos < text.Length && depth > 0)
            {
                if (text[pos] == '{')
                {
                    if (pos + 1 < text.Length && text[pos + 1] == '{')
                    {
                        escapedBraceBalance++;
                        pos += 2;
                        continue;
                    }
                    depth++;
                    pos++;
                }
                else if (text[pos] == '}')
                {
                    if (depth > 1)
                    {
                        depth--;
                        pos++;
                    }
                    else if (
                        escapedBraceBalance > 0
                        && pos + 1 < text.Length
                        && text[pos + 1] == '}'
                    )
                    {
                        escapedBraceBalance--;
                        pos += 2;
                    }
                    else
                    {
                        depth--;
                        pos++;
                    }
                }
                else
                {
                    pos++;
                }
            }

            if (depth != 0 || escapedBraceBalance != 0)
            {
                error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
                return false;
            }

            var body = text.Substring(bodyStart, pos - bodyStart - 1);
            if (ScanTemplateSegment(body, indexes, out var bodyError) is false)
            {
                error = bodyError;
                return false;
            }

            caseCount++;
        }

        error = text.Substring(startBrace, Math.Min(32, text.Length - startBrace));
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
}
