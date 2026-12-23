using System.Globalization;
using HKW.Localization.Formatting;
#if NET8_0_OR_GREATER
using System.Collections.Frozen;
#endif

namespace HKW.Localization.Internal;

/// <summary>
/// 单个作用域的内部实现 (线程安全无锁快照 + 串行化重建 + 独立通知版本号 + 自动退订 IObservable)
/// </summary>
internal sealed class LocalizationScope : ILocalizationScope
{
    private readonly LocalizationManager _manager;
    private readonly List<ILocalizationProvider> _providers = [];
#if NET10_0_OR_GREATER
    private readonly Lock _providerLock = new();
    private readonly Lock _snapshotLock = new();
#else
    private readonly object _providerLock = new();
    private readonly object _snapshotLock = new();
#endif
    private ScopeSnapshot _snapshot;
    private long _notificationVersion;
    private bool _isRemoved;

    internal sealed class ScopeSnapshot
    {
        public string CultureCode { get; }
        public CultureInfo CultureInfo { get; }
        public IReadOnlyDictionary<string, string> Entries { get; }
        public IReadOnlyList<string> FallbackChain { get; }
        public long Version { get; }

        public ScopeSnapshot(
            string cultureCode,
            CultureInfo cultureInfo,
            IReadOnlyDictionary<string, string> entries,
            IReadOnlyList<string> fallbackChain,
            long version
        )
        {
            CultureCode = cultureCode;
            CultureInfo = cultureInfo;
            Entries = entries;
            FallbackChain = fallbackChain;
            Version = version;
        }
    }

    public enum AddProviderResult
    {
        Added,
        Duplicate,
        ScopeRemoved,
    }

