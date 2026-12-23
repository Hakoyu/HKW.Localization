using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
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
        manager.SetCulture("zh-Hans");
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
    public void DefaultTextFormatter_EscapedBracesLiteralHashAndCldrRules_ShouldWork()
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
        manager.SetCulture("zh-Hans");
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

        Border? control = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            control = new Border();
            LocalizationBehavior.SetManager(control, manager);
            LocalizationBehavior.SetAutoFlowDirection(control, true);
        });

        // 设置属性时应立即同步当前语言的 FlowDirection
        Assert.AreEqual(
            FlowDirection.RightToLeft,
            Dispatcher.UIThread.Invoke(() => control!.FlowDirection)
        );

        // 未附着到视觉树时不强订阅 manager.CultureChanged, 避免永久内存泄漏
        manager.SetCulture("en-US");
        Assert.AreEqual(
            FlowDirection.RightToLeft,
            Dispatcher.UIThread.Invoke(() => control!.FlowDirection)
        );

        // 关闭后再打开可重新同步最新方向
        Dispatcher.UIThread.Invoke(() =>
        {
            LocalizationBehavior.SetAutoFlowDirection(control!, false);
            LocalizationBehavior.SetAutoFlowDirection(control!, true);
        });
        Assert.AreEqual(
            FlowDirection.LeftToRight,
            Dispatcher.UIThread.Invoke(() => control!.FlowDirection)
        );
    }

    [TestMethod]
    public void ScopeReload_ShouldNotifyByDefaultAndSupportSilentOverload()
    {
        var manager = new LocalizationManager();
        manager.SetCulture("zh-Hans");
        var provider = new MemoryLocalizationProvider("ReloadScope").AddLanguage(
            new LanguageMetadata("zh-Hans", "简体中文"),
            new Dictionary<string, string> { ["Title"] = "旧标题" }
        );
        manager.RegisterProvider(provider, notify: false);
        var scope = manager.GetScope("ReloadScope");

        var observed = new List<string>();
        using var sub = scope
            .Observe("Title", "fallback")
            .Subscribe(new SimpleObserver<string>(observed.Add));

        provider.AddLanguage(
            new LanguageMetadata("zh-Hans", "简体中文"),
            new Dictionary<string, string> { ["Title"] = "静默标题" }
        );
        scope.Reload(notify: false);
        Assert.AreEqual("静默标题", scope.Get("Title", "fallback"));
        Assert.HasCount(1, observed);

        provider.AddLanguage(
            new LanguageMetadata("zh-Hans", "简体中文"),
            new Dictionary<string, string> { ["Title"] = "新标题" }
        );
        scope.Reload();
        Assert.HasCount(2, observed);
        Assert.AreEqual("新标题", observed[1]);
    }

    [TestMethod]
    public void AvailableLanguages_ShouldPreferHigherProviderPriorityDeterministically()
    {
        var manager = new LocalizationManager();
        var lowPriority = new MemoryLocalizationProvider("ScopeA", priority: 10).AddLanguage(
            new LanguageMetadata("en-US", "Low English", isRightToLeft: false, isExternal: true),
            new Dictionary<string, string> { ["A"] = "1" }
        );
        var highPriority = new MemoryLocalizationProvider("ScopeA", priority: 100).AddLanguage(
            new LanguageMetadata("en-US", "High English", isRightToLeft: true, isExternal: false),
            new Dictionary<string, string> { ["A"] = "2" }
        );
        manager.RegisterProvider(lowPriority);
        manager.RegisterProvider(highPriority);
        manager.SetCulture("en-US");

        var meta = manager.GetAvailableLanguages().Single(l => l.CultureCode == "en-US");
        Assert.AreEqual("High English", meta.NativeName);
        Assert.IsTrue(meta.IsRightToLeft);
        Assert.AreEqual("High English", manager.CurrentLanguageMetadata?.NativeName);
    }

    [TestMethod]
    public void SetCulture_OutOfOrderAsyncDispatch_ShouldDropStaleNotifications()
    {
        var dispatcher = new QueuedLocalizationDispatcher();
        var manager = new LocalizationManager { Dispatcher = dispatcher };
        manager.RegisterProvider(
            new MemoryLocalizationProvider("OrderScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English", isRightToLeft: false),
                    new Dictionary<string, string> { ["Lang"] = "en" }
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string> { ["Lang"] = "ar" }
                )
        );
        dispatcher.DrainFifo();

        var received = new List<CultureChangedEventArgs>();
        manager.CultureChanged += (_, e) => received.Add(e);

        manager.SetCulture("en-US");
        manager.SetCulture("ar-SA");

        // 模拟 UI 线程乱序执行: 先执行后投递的 ar-SA, 再执行先投递的 en-US
        dispatcher.DrainLifo();

        Assert.HasCount(1, received);
        Assert.AreEqual("ar-SA", received[0].NewCultureCode);
        Assert.IsTrue(received[0].Metadata?.IsRightToLeft);
    }

    [TestMethod]
    public void BuildFallbackChain_NeutralEnglishJapaneseAndTraditionalChinese_ShouldResolveConsistently()
    {
        var manager = new LocalizationManager { DefaultFallbackCulture = "zh-Hans" };

        var enChain = manager.BuildFallbackChain("en", includeDefault: true);
        Assert.AreEqual("en", enChain[0]);
        Assert.AreEqual("en-US", enChain[1]);

        var jaChain = manager.BuildFallbackChain("ja", includeDefault: true);
        Assert.AreEqual("ja", jaChain[0]);
        Assert.AreEqual("ja-JP", jaChain[1]);

        var zhHantTwChain = manager.BuildFallbackChain("zh-Hant-TW", includeDefault: true);
        Assert.IsTrue(
            zhHantTwChain.IndexOf("zh-Hant") < zhHantTwChain.IndexOf("zh-Hans")
                && zhHantTwChain.IndexOf("zh-Hans") < zhHantTwChain.IndexOf("zh")
        );
    }

    [TestMethod]
    public void CultureChangedSubscriberException_ShouldReportErrorWithoutBlockingOtherSubscribers()
    {
        var manager = new LocalizationManager();
        var errors = new List<LocalizationErrorEventArgs>();
        manager.ErrorOccurred += (_, e) => errors.Add(e);

        var secondInvoked = false;
        manager.CultureChanged += (_, _) => throw new InvalidOperationException("boom");
        manager.CultureChanged += (_, _) => secondInvoked = true;

        manager.SetCulture("en-US");

        Assert.IsTrue(secondInvoked);
        Assert.IsTrue(errors.Any(e => e.Source == nameof(LocalizationManager.CultureChanged)));
    }

    [TestMethod]
    public void EmbeddedJsonProvider_WithResourcePrefix_ShouldFilterMatchingResourcesOnly()
    {
        var manager = new LocalizationManager();
        var errors = new List<LocalizationErrorEventArgs>();
        manager.ErrorOccurred += (_, e) => errors.Add(e);

        var provider = manager.RegisterEmbeddedJsonResources(
            typeof(TestLang).Assembly,
            scope: "FilteredScope",
            resourcePrefix: ".Lang."
        );
        Assert.IsNotEmpty(provider.DiscoverLanguages());
        Assert.IsEmpty(errors);

        var emptyProvider = new EmbeddedJsonLocalizationProvider(
            typeof(TestLang).Assembly,
            scope: "NonMatchingScope",
            resourcePrefix: ".DoesNotExist."
        );
        Assert.IsEmpty(emptyProvider.DiscoverLanguages());
    }

    [TestMethod]
    public void FileSystemProvider_DisposeDuringInFlightCallback_ShouldWaitAndNotInvokeAfterDispose()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocDisposeTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "en-US.json");
            File.WriteAllText(filePath, """{ "Title": "v1" }""");

            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var callbackCompleted = 0;
            var invokedAfterDispose = 0;
            var disposedFlag = 0;

            var provider = new FileSystemJsonLocalizationProvider(
                tempDir,
                "DisposeScope",
                enableHotReload: true,
                onExternalChanged: () =>
                {
                    if (Volatile.Read(ref disposedFlag) != 0)
                        Interlocked.Increment(ref invokedAfterDispose);
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                    Interlocked.Increment(ref callbackCompleted);
                },
                debounceMilliseconds: 20
            );

            File.WriteAllText(filePath, """{ "Title": "v2" }""");
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            var disposeTask = Task.Run(() =>
            {
                provider.Dispose();
                Volatile.Write(ref disposedFlag, 1);
            });

            Thread.Sleep(50);
            Assert.IsFalse(
                disposeTask.IsCompleted,
                "Dispose should wait for in-flight hot-reload callback."
            );

            release.Set();
            Assert.IsTrue(disposeTask.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(1, Volatile.Read(ref callbackCompleted));
            Assert.AreEqual(0, Volatile.Read(ref invokedAfterDispose));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void HotReload_WhenMetadataChanges_ShouldNotifyManagerCultureChanged()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocMetaTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "ar-SA.json");
            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": false },
                  "Greeting": "مرحبا"
                }
                """
            );

            var manager = new LocalizationManager();
            using var provider = manager.RegisterDirectory(
                "MetaScope",
                tempDir,
                priority: 100,
                enableHotReload: true
            );
            manager.SetCulture("ar-SA");
            Assert.IsFalse(manager.CurrentLanguageMetadata?.IsRightToLeft ?? true);

            using var managerNotified = new ManualResetEventSlim(false);
            CultureChangedEventArgs? capturedArgs = null;
            manager.CultureChanged += (_, e) =>
            {
                capturedArgs = e;
                managerNotified.Set();
            };

            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": true },
                  "Greeting": "مرحبا"
                }
                """
            );

            Assert.IsTrue(
                managerNotified.Wait(TimeSpan.FromSeconds(5)),
                "Expected Manager.CultureChanged when hot-reload modifies $meta.isRtl."
            );
            Assert.IsTrue(capturedArgs?.Metadata?.IsRightToLeft);
            Assert.IsTrue(manager.CurrentLanguageMetadata?.IsRightToLeft);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void DefaultCulture_ShouldBeEnglishAndNormalizeProviderScopes()
    {
        var manager = new LocalizationManager();
        Assert.AreEqual("en", manager.CurrentCultureCode);
        Assert.AreEqual("en", manager.DefaultFallbackCulture);

        var paddedProvider = new PaddedScopeProvider("  TrimmedScope  ", "Hello", "World");
        manager.RegisterProvider(paddedProvider);

        var scope = manager.GetScope("TrimmedScope");
        Assert.AreEqual("World", scope["Hello"]);
        Assert.AreEqual("MissingKey", scope["MissingKey"]);
        CollectionAssert.AreEquivalent(new[] { "Hello" }, scope.GetAllKeys().ToArray());

        Assert.IsTrue(manager.UnregisterProvider(paddedProvider));
        Assert.IsEmpty(scope.GetAllKeys());
    }

    [TestMethod]
    public void FallbackChainAndMetadata_ShouldResolveSameLanguageFamily()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider("FamilyFallback")
                .AddLanguage(
                    new LanguageMetadata("fr-FR", "Français"),
                    new Dictionary<string, string> { ["Hello"] = "Bonjour" }
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string> { ["Hello"] = "مرحبا" }
                )
        );
        var scope = manager.GetScope("FamilyFallback");

        manager.SetCulture("fr-CA");
        Assert.AreEqual("Bonjour", scope.Get("Hello", "fallback"));
        Assert.AreEqual("fr-FR", manager.CurrentLanguageMetadata?.CultureCode);

        manager.SetCulture("ar-EG");
        Assert.AreEqual("مرحبا", scope.Get("Hello", "fallback"));
        Assert.AreEqual("ar-SA", manager.CurrentLanguageMetadata?.CultureCode);
        Assert.IsTrue(manager.CurrentLanguageMetadata?.IsRightToLeft);
    }

    [TestMethod]
    public async Task ConcurrentSetCultureAndReloadAllScopes_ShouldKeepMetadataAlignedWithCulture()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider("MetaConc")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English", isRightToLeft: false),
                    new Dictionary<string, string> { ["Lang"] = "en-US" }
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string> { ["Lang"] = "ar-SA" }
                )
        );

        var cultures = new[] { "en-US", "ar-SA" };
        var tasks = Enumerable
            .Range(0, 4)
            .Select(worker =>
                Task.Run(() =>
                {
                    for (var i = 0; i < 40; i++)
                    {
                        if (i % 5 == 0)
                            manager.ReloadAllScopes();
                        else
                            manager.SetCulture(cultures[(worker + i) % cultures.Length]);
                    }
                })
            )
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.AreEqual(manager.CurrentCultureCode, manager.CurrentLanguageMetadata?.CultureCode);
        Assert.AreEqual(
            string.Equals(manager.CurrentCultureCode, "ar-SA", StringComparison.OrdinalIgnoreCase),
            manager.CurrentLanguageMetadata?.IsRightToLeft
        );
    }

    [TestMethod]
    public void DefaultTextFormatter_ExtremeValuesDepthGuardAndCustomFormatterError_ShouldHandleSafely()
    {
        var formatter = DefaultTextFormatter.Instance;
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        const string ruPlural = "{0, plural, one{one} few{few} many{many} other{other}}";

        Assert.AreEqual("other", formatter.Format(ruPlural, ru, [double.NaN]));
        Assert.AreEqual("other", formatter.Format(ruPlural, ru, [double.PositiveInfinity]));
        Assert.AreEqual("other", formatter.Format(ruPlural, ru, [1e25]));
        Assert.AreEqual("other", formatter.Format(ruPlural, ru, [null]));
        Assert.AreEqual(
            "prefix 5, 1 item",
            formatter.Format(
                "prefix {0}, {1, plural, one{1 item} other{# items}}",
                CultureInfo.GetCultureInfo("en-US"),
                [5, 1]
            )
        );

        // 超深嵌套复数应触发格式错误并安全回退原文而不栈溢出
        var deep = "{0}";
        for (var i = 0; i < 12; i++)
            deep = "{0, plural, other{" + deep + "}}";
        Assert.IsFalse(
            formatter.TryFormat(
                deep,
                CultureInfo.InvariantCulture,
                [1],
                out var fallback,
                out var err
            )
        );
        Assert.AreEqual(deep, fallback);
        Assert.IsNotNull(err);

        // 自定义 ITextFormatter 抛出 FormatException 时应上报 ErrorOccurred 并回退原文
        var manager = new LocalizationManager { Formatter = new ThrowingFormatTextFormatter() };
        manager.RegisterProvider(
            new MemoryLocalizationProvider("CustomFmtScope").AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Msg"] = "Raw {0}" }
            )
        );
        LocalizationErrorEventArgs? capturedError = null;
        manager.ErrorOccurred += (_, e) => capturedError = e;

        var formatted = manager.GetScope("CustomFmtScope").Format("Msg", "fb", 1);
        Assert.AreEqual("Raw {0}", formatted);
        Assert.IsNotNull(capturedError);
    }

    [TestMethod]
    public void FileSystemProvider_ReentrantDisposeAndAtomicRenameHotReload_ShouldWorkWithoutDeadlock()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocReentrant_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var targetFile = Path.Combine(tempDir, "en.json");
            File.WriteAllText(targetFile, """{ "Title": "v1" }""");

            using var disposedSignal = new ManualResetEventSlim(false);
            FileSystemJsonLocalizationProvider? provider = null;
            provider = new FileSystemJsonLocalizationProvider(
                tempDir,
                "ReentrantScope",
                enableHotReload: true,
                onExternalChanged: () =>
                {
                    provider!.Dispose();
                    disposedSignal.Set();
                },
                debounceMilliseconds: 20
            );

            // 模拟编辑器写临时文件后原子重命名为 .json
            var tempFile = Path.Combine(tempDir, "en.json.tmp");
            File.WriteAllText(tempFile, """{ "Title": "v2" }""");
            File.Move(tempFile, targetFile, overwrite: true);

            Assert.IsTrue(
                disposedSignal.Wait(TimeSpan.FromSeconds(5)),
                "Expected reentrant Dispose inside hot-reload callback to complete without deadlock."
            );
            Assert.IsFalse(provider.IsWatching);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void MemoryProviderRemoveClear_AndKeyRegistryUnregister_ShouldWork()
    {
        var provider = new MemoryLocalizationProvider("MemOps")
            .AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["A"] = "1" }
            )
            .AddLanguage(
                new LanguageMetadata("ja-JP", "日本語"),
                new Dictionary<string, string> { ["A"] = "2" }
            );

        Assert.IsTrue(provider.RemoveLanguage("ja-JP"));
        Assert.IsFalse(provider.RemoveLanguage("ja-JP"));
        Assert.HasCount(1, provider.DiscoverLanguages());

        provider.Clear();
        Assert.IsEmpty(provider.DiscoverLanguages());

        LocalizationKeyRegistry.RegisterEnum<TempRegistryKey>(
            "TempScope",
            k => k.ToString(),
            k => "fallback"
        );
        Assert.IsTrue(
            LocalizationKeyRegistry.TryResolve(TempRegistryKey.Sample, out _, out _, out _)
        );
        Assert.IsTrue(LocalizationKeyRegistry.UnregisterEnum<TempRegistryKey>());
        Assert.IsFalse(LocalizationKeyRegistry.UnregisterEnum<TempRegistryKey>());
        Assert.IsFalse(
            LocalizationKeyRegistry.TryResolve(TempRegistryKey.Sample, out _, out _, out _)
        );
    }

    [TestMethod]
    public void SetCulture_ForceReload_ShouldRefreshModifiedDiskMetadataImmediately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocForceMeta_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "ar-SA.json");
            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": false },
                  "Title": "v1"
                }
                """
            );

            var manager = new LocalizationManager();
            using var provider = manager.RegisterDirectory(
                "ForceMetaScope",
                tempDir,
                priority: 100,
                enableHotReload: false
            );
            manager.SetCulture("ar-SA");
            Assert.IsFalse(manager.CurrentLanguageMetadata?.IsRightToLeft ?? true);

            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": true },
                  "Title": "v2"
                }
                """
            );

            CultureChangedEventArgs? captured = null;
            manager.CultureChanged += (_, e) => captured = e;
            manager.SetCulture("ar-SA", forceReload: true);

            Assert.IsTrue(captured?.Metadata?.IsRightToLeft);
            Assert.IsTrue(manager.CurrentLanguageMetadata?.IsRightToLeft);
            Assert.AreEqual("v2", manager.GetScope("ForceMetaScope").Get("Title", "fb"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void AsyncDispatch_ManagerMetadataChangeInScopeB_ShouldNotDropQueuedScopeAReload()
    {
        var dispatcher = new QueuedLocalizationDispatcher();
        var manager = new LocalizationManager { Dispatcher = dispatcher };
        var providerA = new MemoryLocalizationProvider("ScopeA").AddLanguage(
            new LanguageMetadata("en", "English"),
            new Dictionary<string, string> { ["Key"] = "v1" }
        );
        manager.RegisterProvider(providerA, notify: false);
        dispatcher.DrainFifo();

        var scopeA = manager.GetScope("ScopeA");
        var scopeANotifications = 0;
        var managerNotifications = 0;
        scopeA.CultureChanged += (_, _) => scopeANotifications++;
        manager.CultureChanged += (_, _) => managerNotifications++;

        providerA.AddLanguage(
            new LanguageMetadata("en", "English"),
            new Dictionary<string, string> { ["Key"] = "v2" }
        );
        // 1. ScopeA 排队发送重载通知 (不改变当前语言元信息)
        scopeA.Reload();

        // 2. 在 UI 线程消费队列前, ScopeB 注册更高优先级的新元信息触发 Manager.CultureChanged
        var providerB = new MemoryLocalizationProvider("ScopeB", priority: 200).AddLanguage(
            new LanguageMetadata("en", "English Updated", isRightToLeft: true),
            new Dictionary<string, string> { ["Other"] = "x" }
        );
        manager.RegisterProvider(providerB, notify: false);

        // 3. UI 线程顺序消费两个排队回调, ScopeA 的刷新不应被 ScopeB 的 Manager 版本号吞噬
        dispatcher.DrainFifo();

        Assert.AreEqual(1, scopeANotifications);
        Assert.AreEqual(1, managerNotifications);
    }

    [TestMethod]
    public void DefaultFallbackCultureEn_WithOnlyEnUsPack_ShouldFallbackForUnknownCulture()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider("EnDefaultFallbackScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English (US)"),
                    new Dictionary<string, string> { ["Hello"] = "Hello US" }
                )
                .AddLanguage(
                    new LanguageMetadata("zh-Hans", "简体中文"),
                    new Dictionary<string, string> { ["Hello"] = "你好" }
                )
        );
        var scope = manager.GetScope("EnDefaultFallbackScope");

        manager.SetCulture("ko-KR");
        Assert.AreEqual("Hello US", scope.Get("Hello", "fallback"));
        Assert.AreEqual(
            "en-US",
            manager.ResolveCultureCode("Auto", CultureInfo.GetCultureInfo("ko-KR"))
        );
    }

    [TestMethod]
    public void EmptyOrWhitespaceCultureArguments_ShouldThrowArgumentException()
    {
        var manager = new LocalizationManager();

        Assert.ThrowsExactly<ArgumentException>(() => manager.DefaultFallbackCulture = "");
        Assert.ThrowsExactly<ArgumentException>(() => manager.DefaultFallbackCulture = "   ");
        Assert.ThrowsExactly<ArgumentException>(() => manager.DefaultFallbackCulture = null!);
        Assert.ThrowsExactly<ArgumentException>(() => manager.SetCulture(""));
        Assert.ThrowsExactly<ArgumentException>(() => manager.SetCulture("   "));
        Assert.ThrowsExactly<ArgumentException>(() => manager.SetCulture(null!));
        Assert.ThrowsExactly<ArgumentException>(() => manager.ResolveCultureCode(""));
        Assert.ThrowsExactly<ArgumentException>(() => manager.ResolveCultureCode("   "));
        Assert.ThrowsExactly<ArgumentException>(() => manager.ResolveCultureCode(null!));
    }

    [TestMethod]
    public void RegisterProvider_DuplicateInstance_ShouldDeduplicateAndUnregisterCleanly()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("DedupScope").AddLanguage(
            new LanguageMetadata("en", "English"),
            new Dictionary<string, string> { ["Title"] = "Hello" }
        );
        var scope = manager.GetScope("DedupScope");
        var notifications = 0;
        scope.CultureChanged += (_, _) => notifications++;

        manager.RegisterProvider(provider);
        manager.RegisterProvider(provider);

        Assert.AreEqual(1, notifications);
        Assert.AreEqual("Hello", scope.Get("Title", "fb"));

        Assert.IsTrue(manager.UnregisterProvider(provider));
        Assert.IsFalse(manager.UnregisterProvider(provider));
        Assert.AreEqual("fb", scope.Get("Title", "fb"));

        Assert.IsTrue(manager.TryRemoveScope("DedupScope"));
        Assert.IsFalse(manager.TryRemoveScope("DedupScope"));
    }

    [TestMethod]
    public void UnregisteredDirectoryProvider_ShouldNotReloadScopeOnDiskChange()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocUnregDir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "en.json");
            File.WriteAllText(filePath, """{ "Title": "v1" }""");

            var manager = new LocalizationManager();
            using var provider = manager.RegisterDirectory(
                "UnregDirScope",
                tempDir,
                priority: 100,
                enableHotReload: true
            );
            var scope = manager.GetScope("UnregDirScope");
            Assert.IsTrue(manager.UnregisterProvider(provider));

            var reloadNotified = 0;
            using var reloadedSignal = new ManualResetEventSlim(false);
            scope.CultureChanged += (_, _) =>
            {
                Interlocked.Increment(ref reloadNotified);
                reloadedSignal.Set();
            };

            File.WriteAllText(filePath, """{ "Title": "v2" }""");
            Assert.IsFalse(
                reloadedSignal.Wait(TimeSpan.FromMilliseconds(350)),
                "Unregistered directory provider should not trigger scope reload."
            );

            Assert.AreEqual(0, Volatile.Read(ref reloadNotified));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void DefaultTextFormatter_UnbalancedEscapedBracesAndNegativePlural_ShouldHandleSafely()
    {
        var formatter = DefaultTextFormatter.Instance;
        var en = CultureInfo.GetCultureInfo("en-US");

        const string unbalanced = "{0, plural, other{{{unclosed}}";
        Assert.IsFalse(formatter.TryFormat(unbalanced, en, [1], out var fb, out var err));
        Assert.AreEqual(unbalanced, fb);
        Assert.IsNotNull(err);

        Assert.AreEqual(
            "minus one",
            formatter.Format("{0, plural, =-1{minus one} one{one} other{#}}", en, [-1])
        );
    }

    [TestMethod]
    public void GeneratedProxy_ShouldExposeCachedScopeAndBoundScope()
    {
        var manager = new LocalizationManager();
        using var scoped = TestLang.Create(manager);

        Assert.AreSame(TestLang.Instance.BoundScope, TestLang.Scope);
        Assert.AreSame(manager.GetScope(TestLang.ScopeName), scoped.BoundScope);
        Assert.AreNotSame(TestLang.Scope, scoped.BoundScope);
    }

    [TestMethod]
    public void DefaultTextFormatter_StrictPluralValidationNestedEscapesAndEmptyArgs_ShouldBehaveConsistently()
    {
        var formatter = DefaultTextFormatter.Instance;
        var en = CultureInfo.GetCultureInfo("en-US");

        // 缺失 other 分支与非法选择器在严格模式下应失败并回退原文
        const string missingOther = "{0, plural, =0{none} one{1 item}}";
        Assert.IsFalse(formatter.TryFormat(missingOther, en, [5], out var fb1, out var err1));
        Assert.AreEqual(missingOther, fb1);
        Assert.IsNotNull(err1);

        const string badSelector = "{0, plural, bogus{x} other{ok}}";
        Assert.IsFalse(formatter.TryFormat(badSelector, en, [1], out var fb2, out var err2));
        Assert.AreEqual(badSelector, fb2);
        Assert.IsNotNull(err2);

        // 多层嵌套复数 + 内层转义花括号应按深度独立配平
        const string nestedEscaped =
            "{0, plural, other{{1, plural, one{{{{1}}}} other{{{lit}} #}}}}";
        Assert.AreEqual("{1}", formatter.Format(nestedEscaped, en, [2, 1]));
        Assert.AreEqual("{lit} 5", formatter.Format(nestedEscaped, en, [2, 5]));

        // 空参数调用含复数块模板: 合法模板落入 other 分支; 非法模板返回错误
        Assert.AreEqual(
            "fallback",
            formatter.Format("{0, plural, =0{zero} other{fallback}}", en, [])
        );
        Assert.IsFalse(formatter.TryFormat(missingOther, en, [], out _, out var emptyErr));
        Assert.IsNotNull(emptyErr);
    }

    [TestMethod]
    public async Task ConcurrentRegisterUnregisterAndTryRemoveScope_ShouldNeverLoseActiveProvider()
    {
        var manager = new LocalizationManager();
        const string scopeName = "RaceScope";

        using var stop = new CancellationTokenSource();
        var removerTask = Task.Run(() =>
        {
            while (stop.IsCancellationRequested is false)
                manager.TryRemoveScope(scopeName);
        });

        for (var i = 0; i < 200; i++)
        {
            var expected = $"val-{i}";
            var provider = new MemoryLocalizationProvider(scopeName).AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Key"] = expected }
            );
            manager.RegisterProvider(provider, notify: false);

            // 刚注册完毕的作用域绝不能被并发 TryRemoveScope 误删
            Assert.AreEqual(expected, manager.GetScope(scopeName).Get("Key", "missing"));
            Assert.IsTrue(manager.UnregisterProvider(provider));
        }

        stop.Cancel();
        await removerTask;
    }

    [TestMethod]
    public void FileSystemProvider_DuplicateCultureFiles_ShouldLoadDeterministicallyAndReportError()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocDupFs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "a-en.json"),
                """
                {
                  "$meta": { "code": "en-US", "nativeName": "English A" },
                  "Title": "FromA"
                }
                """
            );
            File.WriteAllText(
                Path.Combine(tempDir, "b-en.json"),
                """
                {
                  "$meta": { "code": "en-US", "nativeName": "English B" },
                  "Title": "FromB"
                }
                """
            );

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var provider = manager.RegisterDirectory(
                "DupFsScope",
                tempDir,
                priority: 100,
                enableHotReload: false
            );
            manager.SetCulture("en-US");

            Assert.AreEqual("FromB", manager.GetScope("DupFsScope").Get("Title", "fb"));
            Assert.IsTrue(
                errors.Any(e =>
                    e.Message.Contains(
                        "Duplicate filesystem localization culture 'en-US'",
                        StringComparison.Ordinal
                    )
                )
            );
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void DefaultTextFormatter_SingleQuoteEscapesDuplicateSelectorsAndCldrBoundaries_ShouldWork()
    {
        var formatter = new DefaultTextFormatter();
        var en = CultureInfo.GetCultureInfo("en-US");

        // 复数分支内单引号转义孤立 '{', '}', '' 与 '#' 以及带空格的标准对齐占位符 "{0 ,-4}"
        Assert.AreEqual(
            "prefix { and } and ' and # and 3",
            formatter.Format("{0, plural, other{prefix '{' and '}' and '' and '#' and #}}", en, [3])
        );
        Assert.AreEqual("42  ", formatter.Format("{0, plural, other{{0 ,-4}}}", en, [42]));
        // 缓存二次命中应返回一致结果
        Assert.AreEqual(
            "prefix { and } and ' and # and 7",
            formatter.Format("{0, plural, other{prefix '{' and '}' and '' and '#' and #}}", en, [7])
        );

        // 重复复数选择器与 + 对齐符应失败并回退原文
        const string dupCat = "{0, plural, one{a} one{b} other{c}}";
        Assert.IsFalse(formatter.TryFormat(dupCat, en, [1], out var fb1, out var err1));
        Assert.AreEqual(dupCat, fb1);
        Assert.IsNotNull(err1);

        const string dupNum = "{0, plural, =1{a} =1.0{b} other{c}}";
        Assert.IsFalse(formatter.TryFormat(dupNum, en, [1], out var fb2, out var err2));
        Assert.AreEqual(dupNum, fb2);
        Assert.IsNotNull(err2);

        const string plusAlign = "Val: {0,+10}";
        Assert.IsFalse(formatter.TryFormat(plusAlign, en, [1], out var fb3, out var err3));
        Assert.AreEqual(plusAlign, fb3);
        Assert.IsNotNull(err3);

        // CLDR 完整边界: ar / ru / pl / 负数
        const string arTemplate = "{0, plural, zero{z} one{o} two{t} few{f} many{m} other{x}}";
        var ar = CultureInfo.GetCultureInfo("ar-SA");
        Assert.AreEqual("z", formatter.Format(arTemplate, ar, [0]));
        Assert.AreEqual("o", formatter.Format(arTemplate, ar, [1]));
        Assert.AreEqual("t", formatter.Format(arTemplate, ar, [2]));
        Assert.AreEqual("f", formatter.Format(arTemplate, ar, [3]));
        Assert.AreEqual("f", formatter.Format(arTemplate, ar, [10]));
        Assert.AreEqual("m", formatter.Format(arTemplate, ar, [11]));
        Assert.AreEqual("m", formatter.Format(arTemplate, ar, [99]));
        Assert.AreEqual("x", formatter.Format(arTemplate, ar, [100]));
        Assert.AreEqual("f", formatter.Format(arTemplate, ar, [103]));
        Assert.AreEqual("x", formatter.Format(arTemplate, ar, [1.5]));

        const string ruTemplate = "{0, plural, one{o} few{f} many{m} other{x}}";
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        Assert.AreEqual("o", formatter.Format(ruTemplate, ru, [1]));
        Assert.AreEqual("f", formatter.Format(ruTemplate, ru, [2]));
        Assert.AreEqual("f", formatter.Format(ruTemplate, ru, [4]));
        Assert.AreEqual("m", formatter.Format(ruTemplate, ru, [5]));
        Assert.AreEqual("m", formatter.Format(ruTemplate, ru, [11]));
        Assert.AreEqual("m", formatter.Format(ruTemplate, ru, [12]));
        Assert.AreEqual("o", formatter.Format(ruTemplate, ru, [21]));
        Assert.AreEqual("f", formatter.Format(ruTemplate, ru, [22]));
        Assert.AreEqual("m", formatter.Format(ruTemplate, ru, [25]));
        Assert.AreEqual("m", formatter.Format(ruTemplate, ru, [111]));

        const string plTemplate = "{0, plural, one{o} few{f} many{m} other{x}}";
        var pl = CultureInfo.GetCultureInfo("pl-PL");
        Assert.AreEqual("o", formatter.Format(plTemplate, pl, [1]));
        Assert.AreEqual("f", formatter.Format(plTemplate, pl, [2]));
        Assert.AreEqual("f", formatter.Format(plTemplate, pl, [4]));
        Assert.AreEqual("m", formatter.Format(plTemplate, pl, [5]));
        Assert.AreEqual("m", formatter.Format(plTemplate, pl, [12]));
        Assert.AreEqual("m", formatter.Format(plTemplate, pl, [21]));
        Assert.AreEqual("f", formatter.Format(plTemplate, pl, [22]));
        Assert.AreEqual("f", formatter.Format(plTemplate, pl, [-2]));
    }

    [TestMethod]
    public void UnregisterProvider_WithDisposeTrue_AndWatcherSelfRecovery_ShouldWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocDisposeWatch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "en.json"), """{ "Title": "v1" }""");

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            var provider = manager.RegisterDirectory(
                "DisposeWatchScope",
                tempDir,
                priority: 100,
                enableHotReload: true
            );
            Assert.IsTrue(provider.IsWatching);

            // 模拟 Watcher 发生内部错误, 应上报错误并自动重建恢复监听
            provider.HandleWatcherErrorForTest(new IOException("Simulated buffer overflow"));
            Assert.IsTrue(provider.IsWatching);
            Assert.IsTrue(
                errors.Any(e =>
                    e.Message.Contains("Simulated buffer overflow", StringComparison.Ordinal)
                )
            );

            // 使用 dispose: true 注销后应自动释放底层 Watcher
            Assert.IsTrue(manager.UnregisterProvider(provider, dispose: true));
            Assert.IsFalse(provider.IsWatching);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void InvalidMetadataFieldTypesAndDefaultRegionFallback_ShouldReportWarningAndResolve()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocMetaWarn_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "fr-CA.json"),
                """
                {
                  "$meta": { "code": "fr-CA", "isRtl": "yes" },
                  "Hello": "Bonjour CA"
                }
                """
            );
            File.WriteAllText(
                Path.Combine(tempDir, "fr-FR.json"),
                """
                {
                  "$meta": { "code": "fr-FR", "nativeName": "Français" },
                  "Hello": "Bonjour FR"
                }
                """
            );

            var manager = new LocalizationManager();
            var errors = new List<LocalizationErrorEventArgs>();
            manager.ErrorOccurred += (_, e) => errors.Add(e);

            using var provider = manager.RegisterDirectory(
                "MetaWarnScope",
                tempDir,
                priority: 100,
                enableHotReload: false
            );

            // fr-BE -> fr -> fr-FR 应优先命中 fr-FR 而非按字母序命中的 fr-CA
            manager.SetCulture("fr-BE");
            Assert.AreEqual("Bonjour FR", manager.GetScope("MetaWarnScope").Get("Hello", "fb"));
            Assert.IsTrue(
                errors.Any(e =>
                    e.Message.Contains("Invalid '$meta.isRtl'", StringComparison.Ordinal)
                )
            );
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public async Task ConcurrentSetCultureAndReloadAllScopes_ShouldAlwaysDeliverConsistentScopeArgs()
    {
        var manager = new LocalizationManager();
        var provider = new MemoryLocalizationProvider("ConcurrentCultureScope")
            .AddLanguage(
                new LanguageMetadata("en-US", "English"),
                new Dictionary<string, string> { ["Lang"] = "en-US" }
            )
            .AddLanguage(
                new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                new Dictionary<string, string> { ["Lang"] = "ar-SA" }
            );
        manager.RegisterProvider(provider, notify: false);

        var scope = manager.GetScope("ConcurrentCultureScope");
        var mismatchCount = 0;
        scope.CultureChanged += (_, args) =>
        {
            // 若快照仍与事件处于同一文化, 内容必须匹配; 任意时刻事件不应携带非预期空文化
            if (string.IsNullOrEmpty(args.NewCultureCode))
                Interlocked.Increment(ref mismatchCount);
        };

        var tasks = new List<Task>();
        for (var t = 0; t < 4; t++)
        {
            var localId = t;
            tasks.Add(
                Task.Run(() =>
                {
                    for (var i = 0; i < 60; i++)
                    {
                        if ((localId + i) % 3 == 0)
                            manager.ReloadAllScopes();
                        else
                            manager.SetCulture((localId + i) % 2 == 0 ? "en-US" : "ar-SA");
                    }
                })
            );
        }

        await Task.WhenAll(tasks);
        Assert.AreEqual(0, mismatchCount);

        // 最终稳定后, Scope 快照内容必须与当前文化严格一致
        var finalCode = manager.CurrentCultureCode;
        Assert.AreEqual(finalCode, scope.CurrentCultureCode);
        Assert.AreEqual(finalCode, scope.Get("Lang", "missing"));
    }

    private enum TempRegistryKey
    {
        Sample = 0,
    }

    [TestMethod]
    [DoNotParallelize]
    public void SetCulture_AutoForceReload_ShouldInvalidateCachesBeforeResolving()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocAutoForce_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var manager = new LocalizationManager();
            using var provider = manager.RegisterDirectory(
                "AutoForceScope",
                tempDir,
                enableHotReload: false
            );
            var scope = manager.GetScope("AutoForceScope");

            // 预热缓存 (目录为空, 解析 Auto 只能回退默认语言 en)
            Assert.AreEqual("en", manager.ResolveCultureCode("Auto"));

            // 新增与系统 UI 文化匹配的语言包后执行强制刷新, 首次调用即应选中 zh-CN
            File.WriteAllText(
                Path.Combine(tempDir, "zh-CN.json"),
                """{ "$meta": { "code": "zh-CN", "nativeName": "简体中文" }, "Greeting": "你好" }"""
            );
            var firstSelected = manager.SetCulture("Auto", forceReload: true);
            Assert.AreEqual("zh-CN", firstSelected);
            Assert.AreEqual("zh-CN", manager.CurrentCultureCode);
            Assert.AreEqual("zh-CN", manager.CurrentLanguageMetadata?.CultureCode);
            Assert.AreEqual("你好", scope.Get("Greeting", "fallback"));

            // 删除语言包后再次强制自动选择, 首次调用即应回退到 en
            File.Delete(Path.Combine(tempDir, "zh-CN.json"));
            var afterDelete = manager.SetCulture("Auto", forceReload: true);
            Assert.AreEqual("en", afterDelete);
            Assert.AreEqual("fallback", scope.Get("Greeting", "fallback"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalUiCulture;
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CrossScopeParentMetadataChange_ShouldRebuildAffectedPeerScopes()
    {
        var manager = new LocalizationManager();
        var providerB = new MemoryLocalizationProvider("ScopeB")
            .AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["K"] = "en-text" }
            )
            .AddLanguage(
                new LanguageMetadata("fr", "Français"),
                new Dictionary<string, string> { ["K"] = "fr-text" }
            );
        manager.RegisterProvider(providerB);
        manager.SetCulture("de");

        var scopeB = manager.GetScope("ScopeB");
        var scopeBNotifications = 0;
        scopeB.CultureChanged += (_, _) => scopeBNotifications++;
        Assert.AreEqual("en-text", scopeB.Get("K", "?"));

        // ScopeA 注册 de -> fr 的显式父链 (即使 notify: false 仅抑制 ScopeA 自身通知, ScopeB 仍应随回退链变化同步刷新)
        var providerA = new MemoryLocalizationProvider("ScopeA").AddLanguage(
            new LanguageMetadata("de", "Deutsch", parentCulture: "fr"),
            new Dictionary<string, string>()
        );
        manager.RegisterProvider(providerA, notify: false);
        Assert.AreEqual("fr-text", scopeB.Get("K", "?"));
        Assert.AreEqual(1, scopeBNotifications);

        // 仅修改同语言显示名不改变回退链, ScopeB 不应收到多余重建通知
        var providerC = new MemoryLocalizationProvider("ScopeC", priority: 200).AddLanguage(
            new LanguageMetadata("de", "Deutsch Renamed", parentCulture: "fr"),
            new Dictionary<string, string>()
        );
        manager.RegisterProvider(providerC, notify: false);
        Assert.AreEqual("fr-text", scopeB.Get("K", "?"));
        Assert.AreEqual(1, scopeBNotifications);

        // 通过 Reload 更新父链 (de -> en), ScopeB 应立即同步更新
        providerC.AddLanguage(
            new LanguageMetadata("de", "Deutsch Renamed", parentCulture: "en"),
            new Dictionary<string, string>()
        );
        manager.GetScope("ScopeC").Reload(notify: false);
        Assert.AreEqual("en-text", scopeB.Get("K", "?"));
        Assert.AreEqual(2, scopeBNotifications);

        // 注销 ScopeC 后回退到 ScopeA 的 de -> fr
        Assert.IsTrue(manager.UnregisterProvider(providerC));
        Assert.AreEqual("fr-text", scopeB.Get("K", "?"));
        Assert.AreEqual(3, scopeBNotifications);

        // 注销 ScopeA 后回退链移除 fr, ScopeB 应恢复 en-text
        Assert.IsTrue(manager.UnregisterProvider(providerA));
        Assert.AreEqual("en-text", scopeB.Get("K", "?"));
        Assert.AreEqual(4, scopeBNotifications);
    }

    [TestMethod]
    public async Task ConcurrentProviderRegistrationAndCultureSwitch_ShouldKeepMetadataAligned()
    {
        var manager = new LocalizationManager();
        var providerTasks = Enumerable
            .Range(0, 80)
            .Select(index =>
                Task.Run(() =>
                {
                    var provider = new MemoryLocalizationProvider($"RaceScope{index}", 100)
                        .AddLanguage(
                            new LanguageMetadata("en-US", $"English {index}"),
                            new Dictionary<string, string>()
                        )
                        .AddLanguage(
                            new LanguageMetadata("ar-SA", $"Arabic {index}", isRightToLeft: true),
                            new Dictionary<string, string>()
                        );
                    manager.RegisterProvider(provider, notify: false);
                })
            )
            .ToArray();

        var cultureTasks = Enumerable
            .Range(0, 4)
            .Select(index =>
                Task.Run(() =>
                {
                    for (var i = 0; i < 250; i++)
                        manager.SetCulture((i + index) % 2 == 0 ? "en-US" : "ar-SA");
                })
            )
            .ToArray();

        await Task.WhenAll(providerTasks.Concat(cultureTasks));

        Assert.AreEqual(manager.CurrentCultureCode, manager.CurrentLanguageMetadata?.CultureCode);
        Assert.AreEqual(
            string.Equals(manager.CurrentCultureCode, "ar-SA", StringComparison.OrdinalIgnoreCase),
            manager.CurrentLanguageMetadata?.IsRightToLeft
        );
    }

    [TestMethod]
    public async Task ScopedTextObservable_InitialThrowShouldUnsubscribe_AndConcurrentDisposeShouldBeAtomic()
    {
        var manager = new LocalizationManager();
        var scope = manager.GetScope("ObsCleanupScope");
        var callCount = 0;

        var throwingObserver = new SimpleObserver<string>(_ =>
        {
            callCount++;
            if (callCount == 1)
                throw new InvalidOperationException("Initial push failed");
        });

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            scope.Observe("Missing", "Fallback").Subscribe(throwingObserver)
        );
        Assert.AreEqual(1, callCount);

        // 后续切换文化绝不能再次回调此前订阅失败的观察者
        manager.SetCulture("fr-FR");
        Assert.AreEqual(1, callCount);

        // 并发多次 Dispose 退订后绝不应残留回调
        for (var i = 0; i < 40; i++)
        {
            var receivedAfterDispose = 0;
            var disposedFlag = 0;
            var sub = scope
                .Observe("Key", "Fallback")
                .Subscribe(
                    new SimpleObserver<string>(_ =>
                    {
                        if (Volatile.Read(ref disposedFlag) != 0)
                            Interlocked.Increment(ref receivedAfterDispose);
                    })
                );

            var barrier = new Barrier(4);
            var disposeTasks = Enumerable
                .Range(0, 4)
                .Select(_ =>
                    Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        sub.Dispose();
                    })
                )
                .ToArray();
            await Task.WhenAll(disposeTasks);

            Volatile.Write(ref disposedFlag, 1);
            manager.SetCulture(i % 2 == 0 ? "de-DE" : "en-US");
            Assert.AreEqual(0, Volatile.Read(ref receivedAfterDispose));
        }
    }

    [TestMethod]
    public async Task ScopeFormat_ReentrantAndConcurrentCultureSwitches_ShouldKeepTemplateAndCultureAligned()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider("AtomicFormatScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English"),
                    new Dictionary<string, string> { ["Amount"] = "EN:{0:N2}" }
                )
                .AddLanguage(
                    new LanguageMetadata("de-DE", "Deutsch"),
                    new Dictionary<string, string> { ["Amount"] = "DE:{0:N2}" }
                )
        );
        manager.SetCulture("en-US");
        var scope = manager.GetScope("AtomicFormatScope");

        // 1. 缺键事件内重入切换文化时, 本次 Format 仍应使用入口捕获的 en-US 文化格式化
        void ReentrantHandler(object? sender, MissingKeyEventArgs e)
        {
            manager.SetCulture("de-DE");
        }

        manager.MissingKeyDetected += ReentrantHandler;
        try
        {
            var reentrantResult = scope.Format("MissingKey", "EN:{0:N2}", 1234.5);
            Assert.AreEqual("EN:1,234.50", reentrantResult);
            Assert.AreEqual("de-DE", manager.CurrentCultureCode);
        }
        finally
        {
            manager.MissingKeyDetected -= ReentrantHandler;
        }

        // 2. 多线程高频切换与并发 Format 时, 绝不允许出现 EN 模板配 DE 数字格式或反向错配
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var writer = Task.Run(() =>
        {
            var flip = false;
            while (cts.IsCancellationRequested is false)
            {
                manager.SetCulture(flip ? "en-US" : "de-DE");
                flip = flip is false;
            }
        });

        var readers = Enumerable
            .Range(0, 4)
            .Select(_ =>
                Task.Run(() =>
                {
                    while (cts.IsCancellationRequested is false)
                    {
                        var formatted = scope.Format("Amount", "fallback", 1234.5);
                        if (formatted != "EN:1,234.50" && formatted != "DE:1.234,50")
                            Assert.Fail($"Mismatched template and culture snapshot: '{formatted}'");
                    }
                })
            )
            .ToArray();

        await Task.WhenAll(readers.Prepend(writer));
    }

    [TestMethod]
    public void FileSystemProvider_TransientCorruptJson_ShouldPreserveLastGoodUntilFixedOrDeleted()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocLastGood_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var errors = new List<LocalizationErrorEventArgs>();
        try
        {
            var enPath = Path.Combine(tempDir, "en.json");
            File.WriteAllText(enPath, """{ "Title": "Valid V1" }""");

            var manager = new LocalizationManager();
            manager.ErrorOccurred += (_, e) => errors.Add(e);
            using var provider = manager.RegisterDirectory(
                "LastGoodScope",
                tempDir,
                enableHotReload: false
            );
            var scope = manager.GetScope("LastGoodScope");
            Assert.AreEqual("Valid V1", scope.Get("Title", "fallback"));

            // 模拟编辑器保存中间态导致 JSON 损坏: 应上报错误并保留上一版有效译文
            File.WriteAllText(enPath, "{");
            scope.Reload();
            Assert.AreEqual("Valid V1", scope.Get("Title", "fallback"));
            Assert.IsTrue(errors.Count >= 1);

            // 恢复有效内容后应更新为新译文
            File.WriteAllText(enPath, """{ "Title": "Valid V2" }""");
            scope.Reload();
            Assert.AreEqual("Valid V2", scope.Get("Title", "fallback"));

            // 文件被确认删除后应清除旧缓存并回退默认文本
            File.Delete(enPath);
            scope.Reload();
            Assert.AreEqual("fallback", scope.Get("Title", "fallback"));

            // 首次加载即损坏的新文件不应凭空创建有效包, 目录被移除后亦应安全清空
            File.WriteAllText(Path.Combine(tempDir, "broken.json"), "{");
            scope.Reload();
            Assert.IsEmpty(provider.DiscoverLanguages());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FileSystemProvider_EnumerationFailure_ShouldPreserveCompleteLastGoodSnapshot()
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            $"HKWLocEnumerationFailure_{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(tempDir);
        var errors = new List<LocalizationErrorEventArgs>();
        try
        {
            var enPath = Path.Combine(tempDir, "en.json");
            File.WriteAllText(enPath, """{ "Title": "Last Good" }""");

            var manager = new LocalizationManager();
            manager.ErrorOccurred += (_, e) => errors.Add(e);
            using var provider = manager.RegisterDirectory(
                "EnumerationFailureScope",
                tempDir,
                enableHotReload: false
            );
            var scope = manager.GetScope("EnumerationFailureScope");
            Assert.AreEqual("Last Good", scope.Get("Title", "fallback"));

            provider.JsonFileEnumerator = _ => throw new IOException("Transient scan failure");
            scope.Reload();

            Assert.AreEqual("Last Good", scope.Get("Title", "fallback"));
            Assert.AreEqual("en", provider.DiscoverLanguages().Single().CultureCode);
            Assert.IsTrue(
                errors.Any(e =>
                    e.Message.Contains(
                        "Failed to enumerate localization files",
                        StringComparison.Ordinal
                    )
                )
            );
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void DefaultTextFormatter_StrictPluralExactAndIntegerBoundaries_ShouldNotUseEpsilon()
    {
        var formatter = DefaultTextFormatter.Instance;
        var en = CultureInfo.GetCultureInfo("en-US");
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        const string template = "{0, plural, =0{exactZero} =1{exactOne} one{one} other{other}}";
        const string categoryOnly = "{0, plural, one{one} other{other}}";
        const string ruPlural = "{0, plural, one{one} few{few} many{many} other{other}}";

        // 非零微小小数绝不能误命中 =0 或 one
        Assert.AreEqual("other", formatter.Format(template, en, [1e-10]));
        Assert.AreEqual("other", formatter.Format(template, en, [1.0000000001]));
        Assert.AreEqual("other", formatter.Format(categoryOnly, en, [1.0000000001]));
        Assert.AreEqual("other", formatter.Format(template, en, [0.0000000001m]));
        Assert.AreEqual("other", formatter.Format(template, en, [1.0000000001m]));

        // 严格相等的 0 / -0.0 / 1 / 1.0m / 1.0d 正常命中
        Assert.AreEqual("exactZero", formatter.Format(template, en, [0]));
        Assert.AreEqual("exactZero", formatter.Format(template, en, [-0.0]));
        Assert.AreEqual("exactZero", formatter.Format(template, en, [0.0m]));
        Assert.AreEqual("exactOne", formatter.Format(template, en, [1.0m]));
        Assert.AreEqual("exactOne", formatter.Format(template, en, [1.0d]));
        Assert.AreEqual("one", formatter.Format(categoryOnly, en, [1.0m]));

        // 超出 double 2^53 连续精确整数边界的 long / ulong 精确值不应丢失低位精度
        // 9007199254740993 = 2^53 + 1: 俄语 mod10 = 3 -> few; 精确 =9007199254740993 应只匹配该值
        const long beyondDoubleInt = 9007199254740993L;
        const long adjacentLong = 9007199254740992L;
        Assert.AreEqual("few", formatter.Format(ruPlural, ru, [beyondDoubleInt]));
        Assert.AreEqual(
            "hit",
            formatter.Format(
                "{0, plural, =9007199254740993{hit} other{other}}",
                en,
                [beyondDoubleInt]
            )
        );
        Assert.AreEqual(
            "other",
            formatter.Format("{0, plural, =9007199254740993{hit} other{other}}", en, [adjacentLong])
        );

        // long.MinValue 与 ulong.MaxValue 不应溢出
        // |long.MinValue| = 9223372036854775808 -> mod10=8 -> many
        // ulong.MaxValue = 18446744073709551615 -> mod10=5 -> many
        Assert.AreEqual("many", formatter.Format(ruPlural, ru, [long.MinValue]));
        Assert.AreEqual("many", formatter.Format(ruPlural, ru, [ulong.MaxValue]));
    }

    [TestMethod]
    public void DefaultTextFormatter_NonZeroPluralSelectorUnderflow_ShouldRejectTemplate()
    {
        var formatter = DefaultTextFormatter.Instance;

        Assert.IsFalse(
            formatter.TryFormat(
                "{0, plural, =1e-400{underflow} other{other}}",
                CultureInfo.GetCultureInfo("en-US"),
                [0d],
                out var formatted,
                out var error
            )
        );
        Assert.IsNotNull(error);
        Assert.AreEqual("{0, plural, =1e-400{underflow} other{other}}", formatted);
        Assert.AreEqual(
            "zero",
            formatter.Format(
                "{0, plural, =0{zero} other{other}}",
                CultureInfo.InvariantCulture,
                [0d]
            )
        );
    }

    [TestMethod]
    public void RuntimeAndAvaloniaAssemblies_ShouldNotReferenceRoslynOrContainGenerators()
    {
        var assemblies = new[]
        {
            typeof(LocalizationManager).Assembly,
            typeof(AvaloniaLocalizationHost).Assembly,
        };

        foreach (var assembly in assemblies)
        {
            var referencedNames = assembly
                .GetReferencedAssemblies()
                .Select(static name => name.Name)
                .ToArray();

            Assert.IsFalse(
                referencedNames.Any(static name =>
                    name is not null
                    && (
                        name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                        || string.Equals(name, "HKW.SourceGeneratorUtils", StringComparison.Ordinal)
                    )
                ),
                $"Runtime assembly '{assembly.GetName().Name}' should not reference Roslyn or HKW.SourceGeneratorUtils, actual: {string.Join(", ", referencedNames)}"
            );

            var allTypes = assembly.GetTypes();
            Assert.IsFalse(
                allTypes.Any(static type =>
                    typeof(Microsoft.CodeAnalysis.IIncrementalGenerator).IsAssignableFrom(type)
                ),
                $"Runtime assembly '{assembly.GetName().Name}' should not contain Roslyn source generator types."
            );
        }
    }

    [TestMethod]
    public void DefaultTextFormatter_TwoGenerationCache_ShouldRetainHotTemplateAcrossBucketRotations()
    {
        var formatter = new DefaultTextFormatter();
        var en = CultureInfo.GetCultureInfo("en-US");
        const string hotTemplate =
            "{0, plural, =0{no hot items} one{1 hot item} other{# hot items}}";

        Assert.AreEqual("1 hot item", formatter.Format(hotTemplate, en, [1]));
        Assert.IsTrue(formatter.IsTemplateCached(hotTemplate));

        // 填充第一代桶直至触发轮转降级到二代冷桶, hotTemplate 仍应保留在冷桶中
        for (var i = 0; i < DefaultTextFormatter.MaxGenerationCacheEntries; i++)
        {
            var filler = $"{{0, plural, one{{gen1-{i}}} other{{# gen1-{i}}}}}";
            Assert.AreEqual($"2 gen1-{i}", formatter.Format(filler, en, [2]));
        }

        Assert.IsTrue(
            formatter.IsTemplateCached(hotTemplate),
            "Hot template should survive first generation rotation inside cold bucket."
        );

        // 访问冷桶中的 hotTemplate 应将其自动晋升至新一代热桶
        Assert.AreEqual("5 hot items", formatter.Format(hotTemplate, en, [5]));

        // 再次写满热桶触发第二次轮转: 已晋升的 hotTemplate 依然存活, 而首轮未再访问的冷模板被平滑淘汰
        const string staleTemplate = "{0, plural, one{gen1-0} other{# gen1-0}}";
        for (var i = 0; i < DefaultTextFormatter.MaxGenerationCacheEntries; i++)
        {
            var filler = $"{{0, plural, one{{gen2-{i}}} other{{# gen2-{i}}}}}";
            Assert.AreEqual($"3 gen2-{i}", formatter.Format(filler, en, [3]));
        }

        Assert.IsTrue(
            formatter.IsTemplateCached(hotTemplate),
            "Promoted hot template should survive second generation rotation."
        );
        Assert.IsFalse(
            formatter.IsTemplateCached(staleTemplate),
            "Unreferenced cold template should be evicted after two rotations."
        );
    }

    private sealed class PaddedScopeProvider(string scope, string key, string value)
        : ILocalizationProvider
    {
        public string Scope => scope;
        public int Priority => 0;

        public IReadOnlyCollection<LanguageMetadata> DiscoverLanguages() =>
            [new LanguageMetadata("en", "English")];

        public IReadOnlyDictionary<string, string>? LoadTable(string cultureCode) =>
            string.Equals(cultureCode, "en", StringComparison.OrdinalIgnoreCase)
                ? new Dictionary<string, string> { [key] = value }
                : null;
    }

    private sealed class ThrowingFormatTextFormatter : ITextFormatter
    {
        public string Format(string template, CultureInfo culture, object?[] args) =>
            throw new FormatException("Custom formatter error");
    }

    private sealed class QueuedLocalizationDispatcher : ILocalizationDispatcher
    {
        private readonly List<Action> _actions = [];

        public void Dispatch(Action action) => _actions.Add(action);

        public void DrainFifo()
        {
            var snapshot = _actions.ToArray();
            _actions.Clear();
            foreach (var action in snapshot)
                action();
        }

        public void DrainLifo()
        {
            var snapshot = _actions.ToArray();
            _actions.Clear();
            for (var i = snapshot.Length - 1; i >= 0; i--)
                snapshot[i]();
        }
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
