using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using HKW.Localization.Formatting;
using HKW.Localization.Providers;
#if NET8_0_OR_GREATER
using System.Collections.Frozen;
#endif

namespace HKW.Localization;

/// <summary>
/// 全局本地化调度中心 (管理多作用域隔离, 优先级数据源, 文化回退链与热切换广播)
/// </summary>
public sealed class LocalizationManager
{
    /// <summary>
    /// 全局默认单例
    /// </summary>
    public static LocalizationManager Default { get; } = new();

    private readonly ConcurrentDictionary<string, LocalizationScope> _scopes = new(
        StringComparer.OrdinalIgnoreCase
    );
#if NET10_0_OR_GREATER
    private readonly Lock _stateLock = new();
    private readonly Lock _metadataLock = new();
#else
    private readonly object _stateLock = new();
    private readonly object _metadataLock = new();
#endif
    private string _currentCultureCode = "en";
    private CultureInfo _currentCultureInfo = TryGetCultureInfo("en");
    private LanguageMetadata? _currentLanguageMetadata;
    private string _defaultFallbackCulture = "en";
    private long _notificationVersion;
    private ITextFormatter _formatter = DefaultTextFormatter.Instance;
    private ILocalizationDispatcher? _dispatcher;

    /// <summary>
    /// 文本格式化器 (可替换为自定义实现)
    /// </summary>
    public ITextFormatter Formatter
    {
        get => Volatile.Read(ref _formatter);
        set =>
            Volatile.Write(ref _formatter, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>
    /// 跨线程通知调度器 (由 UI 适配层如 HKW.Localization.Avalonia 注入)
    /// </summary>
    public ILocalizationDispatcher? Dispatcher
    {
        get => Volatile.Read(ref _dispatcher);
        set => Volatile.Write(ref _dispatcher, value);
    }

    /// <summary>
    /// 默认回退文化代码 (所有回退链的最终兜底语言, 默认 "en")
    /// </summary>
    public string DefaultFallbackCulture
    {
        get
        {
            lock (_stateLock)
                return _defaultFallbackCulture;
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            var trimmed = value.Trim();
            lock (_stateLock)
            {
                if (
                    string.Equals(
                        _defaultFallbackCulture,
                        trimmed,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    return;
                _defaultFallbackCulture = trimmed;
            }
            ReloadAllScopes();
        }
    }

    /// <summary>
    /// 当前生效的文化代码
    /// </summary>
    public string CurrentCultureCode
    {
        get
        {
            lock (_stateLock)
                return _currentCultureCode;
        }
    }

    /// <summary>
    /// 当前生效的 CultureInfo
    /// </summary>
    public CultureInfo CurrentCultureInfo
    {
        get
        {
            lock (_stateLock)
                return _currentCultureInfo;
        }
    }

    /// <summary>
    /// 当前生效语言的缓存元信息 (若存在)
    /// </summary>
    public LanguageMetadata? CurrentLanguageMetadata => Volatile.Read(ref _currentLanguageMetadata);

    /// <summary>
    /// 全局文化切换事件
    /// </summary>
    public event EventHandler<CultureChangedEventArgs>? CultureChanged;

    /// <summary>
    /// 缺失键诊断事件 (可用于开发期发现漏翻词条)
    /// </summary>
    public event EventHandler<MissingKeyEventArgs>? MissingKeyDetected;

    /// <summary>
    /// 运行时加载或格式化错误诊断事件
    /// </summary>
    public event EventHandler<LocalizationErrorEventArgs>? ErrorOccurred;

    /// <summary>
    /// 获取或创建指定名称的模块作用域
    /// </summary>
    /// <param name="scopeName">作用域名称</param>
    public ILocalizationScope GetScope(string scopeName)
    {
        if (string.IsNullOrWhiteSpace(scopeName))
            throw new ArgumentException(
                "Scope name cannot be null or whitespace.",
                nameof(scopeName)
            );
        return GetOrCreateInternalScope(scopeName.Trim());
    }

    /// <summary>
    /// 注册自定义数据源并立即刷新对应作用域快照
    /// </summary>
    /// <param name="provider">要注册的数据源实例</param>
    /// <param name="notify">刷新快照后是否触发作用域文化变更通知 (默认 true, 与 UnregisterProvider 对称)</param>
    public void RegisterProvider(ILocalizationProvider provider, bool notify = true)
    {
        if (provider is null)
            throw new ArgumentNullException(nameof(provider));
        var scopeName = NormalizeScopeName(provider.Scope, nameof(provider));
        if (provider is ILocalizationErrorSource errorSource)
            errorSource.SetErrorReporter(RaiseError);

        var scope = GetOrCreateInternalScope(scopeName);
        scope.AddProvider(provider);
        var metadataChanged = RefreshCurrentLanguageMetadataWithChangeDetection(out var metadata);
        if (notify)
            scope.NotifyAfterSnapshotChange(notifyManager: metadataChanged, metadata);
        else if (metadataChanged)
            NotifyManagerMetadataChanged(metadata);
    }

    /// <summary>
    /// 注销已注册的数据源并立即刷新对应作用域快照与通知
    /// </summary>
    /// <param name="provider">要注销的数据源实例</param>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public bool UnregisterProvider(ILocalizationProvider provider)
    {
        if (provider is null)
            throw new ArgumentNullException(nameof(provider));
        if (string.IsNullOrWhiteSpace(provider.Scope))
            return false;

        var scopeName = provider.Scope.Trim();
        if (_scopes.TryGetValue(scopeName, out var scope) is false)
            return false;

        if (scope.RemoveProvider(provider) is false)
            return false;

        if (provider is ILocalizationErrorSource errorSource)
            errorSource.SetErrorReporter(null);

        var metadataChanged = RefreshCurrentLanguageMetadataWithChangeDetection(out var metadata);
        scope.NotifyAfterSnapshotChange(notifyManager: metadataChanged, metadata);
        return true;
    }

    private static string NormalizeScopeName(string? scopeName, string paramName)
    {
        if (string.IsNullOrWhiteSpace(scopeName))
            throw new ArgumentException("Scope name cannot be null or whitespace.", paramName);
        return scopeName!.Trim();
    }

    /// <summary>
    /// 便捷注册程序集内嵌的 JSON 语言资源包
    /// </summary>
    /// <param name="assembly">包含内嵌资源的程序集</param>
    /// <param name="scope">作用域名称</param>
    /// <param name="resourcePrefix">可选资源名称过滤片段</param>
    /// <param name="priority">优先级 (默认 0)</param>
    public EmbeddedJsonLocalizationProvider RegisterEmbeddedJsonResources(
        Assembly assembly,
        string scope,
        string? resourcePrefix = null,
        int priority = 0
    )
    {
        var provider = new EmbeddedJsonLocalizationProvider(
            assembly,
            scope,
            resourcePrefix,
            priority
        );
        RegisterProvider(provider);
        return provider;
    }

    /// <summary>
    /// 便捷注册磁盘外部语言目录 (可选启用 FileSystemWatcher 实时热重载)
    /// </summary>
    /// <param name="scope">作用域名称</param>
    /// <param name="directoryPath">外部语言包目录路径</param>
    /// <param name="priority">优先级 (默认 100)</param>
    /// <param name="enableHotReload">是否启用目录变更实时监听</param>
    public FileSystemJsonLocalizationProvider RegisterDirectory(
        string scope,
        string directoryPath,
        int priority = 100,
        bool enableHotReload = false
    )
    {
        if (string.IsNullOrWhiteSpace(scope))
            throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope));

        var normalizedScope = scope.Trim();
        var provider = new FileSystemJsonLocalizationProvider(
            directoryPath,
            normalizedScope,
            priority,
            enableHotReload,
            onExternalChanged: () =>
            {
                if (_scopes.TryGetValue(normalizedScope, out var s))
                    s.ReloadAndNotify();
            }
        );
        RegisterProvider(provider);
        return provider;
    }

    /// <summary>
    /// 汇总所有已注册作用域中发现的可用语言列表 (按 CultureCode 去重, 高优先级外部信息覆盖内置元信息)
    /// </summary>
    public IReadOnlyList<LanguageMetadata> GetAvailableLanguages()
    {
        var map = BuildLanguageMetadataMap();
        return map.Values.OrderBy(m => m.CultureCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// 切换全局语言 ("Auto" 自动根据系统区域语言匹配最接近的已注册语言)
    /// </summary>
    /// <param name="cultureCodeOrAuto">目标文化代码或 "Auto"</param>
    /// <param name="forceReload">当目标文化与当前文化相同时是否强制重载并广播通知</param>
    public string SetCulture(string cultureCodeOrAuto, bool forceReload = false)
    {
        var resolvedCode = ResolveCultureCode(cultureCodeOrAuto);
        var cultureInfo = TryGetCultureInfo(resolvedCode);
        string oldCode;
        long version;

        lock (_stateLock)
        {
            oldCode = _currentCultureCode;
            if (
                forceReload is false
                && string.Equals(oldCode, resolvedCode, StringComparison.OrdinalIgnoreCase)
            )
                return oldCode;

            _currentCultureCode = resolvedCode;
            _currentCultureInfo = cultureInfo;
            version = Interlocked.Increment(ref _notificationVersion);
        }

        var metadata = RefreshCurrentLanguageMetadata();
        var args = new CultureChangedEventArgs(oldCode, resolvedCode, cultureInfo, metadata);

        foreach (var scope in _scopes.Values)
            scope.RebuildSnapshotFromManager(invalidateProviderCache: forceReload);

        DispatchNotification(() =>
        {
            if (Volatile.Read(ref _notificationVersion) != version)
                return;

            foreach (var scope in _scopes.Values)
                scope.RaiseCultureChanged(args);
            InvokeCultureChangedHandlers(CultureChanged, this, args, scopeName: string.Empty);
        });

        return resolvedCode;
    }

    /// <summary>
    /// 强制重新加载全部作用域的数据源快照并通知刷新
    /// </summary>
    public void ReloadAllScopes()
    {
        foreach (var scope in _scopes.Values)
            scope.RebuildSnapshotFromManager(invalidateProviderCache: true);

        var metadata = RefreshCurrentLanguageMetadata();
        string code;
        CultureInfo info;
        long version;
        lock (_stateLock)
        {
            code = _currentCultureCode;
            info = _currentCultureInfo;
            version = Interlocked.Increment(ref _notificationVersion);
        }
        var args = new CultureChangedEventArgs(code, code, info, metadata);

        DispatchNotification(() =>
        {
            if (Volatile.Read(ref _notificationVersion) != version)
                return;

            foreach (var scope in _scopes.Values)
                scope.RaiseCultureChanged(args);
            InvokeCultureChangedHandlers(CultureChanged, this, args, scopeName: string.Empty);
        });
    }

    /// <summary>
    /// 解析 "Auto" 或区域文化字符串为当前可用语言列表中最佳匹配项
    /// </summary>
    /// <param name="cultureCodeOrAuto">文化代码或 "Auto"</param>
    /// <param name="systemCultureOverride">可选系统文化覆盖 (用于测试)</param>
    public string ResolveCultureCode(
        string cultureCodeOrAuto,
        CultureInfo? systemCultureOverride = null
    )
    {
        var metadataMap = BuildLanguageMetadataMap();
        var availableSet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in metadataMap.Values)
            availableSet[lang.CultureCode] = lang.CultureCode;

        if (
            string.IsNullOrWhiteSpace(cultureCodeOrAuto) is false
            && string.Equals(cultureCodeOrAuto, "Auto", StringComparison.OrdinalIgnoreCase) is false
        )
        {
            var trimmed = cultureCodeOrAuto.Trim();
            if (availableSet.TryGetValue(trimmed, out var exact))
                return exact;
            return trimmed;
        }

        var sys = systemCultureOverride ?? CultureInfo.CurrentUICulture;
        foreach (
            var candidate in BuildFallbackChain(
                sys.Name,
                includeDefault: false,
                metadataMap: metadataMap
            )
        )
        {
            if (availableSet.TryGetValue(candidate, out var matched))
                return matched;
        }

        // 同语言族回退 (例如 fr-CA -> fr-FR, de-AT -> de-DE, ko -> ko-KR)
        var primaryLanguage = ExtractPrimaryLanguageSubtag(sys.Name);
        if (string.IsNullOrEmpty(primaryLanguage) is false)
        {
            string? familyMatch = null;
            foreach (var code in availableSet.Values)
            {
                if (
                    string.Equals(
                        ExtractPrimaryLanguageSubtag(code),
                        primaryLanguage,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    if (
                        familyMatch is null
                        || string.Compare(code, familyMatch, StringComparison.OrdinalIgnoreCase) < 0
                    )
                    {
                        familyMatch = code;
                    }
                }
            }

            if (familyMatch is not null)
                return familyMatch;
        }

        if (availableSet.TryGetValue(DefaultFallbackCulture, out var defaultMatched))
            return defaultMatched;

        return DefaultFallbackCulture;
    }

    /// <summary>
    /// 构建标准区域回退链 (如 zh-TW -> zh-Hant -> zh-Hans -> DefaultFallback; en-GB -> en -> en-US -> DefaultFallback)
    /// </summary>
    internal List<string> BuildFallbackChain(
        string cultureCode,
        bool includeDefault,
        IReadOnlyDictionary<string, LanguageMetadata>? metadataMap = null
    )
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string? c)
        {
            if (string.IsNullOrWhiteSpace(c) is false && seen.Add(c!.Trim()))
                chain.Add(c!.Trim());
        }

        AddIfNew(cultureCode);

        // 递归展开元信息中显式声明的多级 ParentCulture (使用 visited 防止循环, 单次查找复用快照字典)
        var resolvedMetaMap = metadataMap ?? BuildLanguageMetadataMap();
        var currentMetaCode = cultureCode;
        var parentVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { cultureCode };
        for (var depth = 0; depth < 16; depth++)
        {
            if (
                resolvedMetaMap.TryGetValue(currentMetaCode, out var meta) is false
                || meta.ParentCulture is null
            )
                break;

            var parentCode = meta.ParentCulture;
            if (parentVisited.Add(parentCode) is false)
                break;

            AddIfNew(parentCode);
            currentMetaCode = parentCode;
        }

        void AddDefaultRegionForNeutral(string candidate)
        {
            if (string.Equals(candidate, "en", StringComparison.OrdinalIgnoreCase))
                AddIfNew("en-US");
            else if (string.Equals(candidate, "ja", StringComparison.OrdinalIgnoreCase))
                AddIfNew("ja-JP");
        }

        // 中文区域特殊回退映射
        if (
            cultureCode.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || cultureCode.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || cultureCode.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || cultureCode.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
        )
        {
            AddIfNew("zh-Hant");
            AddIfNew("zh-TW");
            AddIfNew("zh-Hans");
            AddIfNew("zh");
        }
        else if (
            cultureCode.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase)
            || cultureCode.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase)
            || cultureCode.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cultureCode, "zh", StringComparison.OrdinalIgnoreCase)
        )
        {
            AddIfNew("zh-Hans");
            AddIfNew("zh-CN");
            AddIfNew("zh");
        }
        else
        {
            AddDefaultRegionForNeutral(cultureCode);
        }

