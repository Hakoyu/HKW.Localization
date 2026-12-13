using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Localization.SourceGenerator;

/// <summary>
/// 专用于 Roslyn 源生成器的零依赖轻量 JSON 解析器 (支持嵌套对象, $meta 跳过, 注释, 标准转义以及精确源码位置追踪)
/// </summary>
internal static class MinimalJsonFlattener
{
    private const int MaxNestingDepth = 64;

    public sealed class ParseResult
    {
        public bool Succeed { get; }
        public string? ErrorMessage { get; }
        public TextSpan ErrorSpan { get; }
        public LinePositionSpan ErrorLineSpan { get; }
        public List<JsonEntry> Entries { get; }

        public ParseResult(
            bool succeed,
            string? errorMessage,
            TextSpan errorSpan,
            LinePositionSpan errorLineSpan,
            List<JsonEntry> entries
        )
        {
            Succeed = succeed;
            ErrorMessage = errorMessage;
            ErrorSpan = errorSpan;
            ErrorLineSpan = errorLineSpan;
            Entries = entries;
        }
    }

    public sealed class JsonEntry : IEquatable<JsonEntry>
    {
        public string RawKey { get; }
        public string Value { get; }
        public TextSpan KeySpan { get; }
        public LinePositionSpan KeyLineSpan { get; }
        public TextSpan ValueSpan { get; }
        public LinePositionSpan ValueLineSpan { get; }

        public JsonEntry(
            string rawKey,
            string value,
            TextSpan keySpan,
            LinePositionSpan keyLineSpan,
            TextSpan valueSpan,
            LinePositionSpan valueLineSpan
        )
        {
            RawKey = rawKey;
            Value = value;
            KeySpan = keySpan;
            KeyLineSpan = keyLineSpan;
            ValueSpan = valueSpan;
            ValueLineSpan = valueLineSpan;
        }

        public bool Equals(JsonEntry? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;

            return string.Equals(RawKey, other.RawKey, StringComparison.Ordinal)
                && string.Equals(Value, other.Value, StringComparison.Ordinal)
                && KeySpan.Equals(other.KeySpan)
                && KeyLineSpan.Equals(other.KeyLineSpan)
                && ValueSpan.Equals(other.ValueSpan)
                && ValueLineSpan.Equals(other.ValueLineSpan);
        }

