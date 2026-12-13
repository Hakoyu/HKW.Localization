using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using HKW.Localization.Avalonia;
using HKW.Localization.Avalonia.Extensions;
using HKW.Localization.Formatting;
using HKW.Localization.Providers;

namespace HKW.Localization.Tests;

[TestClass]
public class LocalizationRuntimeTests
{
    [TestMethod]
    public void GeneratedStrongTypes_CreateWithCustomManager_AndHotSwitch_ShouldWorkAndDisposeCleanly()
    {
        var manager = new LocalizationManager();
        manager.RegisterEmbeddedJsonResources(typeof(TestLang).Assembly, scope: TestLang.ScopeName);

        using var lang = TestLang.Create(manager);
        var propertyChangedCount = 0;
        lang.PropertyChanged += (_, _) => propertyChangedCount++;

        manager.SetCulture("zh-Hans", forceReload: true);
        Assert.AreEqual("保存", lang.Common_Save);
        Assert.AreEqual("已发现 12 个项目", lang.Format_Common_FoundItems(12));
        Assert.AreEqual("成功 3 / 失败 1", lang.Format_Common_Summary(3, 1));
        Assert.AreEqual("无文件", lang.Format_Common_FilePlural(0));
        Assert.AreEqual("1 个文件", lang.Format_Common_FilePlural(1));
        Assert.AreEqual("5 个文件", lang.Format_Common_FilePlural(5));

        manager.SetCulture("en-US");
        Assert.AreEqual("Save", lang.Common_Save);
        Assert.AreEqual("Found 12 items", lang.Format_Common_FoundItems(12));
        Assert.AreEqual("No files", lang.Format_Common_FilePlural(0));
        Assert.AreEqual("1 file", lang.Format_Common_FilePlural(1));
        Assert.AreEqual("5 files", lang.Format_Common_FilePlural(5));

        manager.SetCulture("ja-JP");
        Assert.AreEqual("キャンセル", lang.Common_Cancel);
        Assert.AreEqual("12 件見つかりました", lang.Format_Common_FoundItems(12));
        Assert.AreEqual("ファイルなし", lang.Format_Common_FilePlural(0));
        Assert.AreEqual("5 件のファイル", lang.Format_Common_FilePlural(5));

        Assert.AreEqual(3, propertyChangedCount);

        // 释放后再次切换文化不应继续收到 PropertyChanged 通知
        lang.Dispose();
        manager.SetCulture("en-US");
        Assert.AreEqual(3, propertyChangedCount);
    }

    [TestMethod]
    public void SetCulture_WhenCultureUnchanged_ShouldShortCircuitUnlessForceReload()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("ShortCircuit").AddLanguage(
            new LanguageMetadata("en-US", "English"),
            new Dictionary<string, string> { ["Hello"] = "Hello" }
        );
        manager.RegisterProvider(provider);

        var changeCount = 0;
        manager.CultureChanged += (_, _) => changeCount++;

        manager.SetCulture("en-US");
        manager.SetCulture("en-US");
        Assert.AreEqual(1, changeCount);