        // 标准父文化逐级截断 (如 ja-JP -> ja -> ja-JP, en-GB -> en -> en-US)
        var dash = cultureCode.LastIndexOf('-');
        while (dash > 0)
        {
            var parent = cultureCode.Substring(0, dash);
            AddIfNew(parent);
            AddDefaultRegionForNeutral(parent);
            dash = parent.LastIndexOf('-');
        }

        // 同语言族回退 (使用已发现语言表匹配如 fr-CA -> fr -> fr-FR, ar-EG -> ar -> ar-SA)
        var primaryLanguage = ExtractPrimaryLanguageSubtag(cultureCode);
        if (string.IsNullOrEmpty(primaryLanguage) is false)
        {
            var familyMatches = new List<string>();
            foreach (var candidateCode in resolvedMetaMap.Keys)
            {
                if (
                    string.Equals(
                        ExtractPrimaryLanguageSubtag(candidateCode),
                        primaryLanguage,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    familyMatches.Add(candidateCode);
                }
            }
            familyMatches.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var match in familyMatches)
                AddIfNew(match);
        }

        if (includeDefault)
            AddIfNew(DefaultFallbackCulture);

        return chain;
    }

    internal (string Code, CultureInfo Info) GetCurrentCultureState()
    {
        lock (_stateLock)
            return (_currentCultureCode, _currentCultureInfo);
    }

    internal (string Code, CultureInfo Info, long Version) GetCurrentCultureStateWithVersion()
    {
        lock (_stateLock)
            return (
                _currentCultureCode,
                _currentCultureInfo,
                Volatile.Read(ref _notificationVersion)
            );
    }

    internal (string Code, CultureInfo Info, long Version) AdvanceNotificationVersion()
    {
        lock (_stateLock)
        {
            var version = Interlocked.Increment(ref _notificationVersion);
            return (_currentCultureCode, _currentCultureInfo, version);
        }
    }

    internal void RaiseMissingKey(string scope, string cultureCode, string key, string fallback)
    {
        MissingKeyDetected?.Invoke(
            this,
            new MissingKeyEventArgs(scope, cultureCode, key, fallback)
        );
    }

    /// <summary>
    /// 上报一条本地化运行时诊断错误事件 (供扩展适配层或外部数据源调用)
    /// </summary>
    /// <param name="args">错误诊断事件参数</param>
    public void ReportError(LocalizationErrorEventArgs args)
    {
        if (args is null)
            throw new ArgumentNullException(nameof(args));
        RaiseError(args);
    }

    internal void RaiseError(LocalizationErrorEventArgs args)
    {
        ErrorOccurred?.Invoke(this, args);
    }

    internal void DispatchNotification(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is not null)
            dispatcher.Dispatch(action);
        else
            action();
    }

    internal void InvokeCultureChangedHandlers(
        EventHandler<CultureChangedEventArgs>? handler,
        object sender,
        CultureChangedEventArgs args,
        string scopeName
    )
    {
        if (handler is null)
            return;

        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<CultureChangedEventArgs>)subscriber).Invoke(sender, args);
            }
            catch (Exception ex)
            {
                RaiseError(
                    new LocalizationErrorEventArgs(
                        scopeName,
                        nameof(CultureChanged),
                        $"CultureChanged subscriber threw an exception: {ex.Message}",
                        ex
                    )
                );
            }
        }
    }

    internal LanguageMetadata? RefreshCurrentLanguageMetadata()
    {
        lock (_metadataLock)
        {
            var code = CurrentCultureCode;
            var metadata = FindLanguageMetadata(code);
            Volatile.Write(ref _currentLanguageMetadata, metadata);
            return metadata;
        }
    }

    internal bool RefreshCurrentLanguageMetadataWithChangeDetection(out LanguageMetadata? metadata)
    {
        lock (_metadataLock)
        {
            var code = CurrentCultureCode;
            metadata = FindLanguageMetadata(code);
            var previous = Interlocked.Exchange(ref _currentLanguageMetadata, metadata);
            return AreMetadataEqual(previous, metadata) is false;
        }
    }

    internal void NotifyManagerMetadataChanged(LanguageMetadata? metadata)
    {
        var (code, info, version) = AdvanceNotificationVersion();
        var args = new CultureChangedEventArgs(
            code,
            code,
            info,
            metadata ?? CurrentLanguageMetadata ?? FindLanguageMetadata(code)
        );
        DispatchNotification(() =>
        {
            if (Volatile.Read(ref _notificationVersion) != version)
                return;

            InvokeCultureChangedHandlers(CultureChanged, this, args, scopeName: string.Empty);
        });
    }

    private static bool AreMetadataEqual(LanguageMetadata? left, LanguageMetadata? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        return left.ContentEquals(right);
    }

    private Dictionary<string, LanguageMetadata> BuildLanguageMetadataMap()
    {
        var ranked = new Dictionary<
            string,
            (LanguageMetadata Metadata, int Priority, string ScopeName)
        >(StringComparer.OrdinalIgnoreCase);

        foreach (var scope in _scopes.Values.OrderBy(s => s.ScopeName, StringComparer.Ordinal))
        {
            foreach (var entry in scope.DiscoverLanguagesWithPriority())
            {
                var candidate = entry.Metadata;
                if (ranked.TryGetValue(candidate.CultureCode, out var existing) is false)
                {
                    ranked[candidate.CultureCode] = (candidate, entry.Priority, scope.ScopeName);
                    continue;
                }

                if (
                    ShouldReplaceMetadata(
                        existing.Metadata,
                        existing.Priority,
                        existing.ScopeName,
                        candidate,
                        entry.Priority,
                        scope.ScopeName
                    )
                )
                {
                    ranked[candidate.CultureCode] = (candidate, entry.Priority, scope.ScopeName);
                }
            }
        }

        var map = new Dictionary<string, LanguageMetadata>(
            ranked.Count,
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var kv in ranked)
            map[kv.Key] = kv.Value.Metadata;
        return map;
    }

    private static bool ShouldReplaceMetadata(
        LanguageMetadata existing,
        int existingPriority,
        string existingScope,
        LanguageMetadata candidate,
        int candidatePriority,
        string candidateScope
    )
    {
        if (candidatePriority != existingPriority)
            return candidatePriority > existingPriority;
        if (candidate.IsExternal != existing.IsExternal)
            return candidate.IsExternal;
        return string.Compare(candidateScope, existingScope, StringComparison.Ordinal) >= 0;
    }

    private static string ExtractPrimaryLanguageSubtag(string cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            return string.Empty;

        var trimmed = cultureCode.Trim();
        var dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed.Substring(0, dash) : trimmed;
    }

    private LanguageMetadata? FindLanguageMetadata(string cultureCode)
    {
        var map = BuildLanguageMetadataMap();
        if (map.TryGetValue(cultureCode, out var exact))
            return exact;

        foreach (
            var candidate in BuildFallbackChain(
                cultureCode,
                includeDefault: false,
                metadataMap: map
            )
        )
        {
            if (map.TryGetValue(candidate, out var fallbackMeta))
                return fallbackMeta;
        }

        return null;
    }

    private LocalizationScope GetOrCreateInternalScope(string scopeName)
    {
        return _scopes.GetOrAdd(scopeName, name =>
        {
            var (code, info) = GetCurrentCultureState();
            return new LocalizationScope(this, name, code, info);
        });
    }

    private static CultureInfo TryGetCultureInfo(string code)
    {
        try
        {
            return CultureInfo.GetCultureInfo(code);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>
    /// 单个作用域的内部实现 (线程安全无锁快照 + 串行化重建 + 自动退订 IObservable)
    /// </summary>
    private sealed class LocalizationScope : ILocalizationScope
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

        public void AddProvider(ILocalizationProvider provider)
        {
            lock (_providerLock)
            {
                _providers.Add(provider);
                _providers.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            }
            RebuildSnapshotFromManager(invalidateProviderCache: false);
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
            var (code, info, version) = notifyManager
                ? _manager.AdvanceNotificationVersion()
                : _manager.GetCurrentCultureStateWithVersion();
            var args = new CultureChangedEventArgs(
                code,
                code,
                info,
                metadata ?? _manager.CurrentLanguageMetadata ?? _manager.FindLanguageMetadata(code)
            );
            _manager.DispatchNotification(() =>
            {
                if (Volatile.Read(ref _manager._notificationVersion) != version)
                    return;

                RaiseCultureChanged(args);
                if (notifyManager)
                {
                    _manager.InvokeCultureChangedHandlers(
                        _manager.CultureChanged,
                        _manager,
                        args,
                        scopeName: string.Empty
                    );
                }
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

    private sealed class ScopedTextObservable : IObservable<string>
    {
        private readonly LocalizationScope _scope;
        private readonly Func<string> _valueFactory;

        public ScopedTextObservable(LocalizationScope scope, Func<string> valueFactory)
        {
            _scope = scope;
            _valueFactory = valueFactory;
        }

        public IDisposable Subscribe(IObserver<string> observer)
        {
            if (observer is null)
                throw new ArgumentNullException(nameof(observer));

            var gate = new object();
            var disposed = 0;

            void Handler(object? sender, CultureChangedEventArgs e)
            {
                if (Volatile.Read(ref disposed) != 0)
                    return;

                lock (gate)
                {
                    if (Volatile.Read(ref disposed) != 0)
                        return;
                    observer.OnNext(_valueFactory());
                }
            }

            // 先订阅再推送初始值, 防止订阅与推送之间发生并发文化切换导致漏推送; Dispose 无锁设置标志以消除 AB-BA 死锁
            lock (gate)
            {
                _scope.CultureChanged += Handler;
                if (Volatile.Read(ref disposed) == 0)
                    observer.OnNext(_valueFactory());
            }

            return new Unsubscriber(_scope, Handler, () => Interlocked.Exchange(ref disposed, 1));
        }

        private sealed class Unsubscriber : IDisposable
        {
            private LocalizationScope? _scope;
            private EventHandler<CultureChangedEventArgs>? _handler;
            private Action? _onDispose;

            public Unsubscriber(
                LocalizationScope scope,
                EventHandler<CultureChangedEventArgs> handler,
                Action onDispose
            )
            {
                _scope = scope;
                _handler = handler;
                _onDispose = onDispose;
            }

            public void Dispose()
            {
                var scope = Interlocked.Exchange(ref _scope, null);
                var handler = Interlocked.Exchange(ref _handler, null);
                var onDispose = Interlocked.Exchange(ref _onDispose, null);
                onDispose?.Invoke();
                if (scope is not null && handler is not null)
                    scope.CultureChanged -= handler;
            }
        }
    }
}