    public string ScopeName { get; }
    public string CurrentCultureCode => Volatile.Read(ref _snapshot).CultureCode;
    public CultureInfo CurrentCultureInfo => Volatile.Read(ref _snapshot).CultureInfo;
    internal ScopeSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);
    public event EventHandler<CultureChangedEventArgs>? CultureChanged;

    public LocalizationScope(
        LocalizationManager manager,
        string scopeName,
        string initialCultureCode,
        CultureInfo initialCultureInfo
    )
    {
        _manager = manager;
        ScopeName = scopeName;
        _snapshot = new ScopeSnapshot(
            initialCultureCode,
            initialCultureInfo,
            new Dictionary<string, string>(StringComparer.Ordinal),
            Array.Empty<string>(),
            version: 0
        );
    }

    public bool HasProviders
    {
        get
        {
            lock (_providerLock)
                return _providers.Count > 0;
        }
    }

    public bool IsRemoved
    {
        get
        {
            lock (_providerLock)
                return _isRemoved;
        }
    }

    public bool TryMarkRemovedIfEmpty()
    {
        lock (_providerLock)
        {
            if (_isRemoved || _providers.Count > 0)
                return false;

            _isRemoved = true;
            return true;
        }
    }

    public bool ContainsProvider(ILocalizationProvider provider)
    {
        lock (_providerLock)
            return _providers.Contains(provider);
    }

    public readonly struct SnapshotRebuildResult
    {
        public string CultureCode { get; }
        public CultureInfo CultureInfo { get; }
        public long ScopeVersion { get; }

        public SnapshotRebuildResult(string cultureCode, CultureInfo cultureInfo, long scopeVersion)
        {
            CultureCode = cultureCode;
            CultureInfo = cultureInfo;
            ScopeVersion = scopeVersion;
        }
    }

    public AddProviderResult TryAddProvider(ILocalizationProvider provider)
    {
        lock (_providerLock)
        {
            if (_isRemoved)
                return AddProviderResult.ScopeRemoved;

            if (_providers.Contains(provider))
                return AddProviderResult.Duplicate;

            _providers.Add(provider);
            _providers.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            return AddProviderResult.Added;
        }
    }

    public bool TryRemoveProvider(ILocalizationProvider provider)
    {
        lock (_providerLock)
            return _providers.Remove(provider);
    }

    public void InvalidateProviderCaches()
    {
        ILocalizationProvider[] snapshotProviders;
        lock (_providerLock)
            snapshotProviders = _providers.ToArray();

        foreach (var provider in snapshotProviders)
        {
            if (provider is IReloadableLocalizationProvider reloadable)
                reloadable.InvalidateCache();
        }
    }

    public IReadOnlyCollection<(
        LanguageMetadata Metadata,
        int Priority
    )> DiscoverLanguagesWithPriority()
    {
        ILocalizationProvider[] snapshotProviders;
        lock (_providerLock)
            snapshotProviders = _providers.ToArray();

        var list = new List<(LanguageMetadata Metadata, int Priority)>();
        foreach (var p in snapshotProviders)
        {
            foreach (var meta in p.DiscoverLanguages())
                list.Add((meta, p.Priority));
        }
        return list;
    }

    public bool IsCurrentNotificationVersion(long version) =>
        Volatile.Read(ref _notificationVersion) == version;

    public SnapshotRebuildResult RebuildSnapshotFromManager(
        bool invalidateProviderCache,
        IReadOnlyDictionary<string, LanguageMetadata>? prebuiltMetadataMap = null
    )
    {
        // 串行化快照构建并在锁内原子绑定文化状态, 快照与通知版本号, 防止并发交错造成旧事件参数配对到新版本号
        lock (_snapshotLock)
        {
            var (cultureCode, cultureInfo) = _manager.GetCurrentCultureState();
            ILocalizationProvider[] snapshotProviders;
            lock (_providerLock)
                snapshotProviders = _providers.ToArray();

            if (invalidateProviderCache)
            {
                foreach (var provider in snapshotProviders)
                {
                    if (provider is IReloadableLocalizationProvider reloadable)
                        reloadable.InvalidateCache();
                }
            }

            // 按回退链从低优先级到高优先级叠加写入, 保证最终当前语言 + 高优先级 Provider 胜出
            var fallbackChain = _manager.BuildFallbackChain(
                cultureCode,
                includeDefault: true,
                metadataMap: prebuiltMetadataMap
            );

            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = fallbackChain.Count - 1; i >= 0; i--)
            {
                var lang = fallbackChain[i];
                foreach (var provider in snapshotProviders)
                {
                    var table = provider.LoadTable(lang);
                    if (table is null)
                        continue;
                    foreach (var kv in table)
                        merged[kv.Key] = kv.Value;
                }
            }

#if NET8_0_OR_GREATER
            IReadOnlyDictionary<string, string> immutable = merged.ToFrozenDictionary(
                StringComparer.Ordinal
            );
#else
            IReadOnlyDictionary<string, string> immutable = merged;
#endif
            var scopeVersion = Interlocked.Increment(ref _notificationVersion);
            var nextSnapshot = new ScopeSnapshot(
                cultureCode,
                cultureInfo,
                immutable,
                fallbackChain.ToArray(),
                scopeVersion
            );
            Volatile.Write(ref _snapshot, nextSnapshot);
            return new SnapshotRebuildResult(cultureCode, cultureInfo, scopeVersion);
        }
    }

    public void Reload() => Reload(notify: true);

    public void Reload(bool notify)
    {
        InvalidateProviderCaches();
        _manager.ReloadSingleScope(this, notify);
    }

    public void ReloadAndNotify() => Reload(notify: true);

    public void RaiseCultureChanged(CultureChangedEventArgs args)
    {
        _manager.InvokeCultureChangedHandlers(CultureChanged, this, args, ScopeName);
    }

    public string this[string key] => Get(key, key);

    public IReadOnlyCollection<string> GetAllKeys()
    {
        var snap = Volatile.Read(ref _snapshot);
        return snap.Entries.Keys.ToArray();
    }

    public bool TryGet(string key, out string value)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.Entries.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public string Get(string key, string fallback)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.Entries.TryGetValue(key, out var found))
            return found;

        _manager.RaiseMissingKey(ScopeName, snap.CultureCode, key, fallback);
        return fallback;
    }

    public string Format(string key, string fallback, params object?[] args)
    {
        var snap = Volatile.Read(ref _snapshot);
        string template;
        if (snap.Entries.TryGetValue(key, out var found))
        {
            template = found;
        }
        else
        {
            _manager.RaiseMissingKey(ScopeName, snap.CultureCode, key, fallback);
            template = fallback;
        }

        return FormatInternal(key, template, snap.CultureInfo, args);
    }

    public string FormatTemplate(string template, params object?[] args)
    {
        var snap = Volatile.Read(ref _snapshot);
        return FormatInternal(template, template, snap.CultureInfo, args);
    }

    private string FormatInternal(
        string source,
        string template,
        CultureInfo culture,
        object?[] args
    )
    {
        var formatter = _manager.Formatter;
        if (formatter is DefaultTextFormatter defaultFormatter)
        {
            if (
                defaultFormatter.TryFormat(
                    template,
                    culture,
                    args,
                    out var formatted,
                    out var error
                )
                    is false
                && error is not null
            )
            {
                _manager.RaiseError(
                    new LocalizationErrorEventArgs(
                        ScopeName,
                        source,
                        $"Failed to format template for '{source}': {error.Message}",
                        error
                    )
                );
            }
            return formatted;
        }

        try
        {
            return formatter.Format(template, culture, args);
        }
        catch (FormatException ex)
        {
            _manager.RaiseError(
                new LocalizationErrorEventArgs(
                    ScopeName,
                    source,
                    $"Failed to format template for '{source}': {ex.Message}",
                    ex
                )
            );
            return template;
        }
    }

    public IObservable<string> Observe(string key, string fallback) =>
        new ScopedTextObservable(this, () => Get(key, fallback));

    public IObservable<string> ObserveFormat(string key, string fallback, params object?[] args)
    {
        var copiedArgs = args is null || args.Length == 0 ? [] : (object?[])args.Clone();
        return new ScopedTextObservable(this, () => Format(key, fallback, copiedArgs));
    }
}
