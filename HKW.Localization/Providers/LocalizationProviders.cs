using System.Reflection;
using System.Text;
using HKW.Localization.Internal;

namespace HKW.Localization.Providers;

/// <summary>
/// 从程序集内嵌资源 (*.json) 加载语言包的数据源
/// </summary>
public sealed class EmbeddedJsonLocalizationProvider
    : ILocalizationProvider,
        ILocalizationErrorSource
{
    private readonly Assembly _assembly;
    private readonly string? _resourcePrefix;
    private readonly Dictionary<string, ParsedLanguagePack> _packs =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];
    private bool _initialized;
#if NET10_0_OR_GREATER
    private readonly Lock _lock = new();
#else
    private readonly object _lock = new();
#endif
    private Action<LocalizationErrorEventArgs>? _errorReporter;

    /// <summary>
    /// 所属模块作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 覆盖优先级
    /// </summary>
    public int Priority { get; }

    /// <summary>
    /// 创建内嵌 JSON 资源数据源 (当程序集包含非本地化 JSON 资源时, 强烈建议指定 resourcePrefix 如 ".Lang.")
    /// </summary>
    /// <param name="assembly">包含内嵌 JSON 资源的程序集</param>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="resourcePrefix">可选资源名称过滤片段 (如 ".Lang.")</param>
    /// <param name="priority">优先级 (默认 0)</param>
    public EmbeddedJsonLocalizationProvider(
        Assembly assembly,
        string scope,
        string? resourcePrefix = null,
        int priority = 0
    )
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        _resourcePrefix = resourcePrefix;
        Priority = priority;
    }

    /// <summary>
    /// 设置加载错误上报回调
    /// </summary>
    public void SetErrorReporter(Action<LocalizationErrorEventArgs>? reporter)
    {
        Volatile.Write(ref _errorReporter, reporter);
    }

    /// <summary>
    /// 枚举此内嵌资源数据源支持的全部语言元信息
    /// </summary>
    public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages()
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _packs.Values.Select(p => p.Metadata).ToArray();
        }
    }

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不存在则返回 null
    /// </summary>
    public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode)
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _packs.TryGetValue(cultureCode, out var pack) ? pack.Entries : null;
        }
    }

    private void EnsureLoaded()
    {
        if (Volatile.Read(ref _initialized))
            return;

        lock (_lock)
        {
            if (_initialized)
                return;

            foreach (var resName in _assembly.GetManifestResourceNames())
            {
                if (resName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) is false)
                    continue;
                if (
                    string.IsNullOrEmpty(_resourcePrefix) is false
                    && resName.IndexOf(_resourcePrefix!, StringComparison.OrdinalIgnoreCase) < 0
                )
                    continue;

                try
                {
                    using var stream = _assembly.GetManifestResourceStream(resName);
                    if (stream is null)
                        continue;
                    using var reader = new StreamReader(stream);
                    var content = reader.ReadToEnd();
                    var fallbackCode = ExtractCultureCodeFromResourceName(resName);
                    var pack = JsonLanguageParser.Parse(content, fallbackCode, isExternal: false);
                    if (_packs.ContainsKey(pack.Metadata.CultureCode))
                    {
                        Volatile
                            .Read(ref _errorReporter)
                            ?.Invoke(
                                new LocalizationErrorEventArgs(
                                    Scope,
                                    resName,
                                    $"Duplicate embedded localization culture '{pack.Metadata.CultureCode}' from '{resName}' overwrote a previous resource. Specify resourcePrefix to disambiguate."
                                )
                            );
                    }
                    _packs[pack.Metadata.CultureCode] = pack;
                }
                catch (Exception ex)
                {
                    Volatile
                        .Read(ref _errorReporter)
                        ?.Invoke(
                            new LocalizationErrorEventArgs(
                                Scope,
                                resName,
                                $"Failed to load embedded localization resource '{resName}': {ex.Message}",
                                ex
                            )
                        );
                }
            }

            Volatile.Write(ref _initialized, true);
        }
    }

    private static string ExtractCultureCodeFromResourceName(string resourceName)
    {
        // 示例: MyApp.Assets.Lang.zh-Hans.json -> zh-Hans
        var withoutExt = resourceName.Substring(0, resourceName.Length - ".json".Length);
        var lastDot = withoutExt.LastIndexOf('.');
        return lastDot >= 0 ? withoutExt.Substring(lastDot + 1) : withoutExt;
    }
}

