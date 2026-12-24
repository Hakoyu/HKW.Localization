using System.Reflection;
using HKW.Localization.Internal;
using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 从程序集内嵌资源按可插拔 <see cref="ILanguagePackParser"/> 加载语言包的数据源
/// </summary>
public class EmbeddedLocalizationProvider : ILocalizationProvider, ILocalizationErrorSource
{
    private readonly Assembly _assembly;
    private readonly string? _resourcePrefix;
    private readonly ILanguagePackParser _parser;
    private readonly string[] _extensions;
    private readonly Dictionary<string, LanguagePack> _packs = new(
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
    /// 当前使用的语言包文本解析器
    /// </summary>
    public ILanguagePackParser Parser => _parser;

    /// <summary>
    /// 创建内嵌语言资源数据源 (当程序集包含非本地化同名后缀资源时, 强烈建议指定 resourcePrefix 如 ".Lang.")
    /// </summary>
    /// <param name="assembly">包含内嵌资源的程序集</param>
    /// <param name="scope">所属作用域名称</param>
    /// <param name="parser">可选语言包文本解析器 (默认使用 <see cref="JsonLanguagePackParser.Instance"/>)</param>
    /// <param name="resourcePrefix">可选资源名称过滤片段 (如 ".Lang.")</param>
    /// <param name="priority">优先级 (默认 0)</param>
    public EmbeddedLocalizationProvider(
        Assembly assembly,
        string scope,
        ILanguagePackParser? parser = null,
        string? resourcePrefix = null,
        int priority = 0
    )
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        Scope = string.IsNullOrWhiteSpace(scope)
            ? throw new ArgumentException("Scope cannot be null or whitespace.", nameof(scope))
            : scope.Trim();
        _parser = parser ?? JsonLanguagePackParser.Instance;
        _extensions = LanguagePackFileHelpers.NormalizeExtensions(_parser, nameof(parser));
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
                if (
                    LanguagePackFileHelpers.TryMatchExtension(
                        resName,
                        _extensions,
                        out var matchedExt
                    )
                    is false
                )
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
                    var fallbackCode =
                        LanguagePackFileHelpers.ExtractFallbackCultureFromResourceName(
                            resName,
                            matchedExt
                        );
                    var pack = _parser.Parse(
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
                    )
                        ?? throw new InvalidDataException(
                            $"Language pack parser '{_parser.GetType().Name}' returned null for '{resName}'."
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
}
