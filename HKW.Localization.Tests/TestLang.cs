using HKW.Localization;
using HKW.Localization.Avalonia.Extensions;

namespace HKW.Localization.Tests;

/// <summary>
/// 端到端测试用强类型本地化类 (由源生成器自动产出 TestLangKey 与强类型属性/Format_* 方法)
/// </summary>
[LocalizationClass(
    SourceFile = "zh-Hans.json",
    Scope = "TestApp",
    KeyEnumName = "TestLangKey",
    ValidateSiblingFiles = true
)]
public partial class TestLang;

/// <summary>
/// 5 行演示业务侧如何特化强类型枚举标记扩展
/// </summary>
public sealed class TestTrExtension : TypedTrExtension<TestLangKey>
{
    public TestTrExtension() { }

    public TestTrExtension(TestLangKey key)
        : base(key) { }

    protected override ILocalizationScope ResolveScope() => TestLang.Scope;

    protected override string GetRawKey(TestLangKey key) => TestLang.GetKeyName(key);

    protected override string GetFallback(TestLangKey key) => TestLang.GetFallback(key);
}