/// <summary>
/// 从磁盘目录 (*.json) 加载外部/社区语言包的数据源 (内置内存缓存与尾沿防抖 FileSystemWatcher 实时热重载)
/// </summary>
public sealed class FileSystemJsonLocalizationProvider
    : IReloadableLocalizationProvider,
        ILocalizationErrorSource,
        IDisposable
{
    private const int DefaultDebounceMilliseconds = 200;
    private readonly string _directoryPath;
    private readonly Action? _onExternalChanged;
    private readonly int _debounceMilliseconds;
#if NET10_0_OR_GREATER
    private readonly Lock _cacheLock = new();
    private readonly Lock _watcherLock = new();
#else
    private readonly object _cacheLock = new();
    private readonly object _watcherLock = new();
#endif
    private Dictionary<string, ParsedLanguagePack>? _cachedPacks;
    private long _cacheGeneration;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private readonly ManualResetEventSlim _callbacksIdle = new(initialState: true);
    private readonly AsyncLocal<bool> _isInCallback = new();
    private int _activeCallbacks;
    private bool _callbacksIdleDisposed;
    private bool _disposedByCallback;
    private Action<LocalizationErrorEventArgs>? _errorReporter;
    private bool _disposed;

    /// <summary>
    /// 所属模块作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 覆盖优先级
    /// </summary>
    public int Priority { get; }

    /// <summary>
    /// 当前是否正在监听目录文件变更
    /// </summary>
    public bool IsWatching
    {
        get
        {
            lock (_watcherLock)
                return _disposed is false && _watcher is not null && _watcher.EnableRaisingEvents;
        }
    }

    /// <summary>
    /// 创建磁盘目录 JSON 语言数据源
    /// </summary>
    /// <param name="directoryPath">语言 JSON 文件目录</param>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="priority">优先级 (默认 100, 高于内嵌资源以支持覆写)</param>
    /// <param name="enableHotReload">是否启用目录变更实时监听</param>
    /// <param name="onExternalChanged">目录文件变动时的回调</param>
    /// <param name="debounceMilliseconds">热重载尾沿防抖毫秒数 (默认 200ms)</param>
    public FileSystemJsonLocalizationProvider(
        string directoryPath,
        string scope,
        int priority = 100,
        bool enableHotReload = false,
        Action? onExternalChanged = null,
        int debounceMilliseconds = DefaultDebounceMilliseconds
    )
    {
        _directoryPath = directoryPath ?? throw new ArgumentNullException(nameof(directoryPath));
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        Priority = priority;
        _onExternalChanged = onExternalChanged;
        _debounceMilliseconds = Math.Max(0, debounceMilliseconds);

        if (enableHotReload)
            TryStartWatcher();
    }

    /// <summary>
    /// 设置加载错误上报回调
    /// </summary>
    public void SetErrorReporter(Action<LocalizationErrorEventArgs>? reporter)
    {
        Volatile.Write(ref _errorReporter, reporter);
    }

    /// <summary>
    /// 清除内存缓存, 以便下次读取重新扫描磁盘目录
    /// </summary>
    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cacheGeneration++;
            _cachedPacks = null;
        }
    }

    /// <summary>
    /// 枚举此磁盘目录数据源支持的全部语言元信息
    /// </summary>
    public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages()
    {
        var packs = GetOrLoadPacks();
        return packs.Values.Select(p => p.Metadata).ToArray();
    }

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不存在则返回 null
    /// </summary>
    public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode)
    {
        var packs = GetOrLoadPacks();
        return packs.TryGetValue(cultureCode, out var pack) ? pack.Entries : null;
    }

    private Dictionary<string, ParsedLanguagePack> GetOrLoadPacks()
    {
        long observedGeneration;
        lock (_cacheLock)
        {
            if (_cachedPacks is not null)
                return _cachedPacks;
            observedGeneration = _cacheGeneration;
        }

        // 在锁外执行磁盘扫描与读取, 避免文件锁定重试期间长时间阻塞其他读线程
        var packs = LoadPacksFromDisk();

        lock (_cacheLock)
        {
            if (_cachedPacks is not null)
                return _cachedPacks;

            if (_cacheGeneration == observedGeneration)
                _cachedPacks = packs;

            return packs;
        }
    }

    private Dictionary<string, ParsedLanguagePack> LoadPacksFromDisk()
    {
        var packs = new Dictionary<string, ParsedLanguagePack>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_directoryPath) is false)
            return packs;

        foreach (var file in Directory.EnumerateFiles(_directoryPath, "*.json"))
        {
            try
            {
                var content = ReadAllTextWithRetry(file);
                var fallbackCode = Path.GetFileNameWithoutExtension(file);
                var pack = JsonLanguageParser.Parse(content, fallbackCode, isExternal: true);
                packs[pack.Metadata.CultureCode] = pack;
            }
            catch (Exception ex)
            {
                Volatile
                    .Read(ref _errorReporter)
                    ?.Invoke(
                        new LocalizationErrorEventArgs(
                            Scope,
                            file,
                            $"Failed to load localization file '{file}': {ex.Message}",
                            ex
                        )
                    );
            }
        }

        return packs;
    }

    private static string ReadAllTextWithRetry(string path)
    {
        const int maxAttempts = 4;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                );
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true
                );
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt + 1 < maxAttempts)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }

        // 理论上不会到达此处, 兜底直接读取以便抛出最终异常
        return File.ReadAllText(path);
    }

    /// <summary>
    /// 尝试启动目录文件变更监听 (当构造时目录尚未创建, 可在后续创建目录后手动调用)
    /// </summary>
    /// <returns>监听处于运行状态返回 true, 否则返回 false</returns>
    public bool TryStartWatcher()
    {
        lock (_watcherLock)
        {
            if (_disposed)
                return false;
            if (_watcher is not null)
                return _watcher.EnableRaisingEvents;
            if (Directory.Exists(_directoryPath) is false)
                return false;

            _watcher = new FileSystemWatcher(_directoryPath, "*.*")
            {
                NotifyFilter =
                    NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += OnWatcherEvent;
            _watcher.Created += OnWatcherEvent;
            _watcher.Deleted += OnWatcherEvent;
            _watcher.Renamed += OnWatcherRenamed;
            _watcher.Error += OnWatcherError;
            return true;
        }
    }

    private static bool IsJsonFileName(string? name) =>
        string.IsNullOrEmpty(name) is false
        && name!.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (IsJsonFileName(e.Name))
            ScheduleTrailingReload();
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsJsonFileName(e.Name) || IsJsonFileName(e.OldName))
            ScheduleTrailingReload();
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        var ex = e.GetException();
        Volatile
            .Read(ref _errorReporter)
            ?.Invoke(
                new LocalizationErrorEventArgs(
                    Scope,
                    _directoryPath,
                    $"FileSystemWatcher error in '{_directoryPath}': {ex?.Message ?? "Unknown watcher error"}",
                    ex
                )
            );
        ScheduleTrailingReload();
    }

    private void ScheduleTrailingReload()
    {
        if (_onExternalChanged is null)
            return;

        var invokeImmediately = false;
        lock (_watcherLock)
        {
            if (_disposed)
                return;

            if (_debounceMilliseconds == 0)
            {
                if (EnterCallbackLocked() is false)
                    return;
                invokeImmediately = true;
            }
            else if (_debounceTimer is null)
            {
                _debounceTimer = new Timer(
                    OnDebounceElapsed,
                    null,
                    _debounceMilliseconds,
                    Timeout.Infinite
                );
            }
            else
            {
                _debounceTimer.Change(_debounceMilliseconds, Timeout.Infinite);
            }
        }

        if (invokeImmediately)
            InvokeExternalChangedEntered();
    }

    private void OnDebounceElapsed(object? state)
    {
        lock (_watcherLock)
        {
            if (EnterCallbackLocked() is false)
                return;
        }

        InvokeExternalChangedEntered();
    }

    private bool EnterCallbackLocked()
    {
        if (_disposed)
            return false;

        if (Interlocked.Increment(ref _activeCallbacks) == 1)
            _callbacksIdle.Reset();
        return true;
    }

    private void ExitCallback()
    {
        var shouldDisposeEvent = false;
        lock (_watcherLock)
        {
            if (Interlocked.Decrement(ref _activeCallbacks) == 0)
            {
                if (_callbacksIdleDisposed is false)
                    _callbacksIdle.Set();

                if (_disposedByCallback && _callbacksIdleDisposed is false)
                {
                    _callbacksIdleDisposed = true;
                    shouldDisposeEvent = true;
                }
            }
        }

        if (shouldDisposeEvent)
            _callbacksIdle.Dispose();
    }

    private void InvokeExternalChangedEntered()
    {
        var previousInCallback = _isInCallback.Value;
        _isInCallback.Value = true;
        try
        {
            if (Volatile.Read(ref _disposed))
                return;

            InvalidateCache();
            if (Volatile.Read(ref _disposed))
                return;

            _onExternalChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Volatile
                .Read(ref _errorReporter)
                ?.Invoke(
                    new LocalizationErrorEventArgs(
                        Scope,
                        _directoryPath,
                        $"Hot-reload callback failed for '{_directoryPath}': {ex.Message}",
                        ex
                    )
                );
        }
        finally
        {
            _isInCallback.Value = previousInCallback;
            ExitCallback();
        }
    }

    /// <summary>
    /// 释放文件监视器与防抖定时器资源 (等待正在执行的热重载回调完成后返回; 回调内重入调用不会自死锁)
    /// </summary>
    public void Dispose()
    {
        FileSystemWatcher? watcher;
        Timer? timer;

        var reentrant = _isInCallback.Value;
        lock (_watcherLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _disposedByCallback = reentrant;
            watcher = _watcher;
            _watcher = null;
            timer = _debounceTimer;
            _debounceTimer = null;
        }

        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnWatcherEvent;
            watcher.Created -= OnWatcherEvent;
            watcher.Deleted -= OnWatcherEvent;
            watcher.Renamed -= OnWatcherRenamed;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }

        if (timer is not null)
        {
            if (reentrant)
            {
                timer.Dispose();
            }
            else
            {
                using var timerDisposed = new ManualResetEvent(false);
                if (timer.Dispose(timerDisposed))
                    timerDisposed.WaitOne();
            }
        }

        if (reentrant)
            return;

        _callbacksIdle.Wait();
        var shouldDisposeEvent = false;
        lock (_watcherLock)
        {
            if (_callbacksIdleDisposed is false)
            {
                _callbacksIdleDisposed = true;
                shouldDisposeEvent = true;
            }
        }

        if (shouldDisposeEvent)
            _callbacksIdle.Dispose();
    }
}

