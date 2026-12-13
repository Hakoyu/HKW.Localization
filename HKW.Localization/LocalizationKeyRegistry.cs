using System.Collections.Concurrent;

namespace HKW.Localization;

/// <summary>
/// 零反射强类型本地化枚举键注册表 (供通用 UI 标记扩展或动态场景解析枚举对应的作用域, 原始键与默认回退原文)
/// </summary>
public static class LocalizationKeyRegistry
{
    private interface IEnumKeyAdapter
    {
        string ScopeName { get; }
        void Resolve(Enum key, out string rawKey, out string fallback);
    }

    private sealed class EnumKeyAdapter<TKeyEnum> : IEnumKeyAdapter
        where TKeyEnum : struct, Enum
    {
        private readonly Func<TKeyEnum, string> _getKeyName;
        private readonly Func<TKeyEnum, string> _getFallback;

        public string ScopeName { get; }

        public EnumKeyAdapter(
            string scopeName,
            Func<TKeyEnum, string> getKeyName,
            Func<TKeyEnum, string> getFallback
        )
        {
            ScopeName = scopeName;
            _getKeyName = getKeyName;
            _getFallback = getFallback;
        }

        public void Resolve(Enum key, out string rawKey, out string fallback)
        {
            var typedKey = (TKeyEnum)key;
            rawKey = _getKeyName(typedKey);
            fallback = _getFallback(typedKey);
        }
    }

    private static readonly ConcurrentDictionary<Type, IEnumKeyAdapter> Adapters = new();

    /// <summary>
    /// 注册强类型本地化键枚举的零反射映射委托 (由源生成器自动调用, 亦可手工调用)
    /// </summary>
    /// <typeparam name="TKeyEnum">强类型键枚举类型</typeparam>
    /// <param name="scopeName">所属本地化作用域名称</param>
    /// <param name="getKeyName">将枚举映射为原始展平键名的委托</param>
    /// <param name="getFallback">将枚举映射为默认回退原文的委托</param>
    public static void RegisterEnum<TKeyEnum>(
        string scopeName,
        Func<TKeyEnum, string> getKeyName,
        Func<TKeyEnum, string> getFallback
    )
        where TKeyEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(scopeName))
            throw new ArgumentException(
                "Scope name cannot be null or whitespace.",
                nameof(scopeName)
            );
        if (getKeyName is null)
            throw new ArgumentNullException(nameof(getKeyName));
        if (getFallback is null)
            throw new ArgumentNullException(nameof(getFallback));

        Adapters[typeof(TKeyEnum)] = new EnumKeyAdapter<TKeyEnum>(
            scopeName.Trim(),
            getKeyName,
            getFallback
        );
    }

    /// <summary>
    /// 注销已注册的强类型本地化键枚举映射 (适用于插件热卸载等需要释放类型引用的场景)
    /// </summary>
    /// <typeparam name="TKeyEnum">要注销的强类型键枚举类型</typeparam>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public static bool UnregisterEnum<TKeyEnum>()
        where TKeyEnum : struct, Enum
    {
        return Adapters.TryRemove(typeof(TKeyEnum), out _);
    }

    /// <summary>
    /// 尝试解析已注册枚举键对应的作用域名称, 原始展平键名与主语言回退原文
    /// </summary>
    /// <param name="key">本地化键枚举值</param>
    /// <param name="scopeName">解析得到的作用域名称</param>
    /// <param name="rawKey">解析得到的原始展平键名</param>
    /// <param name="fallback">解析得到的默认回退原文</param>
    /// <returns>若该枚举类型已注册则返回 true, 否则返回 false</returns>
    public static bool TryResolve(
        Enum key,
        out string scopeName,
        out string rawKey,
        out string fallback
    )
    {
        if (key is null)
            throw new ArgumentNullException(nameof(key));

        if (Adapters.TryGetValue(key.GetType(), out var adapter))
        {
            scopeName = adapter.ScopeName;
            adapter.Resolve(key, out rawKey, out fallback);
            return true;
        }

        scopeName = string.Empty;
        rawKey = string.Empty;
        fallback = string.Empty;
        return false;
    }
}
