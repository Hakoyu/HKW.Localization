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
    private IReadOnlyDictionary<string, string> _snapshot;
    private string _cultureCode;
    private CultureInfo _cultureInfo;
    private long _notificationVersion;
    private bool _isRemoved;

    public enum AddProviderResult
    {
        Added,
        Duplicate,
        ScopeRemoved,
    }

    public string ScopeName { get; }
    public string CurrentCultureCode => Volatile.Read(ref _cultureCode);
    public CultureInfo CurrentCultureInfo => Volatile.Read(ref _cultureInfo);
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
        _cultureCode = initialCultureCode;
        _cultureInfo = initialCultureInfo;
        _snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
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

    public AddProviderResult AddProvider(ILocalizationProvider provider)
    {
        lock (_providerLock)
        {
            if (_isRemoved)
                return AddProviderResult.ScopeRemoved;

            if (_providers.Contains(provider))
                return AddProviderResult.Duplicate;

            _providers.Add(provider);
            _providers.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        }
        RebuildSnapshotFromManager(invalidateProviderCache: false);
        return AddProviderResult.Added;
    }

    public bool RemoveProvider(ILocalizationProvider provider)
    {
        bool removed;
        lock (_providerLock)
        {
            removed = _providers.Remove(provider);
        }
        if (removed)
            RebuildSnapshotFromManager(invalidateProviderCache: false);
        return removed;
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

    public long AdvanceNotificationVersion() => Interlocked.Increment(ref _notificationVersion);

    public bool IsCurrentNotificationVersion(long version) =>
        Volatile.Read(ref _notificationVersion) == version;

    public void RebuildSnapshotFromManager(bool invalidateProviderCache)
    {
        // 串行化快照构建并在锁内拉取最新文化状态与 Provider 列表, 防止并发切换造成旧快照反覆盖新状态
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
            var fallbackChain = _manager.BuildFallbackChain(cultureCode, includeDefault: true);
            fallbackChain.Reverse();

            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var lang in fallbackChain)
            {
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
            Volatile.Write(ref _cultureCode, cultureCode);
            Volatile.Write(ref _cultureInfo, cultureInfo);
            Volatile.Write(ref _snapshot, immutable);
        }
    }

    public void Reload() => Reload(notify: true);

    public void Reload(bool notify)
    {
        RebuildSnapshotFromManager(invalidateProviderCache: true);
        var metadataChanged = _manager.RefreshCurrentLanguageMetadataWithChangeDetection(
            out var metadata
        );
        if (notify)
            NotifyAfterSnapshotChange(notifyManager: metadataChanged, metadata);
        else if (metadataChanged)
            _manager.NotifyManagerMetadataChanged(metadata);
    }

    public void ReloadAndNotify() => Reload(notify: true);

    public void NotifyAfterSnapshotChange(
        bool notifyManager = false,
        LanguageMetadata? metadata = null
    )
    {
        var scopeVersion = AdvanceNotificationVersion();
        string code;
        CultureInfo info;
        long managerVersion;
        if (notifyManager)
            (code, info, managerVersion) = _manager.AdvanceNotificationVersion();
        else
            (code, info, managerVersion) = _manager.GetCurrentCultureStateWithVersion();

        var args = new CultureChangedEventArgs(
            code,
            code,
            info,
            metadata ?? _manager.CurrentLanguageMetadata ?? _manager.FindLanguageMetadata(code)
        );
        _manager.DispatchNotification(() =>
        {
            if (IsCurrentNotificationVersion(scopeVersion))
                RaiseCultureChanged(args);

            if (notifyManager && _manager.IsCurrentNotificationVersion(managerVersion))
                _manager.RaiseManagerCultureChanged(args);
        });
    }

    public void RaiseCultureChanged(CultureChangedEventArgs args)
    {
        _manager.InvokeCultureChangedHandlers(CultureChanged, this, args, ScopeName);
    }

    public string this[string key] => Get(key, key);

    public IReadOnlyCollection<string> GetAllKeys()
    {
        var snap = Volatile.Read(ref _snapshot);
        return snap.Keys.ToArray();
    }

    public bool TryGet(string key, out string value)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public string Get(string key, string fallback)
    {
        if (TryGet(key, out var found))
            return found;

        _manager.RaiseMissingKey(ScopeName, CurrentCultureCode, key, fallback);
        return fallback;
    }

    public string Format(string key, string fallback, params object?[] args)
    {
        var template = Get(key, fallback);
        return FormatInternal(key, template, args);
    }

    public string FormatTemplate(string template, params object?[] args)
    {
        return FormatInternal(template, template, args);
    }

    private string FormatInternal(string source, string template, object?[] args)
    {
        var formatter = _manager.Formatter;
        var culture = CurrentCultureInfo;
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
