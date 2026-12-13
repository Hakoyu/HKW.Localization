# HKW.Localization

一个面向 .NET 与 Avalonia 的**通用强类型、零反射、可运行时热切换**本地化框架家族。

## 包组成

- **`HKW.Localization`**：零 UI 依赖的核心运行时（`net10.0;netstandard2.0`，多模块作用域 `ILocalizationScope`、分层数据源 `ILocalizationProvider`、多级语言回退链、线程安全无锁快照、可插拔 `ITextFormatter`、`IObservable<string>` 响应式订阅、零反射 `LocalizationKeyRegistry` 及错误/缺键诊断事件）。
- **`HKW.Localization.SourceGenerator`**：Roslyn 增量源生成器（零外部依赖 JSON 解析），支持 `[LocalizationClass]` 与 MSBuild 约定双轨接入，自动生成带默认原文 XML 摘要的强类型枚举与代理类（支持全局单例 `Instance` 及可释放自定义作用域工厂 `Create(...)`）、精确参数个数的 `Format_*` 方法、零反射枚举自动注册，以及编译期附属语言缺键/占位符/孤儿键体检（`HKWLOC001~009`）。
- **`HKW.Localization.Avalonia`**：Avalonia 12+ 适配层（`net10.0`），提供零反射热切换标记扩展 `{loc:Tr ...}`（同时支持字符串键与已注册强类型枚举键，支持 `Arg0..Arg3` 动态多参数 `MultiBinding` 并保留缺失槽位索引）与 `TypedTrExtension<TKeyEnum>` 基类、UI 线程调度与遵循视觉树生命周期的自动 RTL `FlowDirection`。

## 快速上手

### 1. 在 `.csproj` 中配置语言文件

```xml
<ItemGroup>
  <AdditionalFiles Include="Lang\*.json" />
  <EmbeddedResource Include="Lang\*.json" />
</ItemGroup>
```

> 或直接配置 `<HkwLocalizationDirectory>Lang</HkwLocalizationDirectory>`，由 `HKW.Localization.SourceGenerator` 的 `buildTransitive` 自动安全引入。

### 2. 编写嵌套 JSON 语言包

```json
{
  "$meta": {
    "code": "zh-Hans",
    "nativeName": "简体中文",
    "englishName": "Simplified Chinese",
    "isRtl": false
  },
  "Common": {
    "Save": "保存",
    "FoundItems": "已发现 {0} 个项目",
    "FilePlural": "{0, plural, =0{无文件} one{1 个文件} other{# 个文件}}"
  }
}
```

### 3. 声明强类型本地化类

```csharp
using HKW.Localization;

namespace MyApp.Lang;

[LocalizationClass(SourceFile = "zh-Hans.json", Scope = "MyApp", KeyEnumName = "AppLangKey")]
public partial class AppLang;
```

### 4. 启动初始化、热重载与自定义管理器

```csharp
LocalizationManager.Default.RegisterEmbeddedJsonResources(typeof(AppLang).Assembly, scope: "MyApp");
var extProvider = LocalizationManager.Default.RegisterDirectory(
    "MyApp",
    Path.Combine(appData, "lang"),
    priority: 100,
    enableHotReload: true
);
LocalizationManager.Default.ErrorOccurred += (_, e) => Console.Error.WriteLine(e.Message);

AvaloniaLocalizationHost.Initialize();
LocalizationManager.Default.SetCulture("en-US");

// 需要隔离容器或单元测试时, 可创建独立可释放代理实例:
using var scopedLang = AppLang.Create(customManager);
```

> 对 `net5.0+` 消费方，生成器通过 `[ModuleInitializer]` 自动完成枚举注册。对于 `netstandard2.0` / .NET Framework 项目，若仅使用强类型枚举而从未触及 `AppLang` 类型，请在启动阶段显式调用 `AppLang.RegisterKeyMapping()`。

### 5. 在 AXAML 中零反射热切换绑定

```xml
<!-- 通用 TrExtension: 直接传已注册的强类型枚举 (自动推断 Scope 与主语言原文回退) -->
<Button Content="{loc:Tr {x:Static lang:AppLangKey.Common_Save}}" />
<Button Content="{loc:Tr {x:Static lang:AppLangKey.Common_Save}, Scope=MyApp}" />

<!-- 通用 TrExtension: 按字符串键 + 动态参数绑定 -->
<TextBlock Text="{loc:Tr Common.FoundItems, Scope=MyApp, Arg0={Binding Count}}" />

<!-- 绑定源生成器生成的 INotifyPropertyChanged 单例 -->
<TextBlock Text="{Binding Source={x:Static lang:AppLang.Instance}, Path=Common_Save}" />

<!-- 自动 RTL FlowDirection (自动随视觉树附着/脱离订阅与退订) -->
<Window loc:LocalizationBehavior.AutoFlowDirection="True" />
```

`RegisterProvider(provider)` 注册后默认触发对应作用域刷新通知，行为与 `UnregisterProvider` 对称。如需仅预加载但暂不广播，可调用 `RegisterProvider(provider, notify: false)`，之后再调用 `Reload()` 或 `ReloadAllScopes()`。

默认 `DefaultTextFormatter` 支持标准索引格式与轻量 CLDR 复数子集（包括 `zero/one/two/few/many/other`），并支持复数文本中的 `#`、`\#` 与 `'#'` 字面转义。

## 编译期诊断码 (`HKWLOC001~009`)

| 诊断码 | 级别 | 说明 |
| --- | --- | --- |
| `HKWLOC001` | Error | 本地化 JSON 语法或结构无效（如非字符串叶子、重复键、未闭合注释） |
| `HKWLOC002` | Error | 展平键产生重复的 C# 标识符或与代理类保留成员名冲突 |
| `HKWLOC003` | Error | 附属语言占位符与主语言不一致 |
| `HKWLOC004` | Warning | 附属语言缺失主语言中定义的键 |
| `HKWLOC005` | Warning | 附属语言包含主语言中不存在的孤儿键 |
| `HKWLOC006` | Warning | 未在 `AdditionalFiles` 中找到指定的主语言 JSON 文件 |
| `HKWLOC007` | Error | `[LocalizationClass]` 标记目标非法（必须为顶层非泛型非静态 `partial class`） |
| `HKWLOC008` | Error | 占位符索引非法或超过上限 (`[0, 31]`) |
| `HKWLOC009` | Warning | 主语言 `SourceFile` 匹配到多个 `AdditionalFiles` 存在歧义 |
