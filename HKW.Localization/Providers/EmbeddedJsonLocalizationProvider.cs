using System.Reflection;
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
    private readonly Dictionary<string, ParsedLanguagePack> _packs = new(
        StringComparer.OrdinalIgnoreCase
    );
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
                    var pack = JsonLanguageParser.Parse(
                        content,
                        fallbackCode,
                        isExternal: false,
                        metadataWarningReporter: msg =>
                            Volatile
                                .Read(ref _errorReporter)
                                ?.Invoke(
                                    new LocalizationErrorEventArgs(
                                        Scope,
                                        resName,
                                        $"Metadata warning in '{resName}': {msg}"
                                    )
                                )
                    );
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
