namespace HKW.Localization;

/// <summary>
/// 标记分部类由 HKW.Localization.SourceGenerator 自动生成强类型本地化代码
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class LocalizationClassAttribute : Attribute
{
    /// <summary>
    /// 主语言 JSON 文件名或相对后缀 (默认 "en.json")
    /// </summary>
    public string SourceFile { get; set; } = "en.json";

    /// <summary>
    /// 绑定的本地化作用域名称 (默认为类名)
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    /// 自动生成的强类型 Key 枚举名称 (默认为 "{ClassName}Key")
    /// </summary>
    public string? KeyEnumName { get; set; }

    /// <summary>
    /// 是否在编译期校验同目录下其他 *.json 附属语言文件的缺键, 占位符与孤儿键 (默认 true)
    /// </summary>
    public bool ValidateSiblingFiles { get; set; } = true;
}
