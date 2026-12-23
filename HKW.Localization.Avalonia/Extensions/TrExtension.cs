using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace HKW.Localization.Avalonia.Extensions;

/// <summary>
/// 通用零反射热切换本地化标记扩展基类 (业务项目可继承为 5 行强类型枚举特化版本, 如 {loc:AppTr Studio_ExportCurrent}).
/// 参数槽位支持 Arg0..Arg3 快捷属性与任意长度 Args 集合: 按最高有效槽位确定参数数量 (索引 0..3 优先使用非 null 的 Arg0..Arg3, 否则回退读取 Args[i]);
/// 中间未设置的槽位以空字符串占位, 尾部未设置槽位不参与格式化;
/// 动态绑定产生的 AvaloniaProperty.UnsetValue 与无效 BindingNotification 会自动清洗为空字符串.
/// </summary>
public abstract class LocalizedTextExtensionBase : MarkupExtension
{
    /// <summary>
    /// 格式化参数 0 (支持 BindingBase 动态绑定或静态常量值; 数值变更或语言切换均自动重算)
    /// </summary>
    public object? Arg0 { get; set; }

    /// <summary>
    /// 格式化参数 1 (支持 BindingBase 动态绑定或静态常量值)
    /// </summary>
    public object? Arg1 { get; set; }

    /// <summary>
    /// 格式化参数 2 (支持 BindingBase 动态绑定或静态常量值)
    /// </summary>
    public object? Arg2 { get; set; }

    /// <summary>
    /// 格式化参数 3 (支持 BindingBase 动态绑定或静态常量值)
    /// </summary>
    public object? Arg3 { get; set; }

    /// <summary>
    /// 扩展格式化参数集合 (支持超过 4 个参数的静态常量或 BindingBase 动态绑定, 可与 Arg0..Arg3 组合使用)
    /// </summary>
    public IList<object?> Args { get; } = new List<object?>();

    /// <summary>
    /// 子类实现: 返回对应键的响应式文本流
    /// </summary>
    protected abstract IObservable<string> ResolveObservable();

    /// <summary>
    /// 子类实现: 返回对应作用域 (用于取 CurrentCultureInfo 与 ITextFormatter)
    /// </summary>
    protected abstract ILocalizationScope ResolveScope();

    /// <summary>
    /// 子类可重写: 一次性解析目标作用域与响应式文本流, 避免在带参数绑定中重复查询作用域
    /// </summary>
    protected virtual (
        ILocalizationScope Scope,
        IObservable<string> Observable
    ) ResolveBindingParts() => (ResolveScope(), ResolveObservable());

    /// <summary>
    /// 子类可重写: 当所有格式化参数均为静态常量时直接返回格式化后的响应式文本流, 以免除 MultiBinding 包装开销
    /// </summary>
    protected virtual IObservable<string>? ResolveStaticFormattedObservable(object?[] staticArgs) =>
        null;

    /// <summary>
    /// 向 XAML 目标属性提供响应式绑定或动态多参数 MultiBinding
    /// </summary>
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var argPlan = CollectArgPlan();
        if (argPlan.SlotCount == 0)
            return ResolveObservable().ToBinding();

        // 若全部参数均为静态常量, 优先通过子类直连 ObserveFormat 返回单 BindingBase, 免除 MultiBinding 包装开销
        if (argPlan.DynamicBindings.Count == 0)
        {
            var staticArgs = argPlan.StaticValues;
            var directObservable = ResolveStaticFormattedObservable(staticArgs);
            if (directObservable is not null)
                return directObservable.ToBinding();

            var (staticScope, staticObservable) = ResolveBindingParts();
            var staticTextBinding = staticObservable.ToBinding();
            var singleMulti = new MultiBinding
            {
                Converter = new FuncMultiValueConverter<object?, string>(values =>
                {
                    var templateRaw = SanitizeBindingValue(values.FirstOrDefault());
                    var template = templateRaw?.ToString() ?? string.Empty;
                    return staticScope.FormatTemplate(template, staticArgs);
                }),
            };
            singleMulti.Bindings.Add(staticTextBinding);
            return singleMulti;
        }

        var (scope, observable) = ResolveBindingParts();
        var textBinding = observable.ToBinding();

        var slotCount = argPlan.SlotCount;
        var slotIsDynamic = argPlan.SlotIsDynamic;
        var staticValues = argPlan.StaticValues;
        var multi = new MultiBinding
        {
            Converter = new FuncMultiValueConverter<object?, string>(values =>
            {
                var list = values as IList<object?> ?? values.ToList();
                if (list.Count == 0)
                    return string.Empty;

                var templateRaw = SanitizeBindingValue(list[0]);
                var template = templateRaw?.ToString() ?? string.Empty;
                var args = new object?[slotCount];
                var dynamicIdx = 1;
                for (var i = 0; i < slotCount; i++)
                {
                    if (slotIsDynamic[i])
                    {
                        args[i] =
                            dynamicIdx < list.Count
                                ? SanitizeBindingValue(list[dynamicIdx++])
                                : string.Empty;
                    }
                    else
                    {
                        args[i] = staticValues[i];
                    }
                }

                return scope.FormatTemplate(template, args);
            }),
        };

