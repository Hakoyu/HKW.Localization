using System.Reflection;
using HKW.Localization.Parsing;

namespace HKW.Localization.Providers;

/// <summary>
/// 从程序集内嵌资源 (*.json) 加载语言包的数据源
/// </summary>
public sealed class EmbeddedJsonLocalizationProvider : EmbeddedLocalizationProvider
{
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
        : base(assembly, scope, JsonLanguagePackParser.Instance, resourcePrefix, priority) { }
}
