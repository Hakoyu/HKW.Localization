using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace HKW.Localization.Formatting;

/// <summary>
/// 默认文本格式化器: 支持标准 .NET 索引格式 ({0}, {0:N2}) 与轻量 ICU 风格复数语法 ({0, plural, =0{无} one{1项} other{{0}项}} 或 other{#项})
/// </summary>
public sealed class DefaultTextFormatter : ITextFormatter
{
    internal const int MaxGenerationCacheEntries = 1024;

    private sealed class GenerationCacheState
    {
        public ConcurrentDictionary<string, LocalizationTemplateParser.ParsedTemplate> Hot { get; }

        public ConcurrentDictionary<
            string,
            LocalizationTemplateParser.ParsedTemplate
        >? Cold { get; }

        public GenerationCacheState(
            ConcurrentDictionary<string, LocalizationTemplateParser.ParsedTemplate> hot,
            ConcurrentDictionary<string, LocalizationTemplateParser.ParsedTemplate>? cold
        )
        {
            Hot = hot;
            Cold = cold;
        }
    }

#if NET10_0_OR_GREATER
    private readonly Lock _rotationLock = new();
#else
    private readonly object _rotationLock = new();
#endif
    private GenerationCacheState _cacheState = new(
        new ConcurrentDictionary<string, LocalizationTemplateParser.ParsedTemplate>(
            StringComparer.Ordinal
        ),
        cold: null
    );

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
        var state = Volatile.Read(ref _cacheState);
        if (state.Hot.TryGetValue(template, out var hotCached))
            return hotCached;

        if (state.Cold is not null && state.Cold.TryGetValue(template, out var coldCached))
        {
            CacheTemplate(template, coldCached);
            return coldCached;
        }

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