        public override bool Equals(object? obj) => obj is JsonEntry other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = StringComparer.Ordinal.GetHashCode(RawKey);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Value);
                hash = (hash * 397) ^ KeySpan.GetHashCode();
                hash = (hash * 397) ^ KeyLineSpan.GetHashCode();
                hash = (hash * 397) ^ ValueSpan.GetHashCode();
                hash = (hash * 397) ^ ValueLineSpan.GetHashCode();
                return hash;
            }
        }
    }

    public static ParseResult Parse(string text)
    {
        var entries = new List<JsonEntry>();
        var src = text ?? string.Empty;
        var lineIndex = new LineIndex(src);
        var reader = new JsonReader(src, lineIndex);
        try
        {
            reader.SkipWhitespace();
            reader.ReadObject(prefix: string.Empty, entries, isRoot: true, depth: 1);
            reader.SkipWhitespace();
            if (reader.IsEof is false)
            {
                var pos = reader.Position;
                var span = new TextSpan(pos, Math.Min(1, src.Length - pos));
                return new ParseResult(
                    false,
                    $"Unexpected trailing character '{reader.Peek()}' at position {pos}.",
                    span,
                    lineIndex.GetLinePositionSpan(span),
                    entries
                );
            }
            return new ParseResult(true, null, default, default, entries);
        }
        catch (JsonParseException ex)
        {
            var span = ClampSpan(src, ex.Span);
            return new ParseResult(
                false,
                ex.Message,
                span,
                lineIndex.GetLinePositionSpan(span),
                entries
            );
        }
    }

    private static TextSpan ClampSpan(string src, TextSpan span)
    {
        if (src.Length == 0)
            return default;
        var start = Math.Max(0, Math.Min(span.Start, src.Length));
        var end = Math.Max(start, Math.Min(span.End, src.Length));
        return TextSpan.FromBounds(start, end);
    }

    /// <summary>
    /// 预计算行首偏移表, 将行列号查找复杂度从 O(N) 降至 O(log L)
    /// </summary>
    private sealed class LineIndex
    {
        private readonly int _length;
        private readonly List<int> _lineStarts;

        public LineIndex(string src)
        {
            _length = src.Length;
            _lineStarts = [0];
            for (var i = 0; i < src.Length; i++)
            {
                var ch = src[i];
                if (ch == '\r')
                {
                    if (i + 1 < src.Length && src[i + 1] == '\n')
                        i++;
                    _lineStarts.Add(i + 1);
                }
                else if (ch == '\n')
                {
                    _lineStarts.Add(i + 1);
                }
            }
        }

        public LinePositionSpan GetLinePositionSpan(TextSpan span) =>
            new(GetLinePosition(span.Start), GetLinePosition(span.End));

        private LinePosition GetLinePosition(int offset)
        {
            var clamped = Math.Max(0, Math.Min(offset, _length));
            var lo = 0;
            var hi = _lineStarts.Count - 1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                var start = _lineStarts[mid];
                if (start == clamped)
                    return new LinePosition(mid, 0);
                if (start < clamped)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            var line = Math.Max(0, hi);
            return new LinePosition(line, clamped - _lineStarts[line]);
        }
    }

    private sealed class JsonParseException : FormatException
    {
        public TextSpan Span { get; }

        public JsonParseException(string message, TextSpan span)
            : base(message)
        {
            Span = span;
        }
    }

    private sealed class JsonReader
    {
        private readonly string _src;
        private readonly LineIndex _lineIndex;
        private readonly HashSet<string> _flattenedKeys = [with(StringComparer.Ordinal)];
        public int Position { get; private set; }
        public bool IsEof => Position >= _src.Length;

        public JsonReader(string src, LineIndex lineIndex)
        {
            _src = src ?? string.Empty;
            _lineIndex = lineIndex;
            if (_src.Length > 0 && _src[0] == '\uFEFF')
                Position = 1;
        }

        public char Peek() => IsEof ? '\0' : _src[Position];

        public void SkipWhitespace()
        {
            while (IsEof is false)
            {
                var ch = _src[Position];
                if (char.IsWhiteSpace(ch))
                {
                    Position++;
                    continue;
                }
                if (ch == '/' && Position + 1 < _src.Length)
                {
                    var next = _src[Position + 1];
                    if (next == '/')
                    {
                        Position += 2;
                        while (IsEof is false && _src[Position] != '\n')
                            Position++;
                        continue;
                    }
                    if (next == '*')
                    {
                        var commentStart = Position;
                        Position += 2;
                        var closed = false;
                        while (Position + 1 < _src.Length)
                        {
                            if (_src[Position] == '*' && _src[Position + 1] == '/')
                            {
                                Position += 2;
                                closed = true;
                                break;
                            }
                            Position++;
                        }
                        if (closed is false)
                        {
                            throw new JsonParseException(
                                $"Unterminated block comment starting at position {commentStart}.",
                                new TextSpan(commentStart, Math.Min(2, _src.Length - commentStart))
                            );
                        }
                        continue;
                    }
                }
                break;
            }
        }

        public void ReadObject(string prefix, List<JsonEntry> entries, bool isRoot, int depth)
        {
            if (depth > MaxNestingDepth)
            {
                throw new JsonParseException(
                    $"Maximum JSON nesting depth ({MaxNestingDepth}) exceeded at position {Position}.",
                    new TextSpan(Position, Math.Min(1, _src.Length - Position))
                );
            }

            Expect('{');
            SkipWhitespace();
            if (Peek() == '}')
            {
                Position++;
                return;
            }

            var objectKeys = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                SkipWhitespace();
                if (Peek() == '}')
                {
                    Position++;
                    return;
                }

                var (key, keySpan) = ReadStringWithSpan();
                if (
                    (isRoot && string.Equals(key, "$meta", StringComparison.Ordinal)) is false
                    && string.IsNullOrEmpty(key)
                )
                {
                    throw new JsonParseException(
                        $"Localization JSON key cannot be empty at position {keySpan.Start}.",
                        keySpan
                    );
                }

                if (objectKeys.Add(key) is false)
                {
                    var duplicateKey = string.IsNullOrEmpty(prefix) ? key : $"{prefix}.{key}";
                    throw new JsonParseException(
                        $"Duplicate JSON key '{duplicateKey}' at position {keySpan.Start}.",
                        keySpan
                    );
                }

                SkipWhitespace();
                Expect(':');
                SkipWhitespace();

                if (isRoot && string.Equals(key, "$meta", StringComparison.Ordinal))
                {
                    SkipAnyValue(depth + 1);
                }
                else
                {
                    var fullKey = string.IsNullOrEmpty(prefix) ? key : $"{prefix}.{key}";
                    var nextChar = Peek();
                    if (nextChar == '"')
                    {
                        if (_flattenedKeys.Add(fullKey) is false)
                        {
                            throw new JsonParseException(
                                $"Duplicate flattened JSON key '{fullKey}' at position {keySpan.Start}.",
                                keySpan
                            );
                        }

                        var (val, valSpan) = ReadStringWithSpan();
                        entries.Add(
                            new JsonEntry(
                                fullKey,
                                val,
                                keySpan,
                                _lineIndex.GetLinePositionSpan(keySpan),
                                valSpan,
                                _lineIndex.GetLinePositionSpan(valSpan)
                            )
                        );
                    }
                    else if (nextChar == '{')
                    {
                        ReadObject(fullKey, entries, isRoot: false, depth: depth + 1);
                    }
                    else
                    {
                        throw new JsonParseException(
                            $"Localization leaf '{fullKey}' must be a JSON string or nested object (pos {Position}).",
                            new TextSpan(Position, Math.Min(1, _src.Length - Position))
                        );
                    }
                }

                SkipWhitespace();
                if (Peek() == ',')
                {
                    Position++;
                    continue;
                }
                if (Peek() == '}')
                {
                    Position++;
                    return;
                }
                throw new JsonParseException(
                    $"Expected ',' or '}}' at position {Position}.",
                    new TextSpan(Position, Math.Min(1, _src.Length - Position))
                );
            }
        }

        private void SkipAnyValue(int depth)
        {
            SkipWhitespace();
            var ch = Peek();
            if (ch == '"')
            {
                ReadStringWithSpan();
            }
            else if (ch == '{')
            {
                EnsureAllowedNestingDepth(depth);
                Expect('{');
                SkipWhitespace();
                if (Peek() == '}')
                {
                    Position++;
                    return;
                }

                var objectKeys = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    SkipWhitespace();
                    if (Peek() == '}')
                    {
                        Position++;
                        return;
                    }

                    var (key, keySpan) = ReadStringWithSpan();
                    if (objectKeys.Add(key) is false)
                    {
                        throw new JsonParseException(
                            $"Duplicate JSON key '{key}' in metadata at position {keySpan.Start}.",
                            keySpan
                        );
                    }

                    SkipWhitespace();
                    Expect(':');
                    SkipAnyValue(depth + 1);
                    SkipWhitespace();
                    if (Peek() == ',')
                    {
                        Position++;
                        continue;
                    }
                    if (Peek() == '}')
                    {
                        Position++;
                        return;
                    }
                    throw new JsonParseException(
                        $"Expected ',' or '}}' at position {Position}.",
                        new TextSpan(Position, Math.Min(1, _src.Length - Position))
                    );
                }
            }
            else if (ch == '[')
            {
                EnsureAllowedNestingDepth(depth);
                Expect('[');
                SkipWhitespace();
                if (Peek() == ']')
                {
                    Position++;
                    return;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (Peek() == ']')
                    {
                        Position++;
                        return;
                    }

                    SkipAnyValue(depth + 1);
                    SkipWhitespace();
                    if (Peek() == ',')
                    {
                        Position++;
                        continue;
                    }
                    if (Peek() == ']')
                    {
                        Position++;
                        return;
                    }
                    throw new JsonParseException(
                        $"Expected ',' or ']' at position {Position}.",
                        new TextSpan(Position, Math.Min(1, _src.Length - Position))
                    );
                }
            }
            else
            {
                var start = Position;
                while (
                    IsEof is false
                    && _src[Position] != ','
                    && _src[Position] != '}'
                    && _src[Position] != ']'
                    && _src[Position] != '/'
                    && char.IsWhiteSpace(_src[Position]) is false
                )
                {
                    Position++;
                }

                if (Position == start)
                {
                    throw new JsonParseException(
                        $"Unexpected token at position {Position}.",
                        new TextSpan(Position, Math.Min(1, _src.Length - Position))
                    );
                }

                var token = _src.Substring(start, Position - start);
                if (IsValidJsonLiteral(token) is false)
                {
                    throw new JsonParseException(
                        $"Invalid JSON literal '{token}' at position {start}.",
                        new TextSpan(start, Position - start)
                    );
                }
            }
        }

        private void EnsureAllowedNestingDepth(int depth)
        {
            if (depth > MaxNestingDepth)
            {
                throw new JsonParseException(
                    $"Maximum JSON nesting depth ({MaxNestingDepth}) exceeded at position {Position}.",
                    new TextSpan(Position, Math.Min(1, _src.Length - Position))
                );
            }
        }

        private static bool IsValidJsonLiteral(string token)
        {
            if (
                string.Equals(token, "true", StringComparison.Ordinal)
                || string.Equals(token, "false", StringComparison.Ordinal)
                || string.Equals(token, "null", StringComparison.Ordinal)
            )
            {
                return true;
            }

            return IsValidRfc8259Number(token);
        }

        private static bool IsValidRfc8259Number(string token)
        {
            if (string.IsNullOrEmpty(token))
                return false;

            var i = 0;
            if (token[i] == '-')
            {
                i++;
                if (i >= token.Length)
                    return false;
            }

            // 整数部分: 0 或 [1-9][0-9]*
            if (token[i] == '0')
            {
                i++;
            }
            else if (token[i] >= '1' && token[i] <= '9')
            {
                i++;
                while (i < token.Length && token[i] >= '0' && token[i] <= '9')
                    i++;
            }
            else
            {
                return false;
            }

            // 可选小数部分: .[0-9]+
            if (i < token.Length && token[i] == '.')
            {
                i++;
                var fracStart = i;
                while (i < token.Length && token[i] >= '0' && token[i] <= '9')
                    i++;
                if (i == fracStart)
                    return false;
            }

            // 可选指数部分: [eE][+-]?[0-9]+
            if (i < token.Length && (token[i] == 'e' || token[i] == 'E'))
            {
                i++;
                if (i < token.Length && (token[i] == '+' || token[i] == '-'))
                    i++;
                var expStart = i;
                while (i < token.Length && token[i] >= '0' && token[i] <= '9')
                    i++;
                if (i == expStart)
                    return false;
            }

            return i == token.Length;
        }

        private (string Value, TextSpan Span) ReadStringWithSpan()
        {
            var start = Position;
            Expect('"');
            var sb = new StringBuilder();
            while (IsEof is false)
            {
                var ch = _src[Position++];
                if (ch == '"')
                    return (sb.ToString(), TextSpan.FromBounds(start, Position));

                if (ch < 0x20)
                {
                    throw new JsonParseException(
                        $"Unescaped control character (0x{(int)ch:X2}) in JSON string at position {Position - 1}.",
                        new TextSpan(Position - 1, 1)
                    );
                }

                if (ch == '\\')
                {
                    if (IsEof)
                    {
                        throw new JsonParseException(
                            "Unterminated escape sequence.",
                            new TextSpan(Position - 1, 1)
                        );
                    }
                    var escPos = Position - 1;
                    var esc = _src[Position++];
                    switch (esc)
                    {
                        case '"':
                            sb.Append('"');
                            break;
                        case '\\':
                            sb.Append('\\');
                            break;
                        case '/':
                            sb.Append('/');
                            break;
                        case 'b':
                            sb.Append('\b');
                            break;
                        case 'f':
                            sb.Append('\f');
                            break;
                        case 'n':
                            sb.Append('\n');
                            break;
                        case 'r':
                            sb.Append('\r');
                            break;
                        case 't':
                            sb.Append('\t');
                            break;
                        case 'u':
                            var codeUnit = ReadUnicodeCodeUnit(escPos);
                            if (char.IsHighSurrogate(codeUnit))
                            {
                                var lowSurrogateEscapeStart = Position;
                                if (
                                    Position + 6 > _src.Length
                                    || _src[Position] != '\\'
                                    || _src[Position + 1] != 'u'
                                )
                                {
                                    throw new JsonParseException(
                                        "High surrogate must be followed by a low surrogate escape.",
                                        new TextSpan(escPos, Math.Min(6, _src.Length - escPos))
                                    );
                                }

                                Position += 2;
                                var lowSurrogate = ReadUnicodeCodeUnit(lowSurrogateEscapeStart);
                                if (char.IsLowSurrogate(lowSurrogate) is false)
                                {
                                    throw new JsonParseException(
                                        "High surrogate must be followed by a low surrogate escape.",
                                        new TextSpan(lowSurrogateEscapeStart, 6)
                                    );
                                }

                                sb.Append(codeUnit);
                                sb.Append(lowSurrogate);
                            }
                            else if (char.IsLowSurrogate(codeUnit))
                            {
                                throw new JsonParseException(
                                    "Low surrogate escape must follow a high surrogate escape.",
                                    new TextSpan(escPos, 6)
                                );
                            }
                            else
                            {
                                sb.Append(codeUnit);
                            }
                            break;
                        default:
                            throw new JsonParseException(
                                $"Unsupported escape '\\{esc}'.",
                                new TextSpan(escPos, 2)
                            );
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            throw new JsonParseException(
                "Unterminated JSON string.",
                new TextSpan(start, Math.Min(1, _src.Length - start))
            );
        }

        private char ReadUnicodeCodeUnit(int escapeStart)
        {
            if (Position + 4 > _src.Length)
            {
                throw new JsonParseException(
                    "Invalid unicode escape.",
                    new TextSpan(escapeStart, _src.Length - escapeStart)
                );
            }

            var hex = _src.Substring(Position, 4);
            Position += 4;
            if (
                ushort.TryParse(
                    hex,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out var codeUnit
                )
                is false
            )
            {
                throw new JsonParseException(
                    $"Invalid unicode escape '\\u{hex}'.",
                    new TextSpan(escapeStart, 6)
                );
            }

            return (char)codeUnit;
        }

        private void Expect(char expected)
        {
            if (IsEof || _src[Position] != expected)
            {
                var message = IsEof
                    ? $"Expected '{expected}' at end of input (position {Position})."
                    : $"Expected '{expected}' at position {Position}.";
                throw new JsonParseException(
                    message,
                    new TextSpan(Position, Math.Min(1, _src.Length - Position))
                );
            }
            Position++;
        }
    }
}
