# HKW.Localization

面向 .NET 的**强类型、零反射、支持 AOT 与运行时热切换**的模块化本地化框架。

## 包组成

| NuGet 包 | 支持框架 | 说明 |
| --- | --- | --- |
| `HKW.Localization` | `net10.0` / `net8.0` / `netstandard2.0` | 核心运行时 + 内嵌 Roslyn 源生成器（零第三方运行时依赖，零 UI 依赖） |
| `HKW.Localization.Avalonia` | `net10.0` / `net8.0` | Avalonia 12+ 适配层（传递包含核心包，提供 `{loc:Tr}` 热切换标记扩展与自动 RTL） |

## 核心特性

- **编译期强类型 + 静态体检**：从主语言 JSON 自动生成强类型属性、`Format_*` 方法与 Key 枚举，并在编译期检查附属语言缺键、孤儿键与占位符不一致（`HKWLOC0001~0010`）。
- **多数据源优先级叠加与热重载**：内置程序集内嵌资源、磁盘目录、单文件与内存数据源；支持高优先级外部语言包覆盖内置译文，以及带防抖与坏文件回退的 `FileSystemWatcher` 实时热重载。
- **可插拔非 JSON 解析器**：实现 `ILanguagePackParser`（搭配 `LanguagePackFlattener`）即可让 TOML、YAML、INI 等任意格式直接复用目录/单文件热重载与流导入。
- **智能回退链与轻量复数模板**：内置繁简互退及常见语言区域映射（支持 `$meta.parent` 自定义），支持标准 `{0}` 格式化与 CLDR 复数语法 `{0, plural, =0{...} one{...} other{# ...}}`。

---

## 快速上手

### 1. 配置语言文件

在 `.csproj` 中指定语言文件目录（自动加入 `AdditionalFiles` 与 `EmbeddedResource`）：

```xml
<PropertyGroup>
  <HkwLocalizationDirectory>Lang</HkwLocalizationDirectory>
  <!-- 如仅需编译期生成代码、运行时从外部加载，可关闭自动嵌入: -->
  <!-- <HkwLocalizationAutoEmbed>false</HkwLocalizationAutoEmbed> -->
</PropertyGroup>
```

### 2. 编写主语言 JSON (`Lang/zh-Hans.json`)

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

### 4. 初始化与使用

```csharp
// 1. 注册内置语言包与外部热重载目录 (priority 越大优先级越高)
LocalizationManager.Default.RegisterEmbeddedJsonResources(
    typeof(AppLang).Assembly,
    scope: "MyApp",
    resourcePrefix: ".Lang."
);
LocalizationManager.Default.RegisterDirectory(
    scope: "MyApp",
    directoryPath: Path.Combine(appData, "lang"),
    priority: 100,
    enableHotReload: true
);

// 2. 切换语言 ("Auto" 可自动匹配系统 UI 语言)
LocalizationManager.Default.SetCulture("en-US");

// 3. 强类型读取与格式化
string saveText = AppLang.Instance.Common_Save;
string foundText = AppLang.Format_Common_FoundItems(12);
```

### 5. 自定义非 JSON 解析器（TOML / YAML / INI 等）

编译期用 JSON 生成强类型代码后，运行时可通过 `ILanguagePackParser` 接入任意外部格式：

```csharp
using HKW.Localization;
using HKW.Localization.Parsing;

public sealed class TomlLanguagePackParser : ILanguagePackParser
{
    public IReadOnlyList<string> FileExtensions { get; } = [".toml"];

    public LanguagePack Parse(
        string content,
        string fallbackCultureCode,
        bool isExternal,
        Action<string>? metadataWarningReporter = null
    )
    {
        var model = ParseTomlToDictionary(content); // 如 Tomlyn / YamlDotNet 反序列化结果
        return LanguagePackFlattener.FromNestedObject(
            model,
            fallbackCultureCode,
            isExternal,
            metadataWarningReporter
        );
    }
}

var tomlParser = new TomlLanguagePackParser();

// 支持目录热重载、单文件挂载 (RegisterFile)、内嵌资源 (RegisterEmbeddedResources) 及 MemoryLocalizationProvider.LoadFromStream/Text/File
LocalizationManager.Default.RegisterDirectory("MyApp", langDir, tomlParser, enableHotReload: true);
LocalizationManager.Default.RegisterFile("MyApp", customTomlFile, parser: tomlParser, enableHotReload: true);
```

---

## UI 平台扩展包

### Avalonia (`HKW.Localization.Avalonia`)

