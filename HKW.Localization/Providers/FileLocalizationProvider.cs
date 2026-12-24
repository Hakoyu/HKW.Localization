using HKW.Localization.Internal;
using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 从单个外部语言包文件按可插拔 <see cref="ILanguagePackParser"/> 加载译文的数据源 (内置内存缓存, 损坏时保留上一版有效译文容错与尾沿防抖 FileSystemWatcher 单文件实时热重载)
/// </summary>
public sealed class FileLocalizationProvider
    : IReloadableLocalizationProvider,
        ILocalizationErrorSource,
        IDisposable
{
    private const int DefaultDebounceMilliseconds = 200;
    private readonly string _filePath;
    private readonly string _directoryPath;
    private readonly string _targetFileName;
    private readonly ILanguagePackParser _parser;
    private readonly string[] _extensions;
    private readonly Action? _onExternalChanged;
    private readonly int _debounceMilliseconds;
#if NET10_0_OR_GREATER
    private readonly Lock _cacheLock = new();
    private readonly Lock _watcherLock = new();
#else
    private readonly object _cacheLock = new();
    private readonly object _watcherLock = new();
#endif
    private bool _hasCachedResult;
    private LanguagePack? _cachedPack;
    private LanguagePack? _lastGoodPack;
    private long _cacheGeneration;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private readonly ManualResetEventSlim _callbacksIdle = new(initialState: true);
    private readonly AsyncLocal<bool> _isInCallback = new();
    private int _activeCallbacks;
    private bool _callbacksIdleDisposed;
    private bool _disposedByCallback;
    private bool _hotReloadRequested;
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
    /// 绑定的语言包文件完整路径
    /// </summary>
    public string FilePath => _filePath;

    /// <summary>
    /// 当前使用的语言包文本解析器
    /// </summary>
    public ILanguagePackParser Parser => _parser;

    /// <summary>
    /// 当前是否正在监听该文件变更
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
    /// 创建单文件外部语言包数据源
    /// </summary>
    /// <param name="filePath">外部语言包文件路径</param>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="priority">优先级 (默认 100)</param>
    /// <param name="enableHotReload">是否启用该文件的实时热重载监听</param>
    /// <param name="onExternalChanged">文件变更时的回调</param>
    /// <param name="debounceMilliseconds">热重载尾沿防抖毫秒数 (默认 200ms)</param>
    public FileLocalizationProvider(
        string filePath,
        string scope,
        ILanguagePackParser? parser = null,
        int priority = 100,
        bool enableHotReload = false,
        Action? onExternalChanged = null,
        int debounceMilliseconds = DefaultDebounceMilliseconds
    )
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException(
                "File path cannot be null or whitespace.",
                nameof(filePath)
            );

        _filePath = Path.GetFullPath(filePath);
        _targetFileName = Path.GetFileName(_filePath);
        if (string.IsNullOrEmpty(_targetFileName) || Directory.Exists(_filePath))
            throw new ArgumentException(
                "File path must point to a file name, not a directory.",
                nameof(filePath)
            );

        _directoryPath = Path.GetDirectoryName(_filePath) ?? string.Empty;
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        _parser = parser ?? JsonLanguagePackParser.Instance;
        _extensions = LanguagePackFileHelpers.NormalizeExtensions(_parser, nameof(parser));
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
    /// 清除内存缓存, 以便下次读取重新加载磁盘文件
    /// </summary>
    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cacheGeneration++;
            _hasCachedResult = false;
            _cachedPack = null;
        }
    }

    /// <summary>
    /// 枚举此单文件数据源提供的语言元信息 (文件不存在或从未成功解析时为空集合)
    /// </summary>
    public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages()
    {
        var pack = GetOrLoadPack();
        return pack is not null ? [pack.Metadata] : Array.Empty<LanguageMetadata>();
    }

    /// <summary>
    /// 加载指定文化代码的展平键值表, 若不匹配或文件不可用则返回 null
    /// </summary>
    public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode)
    {
        var pack = GetOrLoadPack();
        if (
            pack is not null
            && string.Equals(
                pack.Metadata.CultureCode,
                cultureCode,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return pack.Entries;
        }

        return null;
    }

    private LanguagePack? GetOrLoadPack()
    {
        long observedGeneration;
        LanguagePack? previousGood;
        lock (_cacheLock)
        {
            if (_hasCachedResult)
                return _cachedPack;
            observedGeneration = _cacheGeneration;
            previousGood = _lastGoodPack;
        }

        var (pack, nextGood) = LoadPackFromDisk(previousGood);

        lock (_cacheLock)
        {
            if (_hasCachedResult)
                return _cachedPack;

            if (_cacheGeneration == observedGeneration)
            {
                _cachedPack = pack;
                _lastGoodPack = nextGood;
                _hasCachedResult = true;
            }

            return pack;
        }
    }

    private (LanguagePack? Pack, LanguagePack? NextGood) LoadPackFromDisk(
        LanguagePack? previousGood
    )
    {
        if (File.Exists(_filePath) is false)
            return (null, null);

        try
        {
            var content = LanguagePackFileHelpers.ReadAllTextWithRetry(_filePath);
            var fallbackCode = LanguagePackFileHelpers.ExtractFallbackCultureFromPath(
                _filePath,
                _extensions
            );
            var pack = _parser.Parse(
                content,
                fallbackCode,
                isExternal: true,
                metadataWarningReporter: msg =>
                    Volatile
                        .Read(ref _errorReporter)
                        ?.Invoke(
                            new LocalizationErrorEventArgs(
                                Scope,
                                _filePath,
                                $"Metadata warning in '{_filePath}': {msg}"
                            )
                        )
            )
                ?? throw new InvalidDataException(
                    $"Language pack parser '{_parser.GetType().Name}' returned null for '{_filePath}'."
                );
            return (pack, pack);
        }
        catch (Exception ex)
        {
            Volatile
                .Read(ref _errorReporter)
                ?.Invoke(
                    new LocalizationErrorEventArgs(
                        Scope,
                        _filePath,
                        $"Failed to load localization file '{_filePath}': {ex.Message}",
                        ex
                    )
                );

            if (File.Exists(_filePath) && previousGood is not null)
                return (previousGood, previousGood);

            return (null, null);
        }
    }

    /// <summary>
    /// 尝试启动该文件所在目录的变更监听 (当构造时父目录尚未创建, 可在后续创建后手动调用)
    /// </summary>
    /// <returns>监听处于运行状态返回 true, 否则返回 false</returns>
    public bool TryStartWatcher()
    {
        lock (_watcherLock)
        {
            if (_disposed)
                return false;
            _hotReloadRequested = true;
            if (_watcher is not null)
                return _watcher.EnableRaisingEvents;
            if (string.IsNullOrEmpty(_directoryPath) || Directory.Exists(_directoryPath) is false)
                return false;

            return CreateWatcherLocked();
        }
    }

    private bool CreateWatcherLocked()
    {
        try
        {
            // 监听整个父目录并按目标文件名精确过滤, 以捕获编辑器通过临时文件原子替换 (Renamed) 的保存行为
            var watcher = new FileSystemWatcher(_directoryPath, "*.*")
            {
                NotifyFilter =
                    NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnWatcherEvent;
            watcher.Created += OnWatcherEvent;
            watcher.Deleted += OnWatcherEvent;
            watcher.Renamed += OnWatcherRenamed;
            watcher.Error += OnWatcherError;
            _watcher = watcher;
            return true;
        }
        catch (Exception ex)
        {
            Volatile
                .Read(ref _errorReporter)
                ?.Invoke(
                    new LocalizationErrorEventArgs(
                        Scope,
                        _filePath,
                        $"Failed to start FileSystemWatcher for '{_filePath}': {ex.Message}",
                        ex
                    )
                );
            return false;
        }
    }

    private void DisposeWatcherLocked()
    {
        var oldWatcher = _watcher;
        _watcher = null;
        if (oldWatcher is null)
            return;

        try
        {
            oldWatcher.EnableRaisingEvents = false;
            oldWatcher.Changed -= OnWatcherEvent;
            oldWatcher.Created -= OnWatcherEvent;
            oldWatcher.Deleted -= OnWatcherEvent;
            oldWatcher.Renamed -= OnWatcherRenamed;
            oldWatcher.Error -= OnWatcherError;
            oldWatcher.Dispose();
        }
        catch
        {
            // 忽略已损坏 Watcher 清理期间的异常
        }
    }

    internal void HandleWatcherErrorForTest(Exception? exception)
    {
        HandleWatcherError(exception);
    }

    private bool IsTargetFileName(string? name) =>
        string.IsNullOrEmpty(name) is false
        && string.Equals(
            Path.GetFileName(name),
            _targetFileName,
            StringComparison.OrdinalIgnoreCase
        );

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (IsTargetFileName(e.Name))
            ScheduleTrailingReload();
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsTargetFileName(e.Name) || IsTargetFileName(e.OldName))
            ScheduleTrailingReload();
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        HandleWatcherError(e.GetException());
    }

    private void HandleWatcherError(Exception? ex)
    {
        Volatile
            .Read(ref _errorReporter)
            ?.Invoke(
                new LocalizationErrorEventArgs(
                    Scope,
                    _filePath,
                    $"FileSystemWatcher error for '{_filePath}': {ex?.Message ?? "Unknown watcher error"}",
                    ex
                )
            );

        lock (_watcherLock)
        {
            if (_disposed is false)
            {
                DisposeWatcherLocked();
                if (
                    _hotReloadRequested
                    && string.IsNullOrEmpty(_directoryPath) is false
                    && Directory.Exists(_directoryPath)
                )
                {
                    CreateWatcherLocked();
                }
            }
        }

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

            lock (_watcherLock)
            {
                if (
                    _disposed is false
                    && _hotReloadRequested
                    && _watcher is null
                    && string.IsNullOrEmpty(_directoryPath) is false
                    && Directory.Exists(_directoryPath)
                )
                {
                    CreateWatcherLocked();
                }
            }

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
                        _filePath,
                        $"Hot-reload callback failed for '{_filePath}': {ex.Message}",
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