        multi.Bindings.Add(textBinding);
        foreach (var b in argPlan.DynamicBindings)
            multi.Bindings.Add(b);
        return multi;
    }

    private static object? SanitizeBindingValue(object? value)
    {
        if (ReferenceEquals(value, AvaloniaProperty.UnsetValue))
            return string.Empty;

        if (value is BindingNotification notification)
            return notification.HasValue ? SanitizeBindingValue(notification.Value) : string.Empty;

        return value;
    }

    private (
        int SlotCount,
        bool[] SlotIsDynamic,
        object?[] StaticValues,
        List<BindingBase> DynamicBindings
    ) CollectArgPlan()
    {
        var inlineArgs = new[] { Arg0, Arg1, Arg2, Arg3 };
        var extraCount = Args?.Count ?? 0;
        var candidateCount = Math.Max(inlineArgs.Length, extraCount);
        var lastIndex = -1;
        for (var i = candidateCount - 1; i >= 0; i--)
        {
            if (ResolveRawArgSlot(i, inlineArgs) is not null)
            {
                lastIndex = i;
                break;
            }
        }

        if (lastIndex < 0)
            return (0, [], [], []);

        // 保留参数槽位, 防止仅设置 Arg1 或稀疏槽位时被错误压缩为格式化参数 {0}
        var slotCount = lastIndex + 1;
        var slotIsDynamic = new bool[slotCount];
        var staticValues = new object?[slotCount];
        var dynamicBindings = new List<BindingBase>();

        for (var i = 0; i < slotCount; i++)
        {
            var arg = ResolveRawArgSlot(i, inlineArgs);
            if (arg is BindingBase binding)
            {
                slotIsDynamic[i] = true;
                dynamicBindings.Add(binding);
            }
            else
            {
                slotIsDynamic[i] = false;
                staticValues[i] = arg ?? string.Empty;
            }
        }
        return (slotCount, slotIsDynamic, staticValues, dynamicBindings);
    }

    private object? ResolveRawArgSlot(int index, object?[] inlineArgs)
    {
        if (index < inlineArgs.Length && inlineArgs[index] is not null)
            return inlineArgs[index];

        if (Args is not null && index < Args.Count)
            return Args[index];

        return null;
    }
}

/// <summary>
/// 通用零反射热切换 AXAML 标记扩展, 同时支持字符串键与已注册的强类型本地化键枚举:
/// 示例: {loc:Tr Common.Save, Scope=App}, {loc:Tr {x:Static lang:AppLangKey.Common_Save}},
/// 或 {loc:Tr Common.Found, Scope=App, Arg0={Binding Count}}
/// </summary>
public sealed class TrExtension : LocalizedTextExtensionBase
{
    /// <summary>
    /// 展平后的字符串键名 (如 "Common.Save") 或强类型本地化键枚举 (如 AppLangKey.Common_Save)
    /// </summary>
    public object? Key { get; set; }

    /// <summary>
    /// 所属本地化作用域名称 (传入已注册强类型枚举且省略 Scope 时自动推断对应作用域, 否则默认 "Default")
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// 未命中时的回退文本 (传入已注册强类型枚举时默认自动回退为主语言原文, 否则回退为键名本身)
    /// </summary>
    public string? Fallback { get; set; }

    /// <summary>
    /// 可选绑定的 LocalizationManager 实例 (为 null 时默认使用 LocalizationManager.Default)
    /// </summary>
    public LocalizationManager? Manager { get; set; }

    /// <summary>
    /// 初始化空的 TrExtension
    /// </summary>
    public TrExtension() { }

    /// <summary>
    /// 使用字符串键或强类型枚举键初始化 TrExtension
    /// </summary>
    /// <param name="key">本地化字符串键或强类型键枚举</param>
    public TrExtension(object key)
    {
        Key = key;
    }

    private (string ScopeName, string RawKey, string FallbackText, bool IsEmpty) ResolveEntry(
        LocalizationManager manager
    )
    {
        if (Key is Enum enumKey)
        {
            if (
                LocalizationKeyRegistry.TryResolve(
                    enumKey,
                    out var registeredScope,
                    out var registeredKey,
                    out var registeredFallback
                )
            )
            {
                var resolvedScope = string.IsNullOrWhiteSpace(Scope)
                    ? registeredScope
                    : Scope.Trim();
                var resolvedFallback = Fallback ?? registeredFallback;
                return (resolvedScope, registeredKey, resolvedFallback, false);
            }

            var enumTypeName = enumKey.GetType().FullName ?? enumKey.GetType().Name;
            var fallbackScope = string.IsNullOrWhiteSpace(Scope) ? "Default" : Scope.Trim();
            manager.ReportError(
                new LocalizationErrorEventArgs(
                    fallbackScope,
                    enumTypeName,
                    $"Localization key enum '{enumTypeName}' is not registered in LocalizationKeyRegistry. If it is declared in a netstandard2.0 assembly, call RegisterKeyMapping() during startup."
                )
            );
            var enumString = enumKey.ToString();
            return (fallbackScope, enumString, Fallback ?? enumString, false);
        }

        var keyString = Key?.ToString() ?? string.Empty;
        var finalScope = string.IsNullOrWhiteSpace(Scope) ? "Default" : Scope.Trim();
        var isEmpty = string.IsNullOrEmpty(keyString) && Fallback is null;
        return (finalScope, keyString, Fallback ?? keyString, isEmpty);
    }

