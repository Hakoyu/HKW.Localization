using HKW.Localization.Internal;
using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 从磁盘目录按可插拔 <see cref="ILanguagePackParser"/> 加载外部/社区语言包的数据源 (内置内存缓存, 按文件保留上一版有效译文容错与尾沿防抖 FileSystemWatcher 实时热重载)
/// </summary>
public class FileSystemLocalizationProvider
    : IReloadableLocalizationProvider,
        ILocalizationErrorSource,
        IDisposable
{
    private const int DefaultDebounceMilliseconds = 200;
    private readonly string _directoryPath;
    private readonly ILanguagePackParser _parser;
    private readonly string[] _extensions;
    private readonly Action? _onExternalChanged;
    private readonly int _debounceMilliseconds;
    internal Func<string, IEnumerable<string>> FileEnumerator { get; set; }
#if NET10_0_OR_GREATER
    private readonly Lock _cacheLock = new();
    private readonly Lock _watcherLock = new();
#else
    private readonly object _cacheLock = new();
    private readonly object _watcherLock = new();
#endif
    private Dictionary<string, LanguagePack>? _cachedPacks;
    private Dictionary<string, LanguagePack> _lastGoodByFile = new(
        StringComparer.OrdinalIgnoreCase
    );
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
    /// 当前使用的语言包文本解析器
    /// </summary>
    public ILanguagePackParser Parser => _parser;

    /// <summary>
    /// 绑定的外部语言包目录路径
    /// </summary>
    public string DirectoryPath => _directoryPath;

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
    /// 创建磁盘目录语言包数据源
    /// </summary>
    /// <param name="directoryPath">外部语言包文件目录</param>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="priority">优先级 (默认 100, 高于内嵌资源以支持覆写)</param>
    /// <param name="enableHotReload">是否启用目录变更实时监听</param>
    /// <param name="onExternalChanged">目录文件变动时的回调</param>
    /// <param name="debounceMilliseconds">热重载尾沿防抖毫秒数 (默认 200ms)</param>
    public FileSystemLocalizationProvider(
        string directoryPath,
        string scope,
        ILanguagePackParser? parser = null,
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
        _parser = parser ?? JsonLanguagePackParser.Instance;
        _extensions = LanguagePackFileHelpers.NormalizeExtensions(_parser, nameof(parser));
        Priority = priority;
        _onExternalChanged = onExternalChanged;
        _debounceMilliseconds = Math.Max(0, debounceMilliseconds);
        FileEnumerator = EnumerateMatchingFiles;

        if (enableHotReload)
            TryStartWatcher();
    }

    private IEnumerable<string> EnumerateMatchingFiles(string directoryPath)
    {
        if (_extensions.Length == 1)
            return Directory.EnumerateFiles(directoryPath, "*" + _extensions[0]);

        return Directory
            .EnumerateFiles(directoryPath)
            .Where(path => LanguagePackFileHelpers.HasMatchingExtension(path, _extensions));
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

    private Dictionary<string, LanguagePack> GetOrLoadPacks()
    {
        long observedGeneration;
        Dictionary<string, LanguagePack> previousGoodByFile;
        lock (_cacheLock)
        {
            if (_cachedPacks is not null)
                return _cachedPacks;
            observedGeneration = _cacheGeneration;
            previousGoodByFile = _lastGoodByFile;
        }

        // 在锁外执行磁盘扫描与读取, 避免文件锁定重试期间长时间阻塞其他读线程
        var (packs, nextGoodByFile) = LoadPacksFromDisk(previousGoodByFile);

        lock (_cacheLock)
        {
            if (_cachedPacks is not null)
                return _cachedPacks;

            if (_cacheGeneration == observedGeneration)
            {
                _cachedPacks = packs;
                _lastGoodByFile = nextGoodByFile;
            }

            return packs;
        }
    }

    private (
        Dictionary<string, LanguagePack> Packs,
        Dictionary<string, LanguagePack> NextGoodByFile
    ) LoadPacksFromDisk(Dictionary<string, LanguagePack> previousGoodByFile)
    {
        var packs = new Dictionary<string, LanguagePack>(StringComparer.OrdinalIgnoreCase);
        var nextGoodByFile = new Dictionary<string, LanguagePack>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_directoryPath) is false)
            return (packs, nextGoodByFile);

        string[] files;
        try
        {
            files = FileEnumerator(_directoryPath)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            Volatile
                .Read(ref _errorReporter)
                ?.Invoke(
                    new LocalizationErrorEventArgs(
                        Scope,
                        _directoryPath,
                        $"Failed to enumerate localization files in '{_directoryPath}': {ex.Message}",
                        ex
                    )
                );
            // 目录扫描失败无法确认文件是否被删除, 此时复用上一版完整快照并保留按文件缓存
            foreach (
                var pair in previousGoodByFile.OrderBy(
                    pair => pair.Key,
                    StringComparer.OrdinalIgnoreCase
                )
            )
            {
                nextGoodByFile[pair.Key] = pair.Value;
                AddPackWithDuplicateWarning(packs, pair.Value, pair.Key);
            }
            return (packs, nextGoodByFile);
        }

        foreach (var file in files)
        {
            var normalizedFile = LanguagePackFileHelpers.NormalizeFullPathOrFallback(file);
            try
            {
                var content = LanguagePackFileHelpers.ReadAllTextWithRetry(file);
                var fallbackCode = LanguagePackFileHelpers.ExtractFallbackCultureFromPath(
                    file,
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
                                    file,
                                    $"Metadata warning in '{file}': {msg}"
                                )
                            )
                )
                    ?? throw new InvalidDataException(
                        $"Language pack parser '{_parser.GetType().Name}' returned null for '{file}'."
                    );
                nextGoodByFile[normalizedFile] = pack;
                AddPackWithDuplicateWarning(packs, pack, file);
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

                // 文件依然存在但本次读取或解析失败时, 按文件保留上一版有效解析结果避免临时损坏导致译文丢失
                if (
                    File.Exists(file)
                    && previousGoodByFile.TryGetValue(normalizedFile, out var lastGood)
                )
                {
                    nextGoodByFile[normalizedFile] = lastGood;
                    AddPackWithDuplicateWarning(packs, lastGood, file);
                }
            }
        }

        return (packs, nextGoodByFile);
    }

    private void AddPackWithDuplicateWarning(
        Dictionary<string, LanguagePack> packs,
        LanguagePack pack,
        string file
    )
    {
        if (packs.ContainsKey(pack.Metadata.CultureCode))
        {
            Volatile
                .Read(ref _errorReporter)
                ?.Invoke(
                    new LocalizationErrorEventArgs(
                        Scope,
                        file,
                        $"Duplicate filesystem localization culture '{pack.Metadata.CultureCode}' from '{file}' overwrote a previous file."
                    )
                );
        }
        packs[pack.Metadata.CultureCode] = pack;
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
            _hotReloadRequested = true;
            if (_watcher is not null)
                return _watcher.EnableRaisingEvents;
            if (Directory.Exists(_directoryPath) is false)
                return false;

            return CreateWatcherLocked();
        }
    }

    private bool CreateWatcherLocked()
    {
        try
        {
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
                        _directoryPath,
                        $"Failed to start FileSystemWatcher for '{_directoryPath}': {ex.Message}",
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

    private bool IsMatchingFileName(string? name) =>
        LanguagePackFileHelpers.HasMatchingExtension(name, _extensions);

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (IsMatchingFileName(e.Name))
            ScheduleTrailingReload();
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsMatchingFileName(e.Name) || IsMatchingFileName(e.OldName))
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
                    _directoryPath,
                    $"FileSystemWatcher error in '{_directoryPath}': {ex?.Message ?? "Unknown watcher error"}",
                    ex
                )
            );

        // 销毁已失效的旧 Watcher 并在目录仍存在时立即尝试自恢复
        lock (_watcherLock)
        {
            if (_disposed is false)
            {
                DisposeWatcherLocked();
                if (_hotReloadRequested && Directory.Exists(_directoryPath))
                    CreateWatcherLocked();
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

            // 若先前 Watcher 因目录删除重建等原因失效, 在回调时尝试重新恢复监听
            lock (_watcherLock)
            {
                if (
                    _disposed is false
                    && _hotReloadRequested
                    && _watcher is null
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
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 释放托管监听与定时器资源
    /// </summary>
    /// <param name="disposing">是否来自显式 Dispose 调用</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing is false)
            return;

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
