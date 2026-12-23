# HKW.Localization

一个面向 .NET 与 Avalonia 的**通用强类型、零反射、可运行时热切换**本地化框架家族。

## 包组成

- **`HKW.Localization`**：开箱即用的核心运行时 + 内嵌 Roslyn 增量源生成器（运行时支持 `net10.0;net8.0;netstandard2.0` 与 AOT/裁剪，零 UI 依赖；包内自带 `analyzers/dotnet/cs/HKW.Localization.SourceGenerator.dll` 与 `buildTransitive/HKW.Localization.targets`，最低兼容 `Microsoft.CodeAnalysis.CSharp 4.8.0`，零第三方运行时穿透依赖）。提供多模块作用域 `ILocalizationScope`、分层数据源 `ILocalizationProvider`、多级语言回退链、线程安全无锁快照、带双代桶 AST 缓存的可插拔 `ITextFormatter`、`IObservable<string>` 响应式订阅、零反射 `LocalizationKeyRegistry`、错误/缺键诊断事件，以及 `[LocalizationClass]` / MSBuild 双轨强类型代码生成与编译期附属语言静态体检（`HKWLOC0001~0010`，支持 `#pragma warning disable` 精确抑制）。
- **`HKW.Localization.Avalonia`**：Avalonia 12+ 适配层（`net10.0;net8.0`，支持 AOT/裁剪，传递引用 `HKW.Localization` 及其内嵌源生成器），提供统一 XAML 命名空间 `xmlns:loc="https://github.com/Hakoyu/HKW.Localization"`、零反射热切换标记扩展 `{loc:Tr ...}`（同时支持字符串键与已注册强类型枚举键，支持 `Arg0..Arg3` 快捷槽位与任意长度 `Args` 参数集合并保留缺失槽位索引）与 `TypedTrExtension<TKeyEnum>` 基类、UI 线程调度与遵循视觉树生命周期的自动 RTL `FlowDirection`。

## 快速上手

### 1. 安装 NuGet 包并在 `.csproj` 中配置语言文件

纯 .NET / 控制台 / 后端或共享类库安装 **`HKW.Localization`**；Avalonia 项目直接安装 **`HKW.Localization.Avalonia`**（会自动传递启用内嵌源生成器与 MSBuild `buildTransitive` 规则）：

```xml
<ItemGroup>
  <AdditionalFiles Include="Lang\*.json" />
  <EmbeddedResource Include="Lang\*.json" />
</ItemGroup>
```

> 或直接配置 `<HkwLocalizationDirectory>Lang</HkwLocalizationDirectory>`，由 `HKW.Localization` 包内的 `buildTransitive/HKW.Localization.targets` 自动安全引入；如仅需编译期校验与外部磁盘加载而不嵌入程序集，可设置 `<HkwLocalizationAutoEmbed>false</HkwLocalizationAutoEmbed>`。未显式声明 `$meta.code` 的内嵌 JSON 资源文件名建议使用标准连字符区域码（如 `zh-Hans.json`、`en-US.json`），避免在文件名中使用额外点号。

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

// SourceFile 默认值为 "en.json", 可按需指定为其他主语言文件
[LocalizationClass(SourceFile = "zh-Hans.json", Scope = "MyApp", KeyEnumName = "AppLangKey")]
public partial class AppLang;
```

### 4. 启动初始化、热重载与自定义管理器

```csharp
// 建议先订阅错误事件, 再注册数据源, 以捕获启动期资源解析异常
LocalizationManager.Default.ErrorOccurred += (_, e) => Console.Error.WriteLine(e.Message);

// 当程序集包含非本地化 JSON 资源时, 建议传入 resourcePrefix (如 ".Lang.") 精确过滤
LocalizationManager.Default.RegisterEmbeddedJsonResources(
    typeof(AppLang).Assembly,
    scope: "MyApp",
    resourcePrefix: ".Lang."
);
var extProvider = LocalizationManager.Default.RegisterDirectory(
    "MyApp",
    Path.Combine(appData, "lang"),
    priority: 100,
    enableHotReload: true
);

AvaloniaLocalizationHost.Initialize();
LocalizationManager.Default.SetCulture("en-US");

