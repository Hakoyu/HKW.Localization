using System.Globalization;

namespace HKW.Localization;

/// <summary>
/// 可插拔文本格式化器接口 (默认支持索引格式与轻量 plural 复数语法)
/// </summary>
public interface ITextFormatter
{
    /// <summary>
    /// 使用指定文化格式化模板文本
    /// </summary>
    string Format(string template, CultureInfo culture, object?[] args);
}
