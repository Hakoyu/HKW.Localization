using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 从磁盘目录 (*.json) 加载外部/社区语言包的数据源 (内置内存缓存, 按文件保留上一版有效译文容错与尾沿防抖 FileSystemWatcher 实时热重载)
/// </summary>
public sealed class FileSystemJsonLocalizationProvider : FileSystemLocalizationProvider
{
    private const int DefaultDebounceMilliseconds = 200;

    internal Func<string, IEnumerable<string>> JsonFileEnumerator
    {
        get => FileEnumerator;
        set => FileEnumerator = value;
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
        : base(
            directoryPath,
            scope,
            JsonLanguagePackParser.Instance,
            priority,
            enableHotReload,
            onExternalChanged,
            debounceMilliseconds
        ) { }
}