    /// <summary>
    /// 一次性解析作用域与响应式文本流
    /// </summary>
    protected override (
        ILocalizationScope Scope,
        IObservable<string> Observable
    ) ResolveBindingParts()
    {
        var manager = Manager ?? LocalizationManager.Default;
        var (scopeName, rawKey, fallbackText, isEmpty) = ResolveEntry(manager);
        var scope = manager.GetScope(scopeName);
        if (isEmpty)
            return (scope, EmptyTextObservable.Instance);
        return (scope, scope.Observe(rawKey, fallbackText));
    }

    /// <summary>
    /// 解析纯静态参数场景下的格式化响应式文本流
    /// </summary>
    protected override IObservable<string> ResolveStaticFormattedObservable(object?[] staticArgs)
    {
        var manager = Manager ?? LocalizationManager.Default;
        var (scopeName, rawKey, fallbackText, isEmpty) = ResolveEntry(manager);
        if (isEmpty)
            return EmptyTextObservable.Instance;
        return manager.GetScope(scopeName).ObserveFormat(rawKey, fallbackText, staticArgs);
    }

    /// <summary>
    /// 解析目标本地化作用域
    /// </summary>
    protected override ILocalizationScope ResolveScope()
    {
        var manager = Manager ?? LocalizationManager.Default;
        var (scopeName, _, _, _) = ResolveEntry(manager);
        return manager.GetScope(scopeName);
    }

    /// <summary>
    /// 解析对应键的响应式文本流
    /// </summary>
    protected override IObservable<string> ResolveObservable()
    {
        var (_, observable) = ResolveBindingParts();
        return observable;
    }

    private sealed class EmptyTextObservable : IObservable<string>
    {
        public static EmptyTextObservable Instance { get; } = new();

        public IDisposable Subscribe(IObserver<string> observer)
        {
            if (observer is null)
                throw new ArgumentNullException(nameof(observer));
            observer.OnNext(string.Empty);
            return EmptyDisposable.Instance;
        }

        private sealed class EmptyDisposable : IDisposable
        {
            public static EmptyDisposable Instance { get; } = new();

            public void Dispose() { }
        }
    }
}

/// <summary>
/// 强类型枚举标记扩展基类: 业务项目只需继承 5 行即可在 AXAML 中直接写 {loc:AppTr Studio_ExportCurrent} (编译期防拼错)
/// </summary>
/// <typeparam name="TKeyEnum">源生成器产出的强类型 Key 枚举类型</typeparam>
public abstract class TypedTrExtension<TKeyEnum> : LocalizedTextExtensionBase
    where TKeyEnum : struct, Enum
{
    /// <summary>
    /// 强类型本地化键枚举值
    /// </summary>
    public TKeyEnum Key { get; set; }

    /// <summary>
    /// 初始化空的强类型标记扩展
    /// </summary>
    protected TypedTrExtension() { }

    /// <summary>
    /// 使用指定强类型键枚举初始化标记扩展
    /// </summary>
    /// <param name="key">强类型键枚举值</param>
    protected TypedTrExtension(TKeyEnum key)
    {
        Key = key;
    }

    /// <summary>
    /// 将枚举映射为原始展平键名
    /// </summary>
    protected abstract string GetRawKey(TKeyEnum key);

    /// <summary>
    /// 将枚举映射为主语言回退原文
    /// </summary>
    protected abstract string GetFallback(TKeyEnum key);

    /// <summary>
    /// 一次性解析目标作用域与响应式文本流, 避免在带动态参数绑定中重复查询作用域
    /// </summary>
    protected override (
        ILocalizationScope Scope,
        IObservable<string> Observable
    ) ResolveBindingParts()
    {
        var scope = ResolveScope();
        return (scope, scope.Observe(GetRawKey(Key), GetFallback(Key)));
    }

    /// <summary>
    /// 解析纯静态参数场景下的格式化响应式文本流
    /// </summary>
    protected override IObservable<string> ResolveStaticFormattedObservable(object?[] staticArgs) =>
        ResolveScope().ObserveFormat(GetRawKey(Key), GetFallback(Key), staticArgs);

    /// <summary>
    /// 解析对应强类型键的响应式文本流
    /// </summary>
    protected override IObservable<string> ResolveObservable() =>
        ResolveScope().Observe(GetRawKey(Key), GetFallback(Key));
}
