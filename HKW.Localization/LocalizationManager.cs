using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using HKW.Localization.Formatting;
using HKW.Localization.Internal;
using HKW.Localization.Providers;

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
    private readonly Lock _scopeLifecycleLock = new();
    private readonly Lock _scopeSynchronizationLock = new();
#else
    private readonly object _stateLock = new();
    private readonly object _metadataLock = new();
    private readonly object _scopeLifecycleLock = new();
    private readonly object _scopeSynchronizationLock = new();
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
    /// 默认回退文化代码 (所有回退链的最终兜底语言, 默认 "en").
    /// 设置新值时会立即调用 ReloadAllScopes() 重新加载全部作用域快照并广播通知.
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
                throw new ArgumentException(
                    "Default fallback culture cannot be null or whitespace.",
                    nameof(value)
                );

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
    /// 尝试移除已清空数据源的作用域 (适用于插件卸载后释放空闲作用域条目; 移除后同作用域的旧引用将不再参与后续切换, 请勿在仍依赖全局静态 Instance 单例时移除)
    /// </summary>
    /// <param name="scopeName">作用域名称</param>
    /// <returns>若作用域存在且无已注册数据源并成功移除则返回 true, 否则返回 false</returns>
    public bool TryRemoveScope(string scopeName)
    {
        if (string.IsNullOrWhiteSpace(scopeName))
            return false;

        var normalized = scopeName.Trim();
        lock (_scopeLifecycleLock)
        {
            if (_scopes.TryGetValue(normalized, out var scope) is false)
                return false;

            if (scope.TryMarkRemovedIfEmpty() is false)
                return false;

            return _scopes.TryRemove(normalized, out _);
        }
    }

    /// <summary>
    /// 注册自定义数据源并立即刷新对应作用域快照 (重复注册同一实例将自动去重)
    /// </summary>
    /// <param name="provider">要注册的数据源实例</param>
    /// <param name="notify">刷新快照后是否触发当前作用域的文化变更通知 (默认 true, 与 UnregisterProvider 对称; 设为 false 仅抑制当前作用域通知, 当前语言元信息变更或其他作用域回退链变化仍会同步广播)</param>
    public void RegisterProvider(ILocalizationProvider provider, bool notify = true)
    {
        if (provider is null)
            throw new ArgumentNullException(nameof(provider));
        var scopeName = NormalizeScopeName(provider.Scope, nameof(provider));
        if (provider is ILocalizationErrorSource errorSource)
            errorSource.SetErrorReporter(RaiseError);

        LocalizationScope scope;
        while (true)
        {
            scope = GetOrCreateInternalScope(scopeName);
            var addResult = scope.TryAddProvider(provider);
            if (addResult == LocalizationScope.AddProviderResult.ScopeRemoved)
                continue;
            if (addResult == LocalizationScope.AddProviderResult.Duplicate)
                return;
            break;
        }

        SynchronizeAfterScopeChange(scope, notifyChangedScope: notify);
    }

    /// <summary>
    /// 注销已注册的数据源并立即刷新对应作用域快照与通知.
    /// 若数据源实现了 <see cref="IDisposable"/> (例如 <see cref="FileSystemJsonLocalizationProvider"/>), 请在调用后自行释放或使用 <see cref="UnregisterProvider(ILocalizationProvider, bool)"/> 重载.
    /// </summary>
    /// <param name="provider">要注销的数据源实例</param>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public bool UnregisterProvider(ILocalizationProvider provider) =>
        UnregisterProvider(provider, dispose: false);

    /// <summary>
    /// 注销已注册的数据源并立即刷新对应作用域快照与通知, 可选择自动释放实现了 <see cref="IDisposable"/> 的数据源
    /// </summary>
    /// <param name="provider">要注销的数据源实例</param>
    /// <param name="dispose">注销成功后若数据源实现 <see cref="IDisposable"/> 是否自动调用 Dispose</param>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public bool UnregisterProvider(ILocalizationProvider provider, bool dispose)
    {
        if (provider is null)
            throw new ArgumentNullException(nameof(provider));
        if (string.IsNullOrWhiteSpace(provider.Scope))
            return false;

        var scopeName = provider.Scope.Trim();
        if (_scopes.TryGetValue(scopeName, out var scope) is false)
            return false;

        if (scope.TryRemoveProvider(provider) is false)
            return false;

        if (provider is ILocalizationErrorSource errorSource)
            errorSource.SetErrorReporter(null);

        if (dispose && provider is IDisposable disposable)
            disposable.Dispose();

        SynchronizeAfterScopeChange(scope, notifyChangedScope: true);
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
    /// 使用自定义 <see cref="ILanguagePackParser"/> 便捷注册程序集内嵌的语言资源包
    /// </summary>
    /// <param name="assembly">包含内嵌资源的程序集</param>
    /// <param name="scope">作用域名称</param>
    /// <param name="parser">语言包文本解析器</param>
    /// <param name="resourcePrefix">可选资源名称过滤片段</param>
    /// <param name="priority">优先级 (默认 0)</param>
    public EmbeddedLocalizationProvider RegisterEmbeddedResources(
        Assembly assembly,
        string scope,
        ILanguagePackParser parser,
        string? resourcePrefix = null,
        int priority = 0
    )
    {
        if (parser is null)
            throw new ArgumentNullException(nameof(parser));

        var provider = new EmbeddedLocalizationProvider(
            assembly,
            scope,
            parser,
            resourcePrefix,
            priority
        );
        RegisterProvider(provider);
        return provider;
    }

    /// <summary>
    /// 便捷注册磁盘外部 JSON 语言目录 (可选启用 FileSystemWatcher 实时热重载)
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
        FileSystemJsonLocalizationProvider? provider = null;
        provider = new FileSystemJsonLocalizationProvider(
            directoryPath,
            normalizedScope,
            priority,
            enableHotReload: false,
            onExternalChanged: () =>
            {
                if (
                    provider is not null
                    && _scopes.TryGetValue(normalizedScope, out var s)
                    && s.ContainsProvider(provider)
                )
                    s.ReloadAndNotify();
            }
        );
        RegisterProvider(provider);
        // 先在 RegisterProvider 中完成错误回调绑定, 再启动 Watcher 避免窗口期错误丢失
        if (enableHotReload && provider.TryStartWatcher() is false)
        {
            RaiseError(
                new LocalizationErrorEventArgs(
                    normalizedScope,
                    directoryPath,
                    $"Hot-reload watcher was not started because directory '{directoryPath}' does not currently exist. Call TryStartWatcher() after creating the directory."
                )
            );
        }
        return provider;
    }

    /// <summary>
    /// 使用自定义 <see cref="ILanguagePackParser"/> 便捷注册磁盘外部语言目录 (可选启用 FileSystemWatcher 实时热重载)
    /// </summary>
    /// <param name="scope">作用域名称</param>
    /// <param name="directoryPath">外部语言包目录路径</param>
    /// <param name="parser">语言包文本解析器</param>
    /// <param name="priority">优先级 (默认 100)</param>
    /// <param name="enableHotReload">是否启用目录变更实时监听</param>
    public FileSystemLocalizationProvider RegisterDirectory(
        string scope,
        string directoryPath,
        ILanguagePackParser parser,
        int priority = 100,
        bool enableHotReload = false
    )
    {
        if (string.IsNullOrWhiteSpace(scope))
            throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope));
        if (parser is null)
            throw new ArgumentNullException(nameof(parser));

        var normalizedScope = scope.Trim();
        FileSystemLocalizationProvider? provider = null;
        provider = new FileSystemLocalizationProvider(
            directoryPath,
            normalizedScope,
            parser,
            priority,
            enableHotReload: false,
            onExternalChanged: () =>
            {
                if (
                    provider is not null
                    && _scopes.TryGetValue(normalizedScope, out var s)
                    && s.ContainsProvider(provider)
                )
                    s.ReloadAndNotify();
            }
        );
        RegisterProvider(provider);
        if (enableHotReload && provider.TryStartWatcher() is false)
        {
            RaiseError(
                new LocalizationErrorEventArgs(
                    normalizedScope,
                    directoryPath,
                    $"Hot-reload watcher was not started because directory '{directoryPath}' does not currently exist. Call TryStartWatcher() after creating the directory."
                )
            );
        }
        return provider;
    }

    /// <summary>
    /// 便捷注册单个外部语言包文件 (可选自定义 <see cref="ILanguagePackParser"/> 与单文件实时热重载)
    /// </summary>
    /// <param name="scope">作用域名称</param>
    /// <param name="filePath">外部语言包文件路径</param>
    /// <param name="priority">优先级 (默认 100)</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 JSON 解析器)</param>
    /// <param name="enableHotReload">是否启用该文件的变更实时监听</param>
    public FileLocalizationProvider RegisterFile(
        string scope,
        string filePath,
        int priority = 100,
        ILanguagePackParser? parser = null,
        bool enableHotReload = false
    )
    {
        if (string.IsNullOrWhiteSpace(scope))
            throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope));

        var normalizedScope = scope.Trim();
        FileLocalizationProvider? provider = null;
        provider = new FileLocalizationProvider(
            filePath,
            normalizedScope,
            parser,
            priority,
            enableHotReload: false,
            onExternalChanged: () =>
            {
                if (
                    provider is not null
                    && _scopes.TryGetValue(normalizedScope, out var s)
                    && s.ContainsProvider(provider)
                )
                    s.ReloadAndNotify();
            }
        );
        RegisterProvider(provider);
        if (enableHotReload && provider.TryStartWatcher() is false)
        {
            RaiseError(
                new LocalizationErrorEventArgs(
                    normalizedScope,
                    provider.FilePath,
                    $"Hot-reload watcher was not started because parent directory of '{provider.FilePath}' does not currently exist. Call TryStartWatcher() after creating the directory."
                )
            );
        }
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
    /// <param name="forceReload">当目标文化与当前文化相同时是否强制重载并广播通知; 为 true 时会先失效数据源缓存再解析目标文化</param>
    public string SetCulture(string cultureCodeOrAuto, bool forceReload = false)
    {
        lock (_scopeSynchronizationLock)
            return SetCultureCore(cultureCodeOrAuto, forceReload);
    }

    private string SetCultureCore(string cultureCodeOrAuto, bool forceReload)
    {
        if (string.IsNullOrWhiteSpace(cultureCodeOrAuto))
            throw new ArgumentException(
                "Culture code cannot be null or whitespace. Pass \"Auto\" to match the system UI culture.",
                nameof(cultureCodeOrAuto)
            );

        // 强刷时先批量失效各作用域数据源缓存, 再基于最新元数据图解析目标文化与重建快照
        var scopes = _scopes.Values.ToArray();
        if (forceReload)
        {
            for (var i = 0; i < scopes.Length; i++)
                scopes[i].InvalidateProviderCaches();
        }

        var metadataMap = BuildLanguageMetadataMap();
        var resolvedCode = ResolveCultureCode(
            cultureCodeOrAuto,
            systemCultureOverride: null,
            prebuiltMetadataMap: metadataMap
        );
        var cultureInfo = TryGetCultureInfo(resolvedCode);
        string oldCode;
        long managerVersion;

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
            managerVersion = Interlocked.Increment(ref _notificationVersion);
        }

        // 若强刷期间新增了作用域, 重新采样以确保新作用域也参与重建
        scopes = _scopes.Values.ToArray();
        var scopeUpdates = new (
            LocalizationScope Scope,
            LocalizationScope.SnapshotRebuildResult Rebuild,
            CultureChangedEventArgs Args
        )[scopes.Length];

        // 仅按当前调用的目标文化解析元信息; 仅当当前调用仍是最新版本号时才更新缓存的 _currentLanguageMetadata
        var managerMetadata = FindLanguageMetadata(resolvedCode, metadataMap);
        lock (_metadataLock)
        {
            if (IsCurrentNotificationVersion(managerVersion))
                Volatile.Write(ref _currentLanguageMetadata, managerMetadata);
        }
        var managerArgs = new CultureChangedEventArgs(
            oldCode,
            resolvedCode,
            cultureInfo,
            managerMetadata
        );

        for (var i = 0; i < scopes.Length; i++)
        {
            var rebuild = scopes[i]
                .RebuildSnapshotFromManager(
                    invalidateProviderCache: false,
                    prebuiltMetadataMap: metadataMap
                );
            var scopeArgs = string.Equals(
                rebuild.CultureCode,
                resolvedCode,
                StringComparison.OrdinalIgnoreCase
            )
                ? managerArgs
                : new CultureChangedEventArgs(
                    oldCode,
                    rebuild.CultureCode,
                    rebuild.CultureInfo,
                    FindLanguageMetadata(rebuild.CultureCode, metadataMap)
                );
            scopeUpdates[i] = (scopes[i], rebuild, scopeArgs);
        }

        DispatchNotification(() =>
        {
            foreach (var (scope, rebuild, scopeArgs) in scopeUpdates)
            {
                if (scope.IsCurrentNotificationVersion(rebuild.ScopeVersion))
                    scope.RaiseCultureChanged(scopeArgs);
            }

            if (IsCurrentNotificationVersion(managerVersion))
                RaiseManagerCultureChanged(managerArgs);
        });

        return resolvedCode;
    }

    /// <summary>
    /// 强制重新加载全部作用域的数据源快照并通知刷新
    /// </summary>
    public void ReloadAllScopes()
    {
        lock (_scopeSynchronizationLock)
            ReloadAllScopesCore();
    }

    private void ReloadAllScopesCore()
    {
        var scopes = _scopes.Values.ToArray();
        for (var i = 0; i < scopes.Length; i++)
            scopes[i].InvalidateProviderCaches();

        var metadataMap = BuildLanguageMetadataMap();
        var scopeRebuilds = new (
            LocalizationScope Scope,
            LocalizationScope.SnapshotRebuildResult Rebuild
        )[scopes.Length];
        for (var i = 0; i < scopes.Length; i++)
        {
            var rebuild = scopes[i]
                .RebuildSnapshotFromManager(
                    invalidateProviderCache: false,
                    prebuiltMetadataMap: metadataMap
                );
            scopeRebuilds[i] = (scopes[i], rebuild);
        }

        string code;
        CultureInfo info;
        long managerVersion;
        lock (_stateLock)
        {
            code = _currentCultureCode;
            info = _currentCultureInfo;
            managerVersion = Interlocked.Increment(ref _notificationVersion);
        }
        var metadata = FindLanguageMetadata(code, metadataMap);
        lock (_metadataLock)
        {
            if (IsCurrentNotificationVersion(managerVersion))
                Volatile.Write(ref _currentLanguageMetadata, metadata);
        }
        var managerArgs = new CultureChangedEventArgs(code, code, info, metadata);
        var scopeUpdates = new (
            LocalizationScope Scope,
            LocalizationScope.SnapshotRebuildResult Rebuild,
            CultureChangedEventArgs Args
        )[scopeRebuilds.Length];

        for (var i = 0; i < scopeRebuilds.Length; i++)
        {
            var (scope, rebuild) = scopeRebuilds[i];
            var scopeArgs = string.Equals(
                rebuild.CultureCode,
                code,
                StringComparison.OrdinalIgnoreCase
            )
                ? managerArgs
                : new CultureChangedEventArgs(
                    rebuild.CultureCode,
                    rebuild.CultureCode,
                    rebuild.CultureInfo,
                    FindLanguageMetadata(rebuild.CultureCode, metadataMap)
                );
            scopeUpdates[i] = (scope, rebuild, scopeArgs);
        }

        DispatchNotification(() =>
        {
            foreach (var (scope, rebuild, scopeArgs) in scopeUpdates)
            {
                if (scope.IsCurrentNotificationVersion(rebuild.ScopeVersion))
                    scope.RaiseCultureChanged(scopeArgs);
            }

            if (IsCurrentNotificationVersion(managerVersion))
                RaiseManagerCultureChanged(managerArgs);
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
    ) => ResolveCultureCode(cultureCodeOrAuto, systemCultureOverride, prebuiltMetadataMap: null);

    private string ResolveCultureCode(
        string cultureCodeOrAuto,
        CultureInfo? systemCultureOverride,
        IReadOnlyDictionary<string, LanguageMetadata>? prebuiltMetadataMap
    )
    {
        if (string.IsNullOrWhiteSpace(cultureCodeOrAuto))
            throw new ArgumentException(
                "Culture code cannot be null or whitespace. Pass \"Auto\" to match the system UI culture.",
                nameof(cultureCodeOrAuto)
            );

        var metadataMap = prebuiltMetadataMap ?? BuildLanguageMetadataMap();
        var availableSet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in metadataMap.Values)
            availableSet[lang.CultureCode] = lang.CultureCode;

        var trimmed = cultureCodeOrAuto.Trim();
        if (string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase) is false)
        {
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
        var primaryLanguage = CultureFallbackResolver.ExtractPrimaryLanguageSubtag(sys.Name);
        if (string.IsNullOrEmpty(primaryLanguage) is false)
        {
            string? familyMatch = null;
            foreach (var code in availableSet.Values)
            {
                if (
                    string.Equals(
                        CultureFallbackResolver.ExtractPrimaryLanguageSubtag(code),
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

        var fallbackCode = DefaultFallbackCulture;
        foreach (
            var candidate in BuildFallbackChain(
                fallbackCode,
                includeDefault: false,
                metadataMap: metadataMap
            )
        )
        {
            if (availableSet.TryGetValue(candidate, out var defaultMatched))
                return defaultMatched;
        }

        return fallbackCode;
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
        var resolvedMetaMap = metadataMap ?? BuildLanguageMetadataMap();
        return CultureFallbackResolver.BuildFallbackChain(
            cultureCode,
            DefaultFallbackCulture,
            includeDefault,
            resolvedMetaMap
        );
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

    internal bool IsCurrentNotificationVersion(long version) =>
        Volatile.Read(ref _notificationVersion) == version;

    internal void RaiseManagerCultureChanged(CultureChangedEventArgs args)
    {
        InvokeCultureChangedHandlers(CultureChanged, this, args, scopeName: string.Empty);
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

    internal LanguageMetadata? RefreshCurrentLanguageMetadata(
        IReadOnlyDictionary<string, LanguageMetadata>? prebuiltMetadataMap = null
    )
    {
        lock (_metadataLock)
        {
            var code = CurrentCultureCode;
            var metadata = FindLanguageMetadata(code, prebuiltMetadataMap);
            Volatile.Write(ref _currentLanguageMetadata, metadata);
            return metadata;
        }
    }

    internal void ReloadSingleScope(LocalizationScope scope, bool notify)
    {
        SynchronizeAfterScopeChange(scope, notifyChangedScope: notify);
    }

    private void SynchronizeAfterScopeChange(
        LocalizationScope changedScope,
        bool notifyChangedScope
    )
    {
        lock (_scopeSynchronizationLock)
        {
            // Provider 注册/注销可在锁外修改集合; 这里串行化元数据图捕获、作用域重建与管理器元数据提交, 防止较早操作晚于较新操作完成并回写旧状态
            var metadataMap = BuildLanguageMetadataMap();
            var changedRebuild = changedScope.RebuildSnapshotFromManager(
                invalidateProviderCache: false,
                prebuiltMetadataMap: metadataMap
            );

            var affectedScopes =
                new List<(
                    LocalizationScope Scope,
                    LocalizationScope.SnapshotRebuildResult Rebuild
                )>();
            if (notifyChangedScope)
                affectedScopes.Add((changedScope, changedRebuild));

            var allScopes = _scopes.Values.ToArray();
            for (var i = 0; i < allScopes.Length; i++)
            {
                var peer = allScopes[i];
                if (ReferenceEquals(peer, changedScope) || peer.IsRemoved)
                    continue;

                var peerSnap = peer.CurrentSnapshot;
                var expectedChain = BuildFallbackChain(
                    peerSnap.CultureCode,
                    includeDefault: true,
                    metadataMap: metadataMap
                );
                if (AreFallbackChainsEqual(peerSnap.FallbackChain, expectedChain))
                    continue;

                var peerRebuild = peer.RebuildSnapshotFromManager(
                    invalidateProviderCache: false,
                    prebuiltMetadataMap: metadataMap
                );
                affectedScopes.Add((peer, peerRebuild));
            }

            var metadataChanged = RefreshCurrentLanguageMetadataWithChangeDetection(
                out var metadata,
                metadataMap
            );

            if (affectedScopes.Count == 0 && metadataChanged is false)
                return;

            string managerCode;
            CultureInfo managerInfo;
            long managerVersion;
            if (metadataChanged)
                (managerCode, managerInfo, managerVersion) = AdvanceNotificationVersion();
            else
                (managerCode, managerInfo, managerVersion) = GetCurrentCultureStateWithVersion();

            var resolvedManagerMetadata = metadata
                ?? CurrentLanguageMetadata
                ?? FindLanguageMetadata(managerCode, metadataMap);
            var managerArgs = metadataChanged
                ? new CultureChangedEventArgs(
                    managerCode,
                    managerCode,
                    managerInfo,
                    resolvedManagerMetadata
                )
                : null;

            var scopeUpdates = new (
                LocalizationScope Scope,
                LocalizationScope.SnapshotRebuildResult Rebuild,
                CultureChangedEventArgs Args
            )[affectedScopes.Count];

            for (var i = 0; i < affectedScopes.Count; i++)
            {
                var (scope, rebuild) = affectedScopes[i];
                var scopeArgs = string.Equals(
                    rebuild.CultureCode,
                    managerCode,
                    StringComparison.OrdinalIgnoreCase
                )
                    ? new CultureChangedEventArgs(
                        rebuild.CultureCode,
                        rebuild.CultureCode,
                        rebuild.CultureInfo,
                        resolvedManagerMetadata
                    )
                    : new CultureChangedEventArgs(
                        rebuild.CultureCode,
                        rebuild.CultureCode,
                        rebuild.CultureInfo,
                        FindLanguageMetadata(rebuild.CultureCode, metadataMap)
                    );
                scopeUpdates[i] = (scope, rebuild, scopeArgs);
            }

            DispatchNotification(() =>
            {
                foreach (var (scope, rebuild, scopeArgs) in scopeUpdates)
                {
                    if (scope.IsCurrentNotificationVersion(rebuild.ScopeVersion))
                        scope.RaiseCultureChanged(scopeArgs);
                }

                if (
                    metadataChanged
                    && managerArgs is not null
                    && IsCurrentNotificationVersion(managerVersion)
                )
                    RaiseManagerCultureChanged(managerArgs);
            });
        }
    }

    private static bool AreFallbackChainsEqual(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right
    )
    {
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase) is false)
                return false;
        }

        return true;
    }

    internal bool RefreshCurrentLanguageMetadataWithChangeDetection(
        out LanguageMetadata? metadata,
        IReadOnlyDictionary<string, LanguageMetadata>? prebuiltMetadataMap = null
    )
    {
        lock (_metadataLock)
        {
            var code = CurrentCultureCode;
            metadata = FindLanguageMetadata(code, prebuiltMetadataMap);
            var previous = Interlocked.Exchange(ref _currentLanguageMetadata, metadata);
            return AreMetadataEqual(previous, metadata) is false;
        }
    }

    private static bool AreMetadataEqual(LanguageMetadata? left, LanguageMetadata? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        return left.ContentEquals(right);
    }

    private Dictionary<string, LanguageMetadata> BuildLanguageMetadataMap() =>
        CultureFallbackResolver.BuildLanguageMetadataMap(_scopes.Values);

    internal LanguageMetadata? FindLanguageMetadata(
        string cultureCode,
        IReadOnlyDictionary<string, LanguageMetadata>? prebuiltMetadataMap = null
    )
    {
        var map = prebuiltMetadataMap ?? BuildLanguageMetadataMap();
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
        if (_scopes.TryGetValue(scopeName, out var existing) && existing.IsRemoved is false)
            return existing;

        lock (_scopeLifecycleLock)
        {
            if (_scopes.TryGetValue(scopeName, out existing) && existing.IsRemoved is false)
                return existing;

            var (code, info) = GetCurrentCultureState();
            var created = new LocalizationScope(this, scopeName, code, info);
            _scopes[scopeName] = created;
            return created;
        }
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
}