// 需要隔离容器或单元测试时, 可创建独立可释放代理实例:
using var scopedLang = AppLang.Create(customManager);
```

> `LocalizationManager` 默认当前文化与 `DefaultFallbackCulture` 均为 `"en"`（与 `[LocalizationClass]` 默认 `SourceFile = "en.json"` 对齐），可按需在启动时调用 `SetCulture(...)` 或调整 `DefaultFallbackCulture`。`SetCulture`、`ResolveCultureCode` 与 `DefaultFallbackCulture` 均严格拒绝 `null` 或空白字符串（抛出 `ArgumentException`），仅显式传入 `"Auto"` 时按系统 UI 文化自动匹配；调用 `SetCulture("Auto", forceReload: true)` 时会先失效全部数据源缓存再重新匹配系统语言。
>
> `AppLang.Create(...)` 创建的独立代理实例可通过 `scopedLang.BoundScope` 直接访问其绑定的 `ILocalizationScope`；插件卸载释放空闲作用域时，可先注销数据源再调用 `LocalizationManager.TryRemoveScope(...)` 与 `LocalizationKeyRegistry.UnregisterEnum<TKeyEnum>()`。注意：`TryRemoveScope(...)` 移除后旧作用域引用将不再参与后续切换，请勿在仍使用全局单例 `AppLang.Instance` 时移除其对应作用域；需要同进程热装卸的插件模块请改用 `AppLang.Create(...)` 并在卸载前释放代理、重新加载时重新创建。此外，源生成器生成的键枚举底层整数按主语言 JSON 条目顺序分配，不保证跨版本稳定，跨版本持久化请保存原始键字符串与作用域名称。
>
> 对 `net5.0+` 且语言版本为 C# 9.0+ 的消费方，生成器通过 `[ModuleInitializer]` 自动完成枚举注册。对于 `netstandard2.0` / .NET Framework 项目、将 `<LangVersion>` 锁定在 C# 9.0 以下（如 C# 7.3 / 8.0）的项目，或由 `netstandard2.0` 共享类库定义枚举并交由 Avalonia 使用的场景，若仅使用强类型枚举而从未触及 `AppLang` 类型，请在启动阶段显式调用 `AppLang.RegisterKeyMapping()`。

### 5. 在 AXAML 中零反射热切换绑定

通过统一 XAML 命名空间 `xmlns:loc="https://github.com/Hakoyu/HKW.Localization"` 即可同时使用 `Tr`、`TypedTrExtension` 与 `LocalizationBehavior`：

```xml
<!-- 通用 TrExtension: 直接传已注册的强类型枚举 (自动推断 Scope 与主语言原文回退) -->
<Button Content="{loc:Tr {x:Static lang:AppLangKey.Common_Save}}" />
<Button Content="{loc:Tr {x:Static lang:AppLangKey.Common_Save}, Scope=MyApp}" />

<!-- 通用 TrExtension: 按字符串键 + 动态绑定/静态常量参数 (支持 Arg0..Arg3 快捷槽位, 超过 4 个参数可通过 Args 集合传入) -->
<TextBlock Text="{loc:Tr Common.FoundItems, Scope=MyApp, Arg0={Binding Count}}" />
<TextBlock Text="{loc:Tr Common.Summary, Scope=MyApp, Arg0={Binding OkCount}, Arg1=0}" />

<!-- 绑定源生成器生成的 INotifyPropertyChanged 单例 -->
<TextBlock Text="{Binding Source={x:Static lang:AppLang.Instance}, Path=Common_Save}" />

<!-- 自动 RTL FlowDirection (自动随视觉树附着/脱离订阅与退订, 热重载修改 $meta.isRtl 时亦自动同步) -->
<Window xmlns:loc="https://github.com/Hakoyu/HKW.Localization"
        loc:LocalizationBehavior.AutoFlowDirection="True" />
```

`RegisterProvider(provider)` 与 `ILocalizationScope.Reload()` 默认在刷新快照后广播作用域变更通知（若当前语言的 `LanguageMetadata` 发生变化，还会同步广播 `LocalizationManager.CultureChanged`；若全局回退链变化波及同管理器下的其他作用域，相关作用域亦会同步重建快照并广播通知）。传入 `notify: false`（`RegisterProvider(provider, notify: false)` 或 `scope.Reload(notify: false)`）仅抑制**当前变更作用域自身**的 `CultureChanged` 通知——若本次变更修改了当前语言 `LanguageMetadata`（如 RTL 方向）或改变了其他作用域的有效回退链，仍会通知 `LocalizationManager.CultureChanged` 或受波及作用域，以保证全局元数据与跨模块译文一致。磁盘热重载期间若已加载的 JSON 文件因编辑器保存中间态暂时损坏，将上报 `ErrorOccurred` 并按文件保留上一版有效译文，直至文件恢复有效或确认被删除。注销可释放数据源（如 `FileSystemJsonLocalizationProvider`）时可调用 `UnregisterProvider(provider, dispose: true)` 自动释放底层监听句柄。`ILocalizationScope` 同时支持索引器 `scope["Common.Save"]` 与 `GetAllKeys()` 快照键枚举，`MemoryLocalizationProvider` 支持 `RemoveLanguage(...)` 与 `Clear()`。

区域回退链内置中文繁简互退策略（如 `zh-TW` / `zh-Hant` 依次回退 `zh-Hant -> zh-TW -> zh-Hans -> zh -> DefaultFallbackCulture`）以及常见语言默认区域映射（`en -> en-US`、`ja -> ja-JP`、`ko -> ko-KR`、`fr -> fr-FR`、`de -> de-DE`、`es -> es-ES`、`pt -> pt-BR`、`ru -> ru-RU`、`ar -> ar-SA`）；如需自定义父级回退链，可在语言文件 `$meta.parent` 中显式覆盖。

默认 `DefaultTextFormatter` 与源生成器共享同一套模板解析器（内置双代桶交替 AST 缓存，兼顾有界内存与热点模板长驻），支持标准索引格式（对齐分量严格遵循 .NET 规则，仅支持可选负号 `-`）与轻量 CLDR 复数子集（内置 `zh/ja/ko/vi/th`、`fr/pt`、`ru/uk`、`pl`、`ar` 及默认西欧整数复数规则；其中东亚语言为兼容常见简化模板在精确整数 `1` 时亦允许命中 `one`）。精确匹配选择器（`=<数字>`）与整数复数分类均采用严格数值相等（区分整型/`decimal` 与有限浮点，非整数小数与超安全范围浮点均归入 `other`，不使用容差近似）。复数分支内支持 `#`（等价于对应复数参数的 `{n}` 通用格式；如需千分位或小数格式修饰可直接在分支内写 `{0:N0}`）、`\#`、`{{...}}` 以及 ICU 单引号字面转义（`'#'`、`'{'`、`'}'`、`''`）。编译期与运行期均强制校验复数分支选择器（仅允许 `zero`/`one`/`two`/`few`/`many`/`other` 或 `=<数字>`，且禁止重复选择器）以及必选 `other` 分支。