/// <summary>
/// 内存字典本地化数据源 (适用于测试, 插件动态注册或运行时覆盖; 注册后修改字典需调用 Scope.Reload() 或 Manager.ReloadAllScopes() 生效)
/// </summary>
public sealed class MemoryLocalizationProvider : ILocalizationProvider
{
    private readonly Dictionary<
        string,
        (LanguageMetadata Meta, Dictionary<string, string> Table)
    > _tables = [with(StringComparer.OrdinalIgnoreCase)];
#if NET10_0_OR_GREATER
    private readonly Lock _lock = new();
#else
    private readonly object _lock = new();
#endif

    /// <summary>
    /// 所属模块作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 覆盖优先级
    /// </summary>
    public int Priority { get; }

    /// <summary>
    /// 创建内存字典数据源
    /// </summary>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="priority">优先级 (默认 50)</param>
    public MemoryLocalizationProvider(string scope, int priority = 50)
    {
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        Priority = priority;
    }

    /// <summary>
    /// 添加或更新一种语言的内存翻译表
    /// </summary>
    /// <param name="metadata">语言元信息</param>
    /// <param name="entries">展平后的键值翻译字典</param>
    public MemoryLocalizationProvider AddLanguage(
        LanguageMetadata metadata,
        IReadOnlyDictionary<string, string> entries
    )
    {
        if (metadata is null)
            throw new ArgumentNullException(nameof(metadata));
        if (entries is null)
            throw new ArgumentNullException(nameof(entries));

        lock (_lock)
        {
            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in entries)
                copy[kv.Key] = kv.Value;
            _tables[metadata.CultureCode] = (metadata, copy);
        }
        return this;
    }

    /// <summary>
    /// 移除指定文化代码的内存翻译表
    /// </summary>
    /// <param name="cultureCode">区域文化代码</param>
    /// <returns>若成功移除返回 true, 否则返回 false</returns>
    public bool RemoveLanguage(string cultureCode)
    {
        if (string.IsNullOrWhiteSpace(cultureCode))
            return false;

        lock (_lock)
            return _tables.Remove(cultureCode.Trim());
    }

    /// <summary>
    /// 清空此内存数据源中的全部语言表
    /// </summary>
    public void Clear()
    {
        lock (_lock)
            _tables.Clear();
    }

    /// <summary>
    /// 枚举此内存数据源支持的全部语言元信息
    /// </summary>
    public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages()
    {
        lock (_lock)
        {
            return _tables.Values.Select(x => x.Meta).ToArray();
        }
    }

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不存在则返回 null
    /// </summary>
    public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode)
    {
        lock (_lock)
        {
            return _tables.TryGetValue(cultureCode, out var pair) ? pair.Table : null;
        }
    }
}