        manager.SetCulture("en-US", forceReload: true);
        Assert.AreEqual(2, changeCount);
    }

    [TestMethod]
    public void ScopeIsolation_AndPriorityOverlay_AndUnregister_AndFallbackChain_ShouldWork()
    {
        var manager = new LocalizationManager { DefaultFallbackCulture = "zh-Hans" };

        var baseProvider = new MemoryLocalizationProvider("ModuleA", priority: 0)
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string>
                {
                    ["Title"] = "默认标题",
                    ["OnlyInBase"] = "仅主语言",
                }
            )
            .AddLanguage(
                new LanguageMetadata("en-US", "English"),
                new Dictionary<string, string> { ["Title"] = "English Title" }
            );

        var overrideProvider = new MemoryLocalizationProvider("ModuleA", priority: 100).AddLanguage(
            new LanguageMetadata("en-US", "English", isExternal: true),
            new Dictionary<string, string> { ["Title"] = "User Custom Title" }
        );

        var moduleB = new MemoryLocalizationProvider("ModuleB", priority: 0).AddLanguage(
            new LanguageMetadata("en-US", "English"),
            new Dictionary<string, string> { ["Title"] = "Module B Title" }
        );

        manager.RegisterProvider(baseProvider);
        manager.RegisterProvider(overrideProvider);
        manager.RegisterProvider(moduleB);

        var scopeA = manager.GetScope("ModuleA");
        var scopeB = manager.GetScope("ModuleB");

        // 模拟英国英语区域回退到 en-US, 再回退到 zh-Hans
        manager.SetCulture("en-GB");
        Assert.AreEqual("User Custom Title", scopeA.Get("Title", "fallback"));
        Assert.AreEqual("仅主语言", scopeA.Get("OnlyInBase", "fallback"));
        Assert.AreEqual("Module B Title", scopeB.Get("Title", "fallback"));

        // 注销高优先级覆盖源后, 应回落至内置译文并触发通知
        var unregisterNotified = false;
        scopeA.CultureChanged += (_, _) => unregisterNotified = true;
        Assert.IsTrue(manager.UnregisterProvider(overrideProvider));
        Assert.IsFalse(manager.UnregisterProvider(overrideProvider));
        Assert.IsTrue(unregisterNotified);
        Assert.AreEqual("English Title", scopeA.Get("Title", "fallback"));

        // 模拟缺失键上报并回退 fallback
        var missingTriggered = false;
        manager.MissingKeyDetected += (_, e) =>
        {
            if (e.Key == "NonExistent")
                missingTriggered = true;
        };
        Assert.AreEqual("default-text", scopeA.Get("NonExistent", "default-text"));
        Assert.IsTrue(missingTriggered);
    }

    [TestMethod]
    public void MultiLevelParentCulture_AndCycleProtection_ShouldResolveSafely()
    {
        var manager = new LocalizationManager { DefaultFallbackCulture = "en-US" };
        var provider = new MemoryLocalizationProvider("ParentScope")
            .AddLanguage(
                new LanguageMetadata("lang-c", "Lang C", parentCulture: "lang-a"),
                new Dictionary<string, string> { ["FromC"] = "ValueC" }
            )
            .AddLanguage(
                new LanguageMetadata("lang-b", "Lang B", parentCulture: "lang-c"),
                new Dictionary<string, string> { ["FromB"] = "ValueB" }
            )
            .AddLanguage(
                new LanguageMetadata("lang-a", "Lang A", parentCulture: "lang-b"),
                new Dictionary<string, string> { ["FromA"] = "ValueA" }
            );
        manager.RegisterProvider(provider);

        manager.SetCulture("lang-a");
        var scope = manager.GetScope("ParentScope");
        Assert.AreEqual("ValueA", scope.Get("FromA", "fb"));
        Assert.AreEqual("ValueB", scope.Get("FromB", "fb"));
        Assert.AreEqual("ValueC", scope.Get("FromC", "fb"));
    }

    [TestMethod]
    public void ResolveCultureCode_Auto_ShouldMatchBestAvailableLanguage()
    {
        var manager = new LocalizationManager { DefaultFallbackCulture = "zh-Hans" };
        var p = new MemoryLocalizationProvider("AutoScope")
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string>()
            )
            .AddLanguage(new LanguageMetadata("en-US", "English"), new Dictionary<string, string>())
            .AddLanguage(new LanguageMetadata("ja-JP", "日本語"), new Dictionary<string, string>());
        manager.RegisterProvider(p);

        Assert.AreEqual(
            "zh-Hans",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("zh-CN"))
        );
        Assert.AreEqual(
            "zh-Hans",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("zh-TW"))
        );
        Assert.AreEqual(
            "ja-JP",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("ja-JP"))
        );
        Assert.AreEqual(
            "en-US",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("en-GB"))
        );
        Assert.AreEqual(
            "zh-Hans",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("fr-FR"))
        );
    }

    [TestMethod]
    public void ObservableSubscription_AndObserveFormat_ShouldPushUpdatesAndUnsubscribeCleanly()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("ObsScope")
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string> { ["Greeting"] = "你好 {0}" }
            )
            .AddLanguage(
                new LanguageMetadata("en-US", "English"),
                new Dictionary<string, string> { ["Greeting"] = "Hello {0}" }
            );
        manager.RegisterProvider(provider);
        var scope = manager.GetScope("ObsScope");

        var observed = new List<string>();
        var sub = scope
            .ObserveFormat("Greeting", "Fallback {0}", "HKW")
            .Subscribe(new SimpleObserver<string>(observed.Add));

        manager.SetCulture("en-US");
        sub.Dispose();
        manager.SetCulture("zh-Hans");

        Assert.HasCount(2, observed);
        Assert.AreEqual("你好 HKW", observed[0]);
        Assert.AreEqual("Hello HKW", observed[1]);
    }

    [TestMethod]
    public void FileSystemProvider_HotReloadDebounce_CacheAndErrorReporting_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var enPath = Path.Combine(tempDir, "en-US.json");
            var brokenPath = Path.Combine(tempDir, "broken.json");
            File.WriteAllText(
                enPath,
                """
                {
                  "$meta": { "code": "en-US", "nativeName": "English External" },
                  "Greeting": "Hello v1"
                }
                """
            );
            File.WriteAllText(brokenPath, """{ "BadLeaf": 123 }""");

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var reloadSignal = new ManualResetEventSlim(false);
            using var fsProvider = new FileSystemJsonLocalizationProvider(
                tempDir,
                "ExtScope",
                priority: 100,
                enableHotReload: true,
                onExternalChanged: () =>
                {
                    manager.GetScope("ExtScope").Reload();
                    reloadSignal.Set();
                },
                debounceMilliseconds: 80
            );
            manager.RegisterProvider(fsProvider);
            var scope = manager.GetScope("ExtScope");

            manager.SetCulture("en-US");
            Assert.AreEqual("Hello v1", scope.Get("Greeting", "Fallback"));
            Assert.IsTrue(
                errors.Any(e =>
                    e.Source.EndsWith("broken.json", StringComparison.OrdinalIgnoreCase)
                ),
                "Expected ErrorOccurred for malformed external JSON."
            );

            // 连续两次快速写入以测试尾沿防抖会读取最后一次写入的内容
            File.WriteAllText(
                enPath,
                """
                {
                  "$meta": { "code": "en-US", "nativeName": "English External" },
                  "Greeting": "Hello v2"
                }
                """
            );
            File.WriteAllText(
                enPath,
                """
                {
                  "$meta": { "code": "en-US", "nativeName": "English External" },
                  "Greeting": "Hello v3"
                }
                """
            );

            Assert.IsTrue(
                reloadSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected trailing-edge hot reload to fire."
            );
            Assert.AreEqual("Hello v3", scope.Get("Greeting", "Fallback"));

            var langs = manager.GetAvailableLanguages();
            Assert.IsTrue(langs.Any(l => l.CultureCode == "en-US" && l.IsExternal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void DefaultTextFormatter_PluralVariants_HashPlaceholder_UnsignedAndErrors_ShouldWork()
    {
        var formatter = DefaultTextFormatter.Instance;
        var en = CultureInfo.GetCultureInfo("en-US");

        // 大小写和空格变体 + # 占位符 + 无符号类型
        const string template = "{0,Plural,=0{none} one{1 item} other{# items}}";
        Assert.AreEqual("none", formatter.Format(template, en, [0u]));
        Assert.AreEqual("1 item", formatter.Format(template, en, [(ushort)1]));
        Assert.AreEqual("42 items", formatter.Format(template, en, [42UL]));

        // 转义双大括号 (支持外层与复数分支内的 {{...}} 转义)
        const string escapedTemplate = "{{literal}} {0, plural, one{{{1}}} other{{0}}}";
        Assert.AreEqual("{literal} {1}", formatter.Format(escapedTemplate, en, [1]));
        Assert.AreEqual("{literal} 5", formatter.Format(escapedTemplate, en, [5]));

        // 非法模板触发错误上报并安全回退原文
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("FmtScope").AddLanguage(
            new LanguageMetadata("en-US", "English"),
            new Dictionary<string, string> { ["Broken"] = "Unclosed {0" }
        );
        manager.RegisterProvider(provider);
        manager.SetCulture("en-US");

        LocalizationErrorEventArgs? capturedError = null;
        manager.ErrorOccurred += (_, e) => capturedError = e;

        var result = manager.GetScope("FmtScope").Format("Broken", "fb", 123);
        Assert.AreEqual("Unclosed {0", result);
        Assert.IsNotNull(capturedError);
    }

    [TestMethod]
    public void DefaultTextFormatter_EscapedBracesLiteralHashAndClrdRules_ShouldWork()
    {
        var formatter = DefaultTextFormatter.Instance;
        Assert.AreEqual(
            "{1}",
            formatter.Format(
                "{0, plural, one{{{{0}}}} other{other}}",
                CultureInfo.GetCultureInfo("en-US"),
                [1]
            )
        );
        Assert.AreEqual(
            "C# count: 3",
            formatter.Format(
                "{0, plural, other{C\\# count: #}}",
                CultureInfo.GetCultureInfo("en-US"),
                [3]
            )
        );
        Assert.AreEqual(
            "zero",
            formatter.Format(
                "{0, plural, zero{zero} one{one} few{few} many{many} other{other}}",
                CultureInfo.GetCultureInfo("ar-SA"),
                [0]
            )
        );
        Assert.AreEqual(
            "few",
            formatter.Format(
                "{0, plural, one{one} few{few} many{many} other{other}}",
                CultureInfo.GetCultureInfo("ru-RU"),
                [22]
            )
        );
        Assert.AreEqual(
            "one",
            formatter.Format(
                "{0, plural, one{one} other{other}}",
                CultureInfo.GetCultureInfo("fr-FR"),
                [0]
            )
        );
        Assert.AreEqual(
            "{literal}",
            formatter.Format("{{literal}}", CultureInfo.InvariantCulture, [])
        );
    }

    [TestMethod]
    public void RegisterProvider_ShouldNotifyByDefaultAndAllowSilentRegistration()
    {
        var manager = new LocalizationManager();
        var scope = manager.GetScope("RegisterScope");
        var notifications = 0;
        scope.CultureChanged += (_, _) => notifications++;

        manager.RegisterProvider(
            new MemoryLocalizationProvider("RegisterScope").AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string> { ["Key"] = "first" }
            )
        );
        manager.RegisterProvider(
            new MemoryLocalizationProvider("RegisterScope").AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string> { ["OnlySecond"] = "second" }
            ),
            notify: false
        );

        Assert.AreEqual(1, notifications);
        Assert.AreEqual("second", scope.Get("OnlySecond", "fallback"));
    }

    [TestMethod]
    public void ResolveCultureCode_Auto_ShouldMatchAvailableLanguageFromSameFamily()
    {
        var manager = new LocalizationManager { DefaultFallbackCulture = "zh-Hans" };
        manager.RegisterProvider(
            new MemoryLocalizationProvider("FamilyScope")
                .AddLanguage(
                    new LanguageMetadata("fr-FR", "Français"),
                    new Dictionary<string, string>()
                )
                .AddLanguage(
                    new LanguageMetadata("de-DE", "Deutsch"),
                    new Dictionary<string, string>()
                )
        );

        Assert.AreEqual(
            "fr-FR",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("fr-CA"))
        );
        Assert.AreEqual(
            "de-DE",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("de-AT"))
        );
    }

    [TestMethod]
    public async Task ConcurrentSetCultureAndReads_ShouldRemainConsistent()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("ConcScope")
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string> { ["Lang"] = "zh-Hans" }
            )
            .AddLanguage(
                new LanguageMetadata("en-US", "English"),
                new Dictionary<string, string> { ["Lang"] = "en-US" }
            )
            .AddLanguage(
                new LanguageMetadata("ja-JP", "日本語"),
                new Dictionary<string, string> { ["Lang"] = "ja-JP" }
            );
        manager.RegisterProvider(provider);
        var scope = manager.GetScope("ConcScope");

        var cultures = new[] { "zh-Hans", "en-US", "ja-JP" };
        var writerTasks = Enumerable
            .Range(0, 4)
            .Select(worker =>
                Task.Run(() =>
                {
                    for (var i = 0; i < 60; i++)
                        manager.SetCulture(cultures[(worker + i) % cultures.Length]);
                })
            )
            .ToArray();

        var readerTasks = Enumerable
            .Range(0, 4)
            .Select(_ =>
                Task.Run(() =>
                {
                    for (var i = 0; i < 200; i++)
                    {
                        var val = scope.Get("Lang", "fallback");
                        Assert.IsTrue(
                            val == "zh-Hans" || val == "en-US" || val == "ja-JP",
                            $"Unexpected value '{val}'."
                        );
                    }
                })
            )
            .ToArray();

        await Task.WhenAll(writerTasks.Concat(readerTasks));

        // 并发结束后, Scope 快照必须与 Manager 最终 CurrentCultureCode 完全一致
        Assert.AreEqual(manager.CurrentCultureCode, scope.CurrentCultureCode);
        Assert.AreEqual(manager.CurrentCultureCode, scope.Get("Lang", "fallback"));
    }

    [TestMethod]
    public void AvaloniaTrExtension_ShouldSupportEnumAndStringAndCustomFormatterAndUnsetValue()
    {
        var customManager = new LocalizationManager { Formatter = new UppercaseTextFormatter() };
        customManager.RegisterEmbeddedJsonResources(
            typeof(TestLang).Assembly,
            scope: TestLang.ScopeName
        );
        customManager.SetCulture("en-US");

        // 1. 强类型枚举直接传入通用 TrExtension (自动通过 ModuleInitializer 注册表解析 Scope 与 Fallback)
        Assert.IsTrue(
            LocalizationKeyRegistry.TryResolve(
                TestLangKey.Common_Save,
                out var resolvedScope,
                out var resolvedKey,
                out var resolvedFallback
            )
        );
        Assert.AreEqual(TestLang.ScopeName, resolvedScope);
        Assert.AreEqual("Common.Save", resolvedKey);
        Assert.AreEqual("保存", resolvedFallback);

        var enumTr = new TrExtension(TestLangKey.Common_FoundItems)
        {
            Manager = customManager,
            Arg0 = new Binding("Count"),
        };
        var enumMultiObj = enumTr.ProvideValue(null!);
        Assert.IsInstanceOfType<MultiBinding>(enumMultiObj);
        var enumMulti = (MultiBinding)enumMultiObj;
        Assert.HasCount(2, enumMulti.Bindings);
        Assert.IsNotNull(enumMulti.Converter);

        // 验证使用 customManager.Formatter 且过滤 AvaloniaProperty.UnsetValue 与 BindingNotification
        var formatted = enumMulti.Converter.Convert(
            ["Found {0} items", 7],
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );
        Assert.AreEqual("FOUND 7 ITEMS", formatted);

        var sanitized = enumMulti.Converter.Convert(
            ["Found {0} items", AvaloniaProperty.UnsetValue],
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );
        Assert.AreEqual("FOUND  ITEMS", sanitized);

        var notificationValue = enumMulti.Converter.Convert(
            [
                "Found {0} items",
                new BindingNotification(
                    new InvalidOperationException("err"),
                    BindingErrorType.Error
                ),
            ],
            typeof(string),
            null,
            CultureInfo.InvariantCulture
        );
        Assert.AreEqual("FOUND  ITEMS", notificationValue);

        // 2. TypedTrExtension 仍然正常工作
        var typedTr = new TestTrExtension(TestLangKey.Common_Save);
        Assert.IsInstanceOfType<BindingBase>(typedTr.ProvideValue(null!));
    }

    [TestMethod]
    public void AvaloniaLocalizationBehavior_AutoFlowDirection_ShouldApplyInitialAndAvoidDetachedLeak()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("RtlScope")
            .AddLanguage(
                new LanguageMetadata("en-US", "English", isRightToLeft: false),
                new Dictionary<string, string>()
            )
            .AddLanguage(
                new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                new Dictionary<string, string>()
            );
        manager.RegisterProvider(provider);
        manager.SetCulture("ar-SA");

        var control = new Border();
        LocalizationBehavior.SetManager(control, manager);
        LocalizationBehavior.SetAutoFlowDirection(control, true);

        // 设置属性时应立即同步当前语言的 FlowDirection
        Assert.AreEqual(FlowDirection.RightToLeft, control.FlowDirection);

        // 未附着到视觉树时不强订阅 manager.CultureChanged, 避免永久内存泄漏
        manager.SetCulture("en-US");
        Assert.AreEqual(FlowDirection.RightToLeft, control.FlowDirection);

        // 关闭后再打开可重新同步最新方向
        LocalizationBehavior.SetAutoFlowDirection(control, false);
        LocalizationBehavior.SetAutoFlowDirection(control, true);
        Assert.AreEqual(FlowDirection.LeftToRight, control.FlowDirection);
    }

    private sealed class UppercaseTextFormatter : ITextFormatter
    {
        public string Format(string template, CultureInfo culture, object?[] args) =>
            string.Format(culture, template, args).ToUpperInvariant();
    }

    private sealed class SimpleObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void OnNext(T value) => onNext(value);
    }
}