        CacheTemplate(template, parsed!);
        return parsed!;
    }

    private void CacheTemplate(string template, LocalizationTemplateParser.ParsedTemplate parsed)
    {
        var state = Volatile.Read(ref _cacheState);
        if (state.Hot.Count < MaxGenerationCacheEntries)
        {
            state.Hot.TryAdd(template, parsed);
            return;
        }

        lock (_rotationLock)
        {
            state = _cacheState;
            if (state.Hot.Count >= MaxGenerationCacheEntries)
            {
                var nextHot = new ConcurrentDictionary<
                    string,
                    LocalizationTemplateParser.ParsedTemplate
                >(StringComparer.Ordinal);
                nextHot.TryAdd(template, parsed);
                Volatile.Write(ref _cacheState, new GenerationCacheState(nextHot, state.Hot));
                return;
            }

            state.Hot.TryAdd(template, parsed);
        }
    }

    internal bool IsTemplateCached(string template)
    {
        var state = Volatile.Read(ref _cacheState);
        return state.Hot.ContainsKey(template)
            || (state.Cold is not null && state.Cold.ContainsKey(template));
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
        var hasNumber = TryExtractPluralNumber(rawValue, out var number);

        // 1. 精确数字匹配 (=0, =1, =2), 采用严格数学相等而非浮点容差
        if (hasNumber)
        {
            for (var i = 0; i < cases.Count; i++)
            {
                var item = cases[i];
                if (item.ExactValue.HasValue && number.EqualsExact(item.ExactValue.Value))
                    return item;
            }
        }

        // 2. 基于区域文化的 CLDR 复数分类匹配 (zero / one / two / few / many / other)
        var category = hasNumber ? ResolvePluralCategory(number, culture) : "other";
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
    /// 轻量 CLDR 复数分类解析 (仅对精确整数值应用语言复数规则, 小数与非有限数值均归入 other)
    /// </summary>
    private static string ResolvePluralCategory(PluralNumber value, CultureInfo culture)
    {
        var isInteger = value.TryGetExactIntegerProperties(
            out var isZero,
            out var isOne,
            out var isTwo,
            out var mod10,
            out var mod100
        );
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
            // 兼顾常见简化模板 (如中文模板中写了 one{1 个文件} 时, 精确值为 ±1 仍允许命中 one)
            if (isInteger && isOne)
                return "one";
            return "other";
        }

        // 法语 / 巴西葡萄牙语等: 0 与 1 归属 one
        if (
            string.Equals(lang, "fr", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "pt", StringComparison.OrdinalIgnoreCase)
        )
        {
            if (isInteger && (isZero || isOne))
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
            if (isOne)
                return "one";
            if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14))
                return "few";
            return "many";
        }

        // 阿拉伯语: zero / one / two / few / many / other
        if (string.Equals(lang, "ar", StringComparison.OrdinalIgnoreCase))
        {
            if (isInteger is false)
                return "other";
            if (isZero)
                return "zero";
            if (isOne)
                return "one";
            if (isTwo)
                return "two";
            if (mod100 >= 3 && mod100 <= 10)
                return "few";
            if (mod100 >= 11 && mod100 <= 99)
                return "many";
            return "other";
        }

        // 默认英语/西欧规则: 精确整数 1 为 one, 其余 (含 0 与所有非整数小数) 为 other
        if (isInteger && isOne)
            return "one";
        return "other";
    }

    private readonly struct PluralNumber
    {
        private readonly bool _isDecimal;
        private readonly decimal _decimalValue;
        private readonly double _doubleValue;

        private PluralNumber(decimal value)
        {
            _isDecimal = true;
            _decimalValue = value == 0m ? 0m : value;
            _doubleValue = 0d;
        }

        private PluralNumber(double value)
        {
            _isDecimal = false;
            _decimalValue = 0m;
            _doubleValue = value == 0d ? 0d : value;
        }

        public static PluralNumber FromDecimal(decimal value) => new(value);

        public static PluralNumber FromDouble(double value) => new(value);

        public bool EqualsExact(LocalizationTemplateParser.PluralExactValue target)
        {
            if (_isDecimal && target.IsDecimal)
                return _decimalValue == target.DecimalValue;
            if (_isDecimal is false && target.IsDecimal is false)
                return _doubleValue == target.DoubleValue;

            var dec = _isDecimal ? _decimalValue : target.DecimalValue;
            var dbl = _isDecimal ? target.DoubleValue : _doubleValue;
            return LocalizationTemplateParser.PluralExactValue.EqualsDecimalAndDouble(dec, dbl);
        }

        public bool TryGetExactIntegerProperties(
            out bool isZero,
            out bool isOne,
            out bool isTwo,
            out int mod10,
            out int mod100
        )
        {
            isZero = false;
            isOne = false;
            isTwo = false;
            mod10 = 0;
            mod100 = 0;

            if (_isDecimal)
            {
                if (decimal.Truncate(_decimalValue) != _decimalValue)
                    return false;

                var abs = Math.Abs(_decimalValue);
                isZero = abs == 0m;
                isOne = abs == 1m;
                isTwo = abs == 2m;
                mod10 = (int)(abs % 10m);
                mod100 = (int)(abs % 100m);
                return true;
            }

            if (double.IsNaN(_doubleValue) || double.IsInfinity(_doubleValue))
                return false;

            if (Math.Truncate(_doubleValue) != _doubleValue)
                return false;

            var absDouble = Math.Abs(_doubleValue);
            // 仅在 double 可精确表示连续整数的安全范围内 (<= 2^53) 执行整型复数分类; 超出范围的极大浮点值归入 other
            const double maxExactSafeIntegerDouble = 9007199254740992.0; // 2^53
            if (absDouble > maxExactSafeIntegerDouble)
                return false;

            var intVal = (long)absDouble;
            isZero = intVal == 0;
            isOne = intVal == 1;
            isTwo = intVal == 2;
            mod10 = (int)(intVal % 10);
            mod100 = (int)(intVal % 100);
            return true;
        }
    }

    private static bool TryExtractPluralNumber(object? value, out PluralNumber number)
    {
        switch (value)
        {
            case int i:
                number = PluralNumber.FromDecimal(i);
                return true;
            case uint ui:
                number = PluralNumber.FromDecimal(ui);
                return true;
            case long l:
                number = PluralNumber.FromDecimal(l);
                return true;
            case ulong ul:
                number = PluralNumber.FromDecimal(ul);
                return true;
            case decimal m:
                number = PluralNumber.FromDecimal(m);
                return true;
            case short s:
                number = PluralNumber.FromDecimal(s);
                return true;
            case ushort us:
                number = PluralNumber.FromDecimal(us);
                return true;
            case byte b:
                number = PluralNumber.FromDecimal(b);
                return true;
            case sbyte sb:
                number = PluralNumber.FromDecimal(sb);
                return true;
#if NET5_0_OR_GREATER
            case nint ni:
                number = PluralNumber.FromDecimal(ni);
                return true;
            case nuint nui:
                number = PluralNumber.FromDecimal(nui);
                return true;
#endif
            case double d:
                number = PluralNumber.FromDouble(d);
                return true;
            case float f:
                number = PluralNumber.FromDouble(f);
                return true;
            default:
                number = default;
                return false;
        }
    }
}