启动时调用 `AvaloniaLocalizationHost.Initialize()` 注入 UI 线程调度器，随后在 AXAML 中引入统一命名空间 `xmlns:loc="https://github.com/Hakoyu/HKW.Localization"`：

```xml
<!-- 强类型枚举键 (自动推断 Scope 与默认回退原文) -->
<Button Content="{loc:Tr {x:Static lang:AppLangKey.Common_Save}}" />

<!-- 字符串键 + 动态绑定参数 (支持 Arg0..Arg3 快捷槽位与 Args 集合) -->
<TextBlock Text="{loc:Tr Common.FoundItems, Scope=MyApp, Arg0={Binding Count}}" />

<!-- 绑定源生成的 INotifyPropertyChanged 单例 -->
<TextBlock Text="{Binding Source={x:Static lang:AppLang.Instance}, Path=Common_Save}" />

<!-- 自动根据当前语言 $meta.isRtl 切换 FlowDirection -->
<Window xmlns:loc="https://github.com/Hakoyu/HKW.Localization"
        loc:LocalizationBehavior.AutoFlowDirection="True" />
```

---

## 常用进阶提示

- **隔离实例与单元测试**：调用 `using var lang = AppLang.Create(customManager);` 可创建不依赖全局单例的独立代理实例。
- **插件卸载与资源释放**：注销带文件监听的数据源时使用 `UnregisterProvider(provider, dispose: true)`；`netstandard2.0` 或 C# 9 以下项目若仅使用枚举而未访问代理类，请在启动时调用一次 `AppLang.RegisterKeyMapping()`。
- **多模块目录隔离**：同一项目含多个 `[LocalizationClass]` 时，建议按模块分目录存放（如 `Lang/ModuleA/*.json`、`Lang/ModuleB/*.json`），避免互相触发附属语言校验。
- **诊断事件**：可订阅 `LocalizationManager.Default.ErrorOccurred` 与 `MissingKeyDetected` 捕获运行期解析错误或漏翻键。

## MSBuild 属性与编译期诊断码

### MSBuild 配置属性

| MSBuild 属性 | 默认值 | 说明 |
| --- | --- | --- |
| `HkwLocalizationDirectory` | （空） | 语言文件目录（如 `Lang`），自动引入其下 `*.json` |
| `HkwLocalizationAutoInclude` | `true` | 设为 `false` 关闭目录自动引入 |
| `HkwLocalizationAutoEmbed` | `true` | 设为 `false` 仅做编译期校验/生成，不嵌入程序集 |
| `HkwLocalizationPrimaryFile` | （空） | 指定主语言文件（如 `en-US.json`）以启用免写 C# 声明的零代码生成模式 |
| `HkwLocalizationNamespace` | `Localization` | 零代码模式生成类的命名空间 |
| `HkwLocalizationClassName` | `Lang` | 零代码模式生成的代理类名 |
| `HkwLocalizationScope` | 同类名 | 零代码模式绑定的作用域名称 |
| `HkwLocalizationKeyEnumName` | `{ClassName}Key` | 零代码模式生成的强类型 Key 枚举名 |
| `HkwLocalizationValidateSiblings` | `true` | 设为 `false` 关闭同目录附属语言文件一致性校验 |

### 编译期诊断码 (`HKWLOC0001~0010`)

| 诊断码 | 级别 | 说明 |
| --- | --- | --- |
| `HKWLOC0001` | Error | JSON 语法或结构无效（非字符串叶子、空键、重复键等） |
| `HKWLOC0002` | Error | 展平键产生重复 C# 标识符或与保留成员名冲突 |
| `HKWLOC0003` | Error | 附属语言占位符与主语言不一致 |
| `HKWLOC0004` | Warning | 附属语言缺失主语言中定义的键 |
| `HKWLOC0005` | Warning | 附属语言包含主语言中不存在的孤儿键 |
| `HKWLOC0006` | Warning | 未在 `AdditionalFiles` 中找到主语言 JSON 文件 |
| `HKWLOC0007` | Error | `[LocalizationClass]` 目标声明非法或同命名空间枚举名冲突 |
| `HKWLOC0008` | Error | 占位符索引超限 (`[0, 31]`) 或模板/复数语法无效 |
| `HKWLOC0009` | Warning | 主语言 `SourceFile` 匹配到多个文件存在歧义 |
| `HKWLOC0010` | Warning | 占位符索引不连续（如跳过 `{0}` 直接使用 `{1}`） |