> **多模块语言文件目录建议**：当项目包含多个独立 `[LocalizationClass]` 且启用 `ValidateSiblingFiles = true` 时，建议为每个模块单独划分目录（如 `Lang/ModuleA/*.json`、`Lang/ModuleB/*.json`），避免同目录内其他模块主文件被识别为附属语言文件。

## MSBuild 约定配置属性（零代码模式与自动引入）

安装 `HKW.Localization`（或 `HKW.Localization.Avalonia`）后，可在 `.csproj` 的 `<PropertyGroup>` 中使用以下属性自动引入语言包或免写 `[LocalizationClass]` 声明：

| MSBuild 属性 | 默认值 | 说明 |
| --- | --- | --- |
| `HkwLocalizationDirectory` | （空） | 约定语言文件目录（如 `Lang`），自动将该目录下 `*.json` 加入 `AdditionalFiles` 与 `EmbeddedResource` |
| `HkwLocalizationAutoInclude` | `true` | 设为 `false` 时关闭 `HkwLocalizationDirectory` 的自动引入 |
| `HkwLocalizationAutoEmbed` | `true` | 设为 `false` 时仅加入 `AdditionalFiles` 做编译期校验而不嵌入 `EmbeddedResource` |
| `HkwLocalizationPrimaryFile` | （空） | 启用 MSBuild 零代码生成模式时指定的主语言文件名或相对后缀（如 `en-US.json`） |
| `HkwLocalizationNamespace` | `Localization` | 零代码模式生成类的命名空间 |
| `HkwLocalizationClassName` | `Lang` | 零代码模式生成的代理类名 |
| `HkwLocalizationScope` | 同类名 | 零代码模式绑定的作用域名称 |
| `HkwLocalizationKeyEnumName` | `{ClassName}Key` | 零代码模式生成的强类型 Key 枚举名 |
| `HkwLocalizationValidateSiblings` | `true` | 设为 `false` 时关闭同目录附属语言文件的编译期一致性校验 |

## 编译期诊断码 (`HKWLOC0001~0010`)

| 诊断码 | 级别 | 说明 |
| --- | --- | --- |
| `HKWLOC0001` | Error | 本地化 JSON 语法或结构无效（如非字符串叶子、空键、重复键、未闭合注释） |
| `HKWLOC0002` | Error | 展平键产生重复的 C# 标识符、与代理类/键枚举保留名称冲突或与 `Format_*` 方法名碰撞 |
| `HKWLOC0003` | Error | 附属语言占位符与主语言不一致 |
| `HKWLOC0004` | Warning | 附属语言缺失主语言中定义的键 |
| `HKWLOC0005` | Warning | 附属语言包含主语言中不存在的孤儿键 |
| `HKWLOC0006` | Warning | 未在 `AdditionalFiles` 中找到指定的主语言 JSON 文件 |
| `HKWLOC0007` | Error | `[LocalizationClass]` 标记目标非法（必须为顶层非 `file` 非抽象非泛型非静态 `partial class`，且同命名空间 `KeyEnumName` 不可重复） |
| `HKWLOC0008` | Error | 占位符索引非法或超过上限 (`[0, 31]`)，或模板大括号/对齐/复数块/重复选择器语法无效 |
| `HKWLOC0009` | Warning | 主语言 `SourceFile` 匹配到多个 `AdditionalFiles` 存在歧义 |
| `HKWLOC0010` | Warning | 占位符索引不连续（如仅使用 `{2}` 而跳过了 `{0}`/`{1}`），可能为笔误 |
