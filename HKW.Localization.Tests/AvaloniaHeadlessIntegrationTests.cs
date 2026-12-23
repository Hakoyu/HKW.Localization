using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using HKW.Localization.Avalonia;
using HKW.Localization.Avalonia.Extensions;
using HKW.Localization.Providers;

namespace HKW.Localization.Tests;

[TestClass]
[DoNotParallelize]
public sealed class AvaloniaHeadlessIntegrationTests
{
    private static readonly object SetupLock = new();
    private static Thread? UiThread;
    private static readonly ManualResetEventSlim UiReady = new(false);

    [AssemblyInitialize]
    public static void InitializeHeadless(TestContext context)
    {
        lock (SetupLock)
        {
            if (UiReady.IsSet)
                return;

            Exception? startupError = null;
            UiThread = new Thread(() =>
            {
                try
                {
                    AppBuilder
                        .Configure<HeadlessTestApplication>()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                        .StartWithClassicDesktopLifetime(
                            Array.Empty<string>(),
                            ShutdownMode.OnExplicitShutdown
                        );
                }
                catch (Exception ex)
                {
                    startupError = ex;
                    UiReady.Set();
                }
            })
            {
                IsBackground = true,
                Name = "AvaloniaHeadlessUiThread",
            };
            UiThread.Start();

            // 轮询等待 Application.Current 初始化完成并进入 UI 消息循环
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (
                Application.Current is null && startupError is null && DateTime.UtcNow < deadline
            )
                Thread.Sleep(10);

            if (startupError is not null)
                throw new InvalidOperationException(
                    "Failed to start Avalonia Headless UI thread.",
                    startupError
                );

            Dispatcher.UIThread.Invoke(() => { });
            UiReady.Set();
        }
    }

    [AssemblyCleanup]
    public static void CleanupHeadless()
    {
        if (UiReady.IsSet && Application.Current is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (
                    Application.Current?.ApplicationLifetime
                    is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                )
                {
                    desktop.Shutdown();
                }
            });
            UiThread?.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static void FlushUiJobs()
    {
        if (Dispatcher.UIThread.CheckAccess())
            Dispatcher.UIThread.RunJobs();
        else
            Dispatcher.UIThread.Invoke(() => Dispatcher.UIThread.RunJobs());
    }

    private sealed class AvaloniaUiTestMethodAttribute(
        [System.Runtime.CompilerServices.CallerFilePath] string callerFilePath = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int callerLineNumber = -1
    ) : TestMethodAttribute(callerFilePath, callerLineNumber)
    {
        public override Task<TestResult[]> ExecuteAsync(ITestMethod testMethod)
        {
            if (Dispatcher.UIThread.CheckAccess())
                return base.ExecuteAsync(testMethod);

            return Dispatcher.UIThread.InvokeAsync(() => base.ExecuteAsync(testMethod));
        }
    }

    [AvaloniaUiTestMethod]
    public void LocalizationBehavior_ShouldFollowAttachedVisualTreeAndUnsubscribeWhenDetached()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new Providers.MemoryLocalizationProvider("HeadlessScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English", isRightToLeft: false),
                    new Dictionary<string, string>()
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string>()
                )
        );
        manager.SetCulture("ar-SA");
        AvaloniaLocalizationHost.Initialize(manager);

        Window? window = null;
        Border? border = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            border = new Border();
            window = new Window { Content = border };
            LocalizationBehavior.SetManager(border, manager);
            LocalizationBehavior.SetAutoFlowDirection(border, true);
            window.Show();
        });

        Assert.AreEqual(FlowDirection.RightToLeft, border!.FlowDirection);

        manager.SetCulture("en-US");
        FlushUiJobs();
        Assert.AreEqual(FlowDirection.LeftToRight, border.FlowDirection);

        Dispatcher.UIThread.Invoke(() => window!.Close());
        manager.SetCulture("ar-SA");
        FlushUiJobs();
        Assert.AreEqual(FlowDirection.LeftToRight, border.FlowDirection);
    }

    [AvaloniaUiTestMethod]
    public void TrExtension_ShouldRefreshAttachedBindingAndKeepParameterSlots()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new Providers.MemoryLocalizationProvider(TestLang.ScopeName)
                .AddLanguage(
                    new LanguageMetadata("zh-Hans", "简体中文"),
                    new Dictionary<string, string>
                    {
                        [TestLang.GetKeyName(TestLangKey.Common_Summary)] = "成功 {0} / 失败 {1}",
                    }
                )
                .AddLanguage(
                    new LanguageMetadata("en-US", "English"),
                    new Dictionary<string, string>
                    {
                        [TestLang.GetKeyName(TestLangKey.Common_Summary)] =
                            "Success {0} / Fail {1}",
                    }
                )
        );
        manager.SetCulture("zh-Hans");
        AvaloniaLocalizationHost.Initialize(manager);

        var extension = new TrExtension(TestLangKey.Common_Summary)
        {
            Manager = manager,
            Arg1 = new Binding { Source = 4 },
        };
        var multiBinding = (MultiBinding)extension.ProvideValue(null!);
        // 仅 1 个文本流绑定 + 1 个动态绑定 (Arg0 缺失槽位由静态占位直接内联处理, 无需额外 Binding)
        Assert.HasCount(2, multiBinding.Bindings);

        Window? window = null;
        TextBlock? textBlock = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            textBlock = new TextBlock();
            textBlock.Bind(TextBlock.TextProperty, multiBinding);
            window = new Window { Content = textBlock };
            window.Show();
        });
        FlushUiJobs();

        Assert.AreEqual("成功  / 失败 4", textBlock!.Text);
        manager.SetCulture("en-US");
        FlushUiJobs();
        Assert.AreEqual("Success  / Fail 4", textBlock.Text);

        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    [AvaloniaUiTestMethod]
    public void AxamlRuntimeLoader_TrExtensionTypedExtensionAndAutoFlowDirection_ShouldBindAndHotSwitch()
    {
        var previousCulture = LocalizationManager.Default.CurrentCultureCode;
        var provider = new Providers.MemoryLocalizationProvider(TestLang.ScopeName, priority: 200)
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文", isRightToLeft: false),
                new Dictionary<string, string>
                {
                    ["Common.Save"] = "保存",
                    ["Common.Summary"] = "成功 {0} / 失败 {1}",
                }
            )
            .AddLanguage(
                new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                new Dictionary<string, string>
                {
                    ["Common.Save"] = "حفظ",
                    ["Common.Summary"] = "نجاح {0} / فشل {1}",
                }
            );
        LocalizationManager.Default.RegisterProvider(provider);
        AvaloniaLocalizationHost.Initialize(LocalizationManager.Default);
        LocalizationManager.Default.SetCulture("zh-Hans", forceReload: true);

        try
        {
            const string xaml = """
                <StackPanel xmlns="https://github.com/avaloniaui"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:loc="clr-namespace:HKW.Localization.Avalonia.Extensions;assembly=HKW.Localization.Avalonia"
                            xmlns:beh="clr-namespace:HKW.Localization.Avalonia;assembly=HKW.Localization.Avalonia"
                            xmlns:tests="clr-namespace:HKW.Localization.Tests;assembly=HKW.Localization.Tests"
                            beh:LocalizationBehavior.AutoFlowDirection="True">
                  <TextBlock x:Name="EnumText" Text="{loc:Tr {x:Static tests:TestLangKey.Common_Save}}" />
                  <TextBlock x:Name="TypedText" Text="{tests:TestTr Common_Save}" />
                  <TextBlock x:Name="StaticAndDynamicArgText"
                             Text="{loc:Tr Common.Summary, Scope=TestApp, Arg0={Binding OkCount}, Arg1=9}" />
                </StackPanel>
                """;

            Window? window = null;
            StackPanel? panel = null;
            TextBlock? enumText = null;
            TextBlock? typedText = null;
            TextBlock? argText = null;
            var vm = new SampleViewModel { OkCount = 3 };

            Dispatcher.UIThread.Invoke(() =>
            {
                panel = AvaloniaRuntimeXamlLoader.Parse<StackPanel>(xaml);
                panel.DataContext = vm;
                enumText = panel.FindControl<TextBlock>("EnumText");
                typedText = panel.FindControl<TextBlock>("TypedText");
                argText = panel.FindControl<TextBlock>("StaticAndDynamicArgText");
                window = new Window { Content = panel };
                window.Show();
            });
            FlushUiJobs();

            Assert.AreEqual(FlowDirection.LeftToRight, panel!.FlowDirection);
            Assert.AreEqual("保存", enumText!.Text);
            Assert.AreEqual("保存", typedText!.Text);
            Assert.AreEqual("成功 3 / 失败 9", argText!.Text);

            // 验证动态 ViewModel 属性变更会实时重新格式化
            Dispatcher.UIThread.Invoke(() => vm.OkCount = 7);
            FlushUiJobs();
            Assert.AreEqual("成功 7 / 失败 9", argText.Text);

            LocalizationManager.Default.SetCulture("ar-SA");
            FlushUiJobs();

            Assert.AreEqual(FlowDirection.RightToLeft, panel.FlowDirection);
            Assert.AreEqual("حفظ", enumText.Text);
            Assert.AreEqual("حفظ", typedText.Text);
            Assert.AreEqual("نجاح 7 / فشل 9", argText.Text);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            LocalizationManager.Default.UnregisterProvider(provider);
            LocalizationManager.Default.SetCulture(previousCulture, forceReload: true);
        }
    }

    [AvaloniaUiTestMethod]
    public void LocalizationBehavior_HotReloadModifyingRtlMetadata_ShouldUpdateFlowDirection()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HKWLocRtlHot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "ar-SA.json");
            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": false },
                  "Title": "A"
                }
                """
            );

            var manager = new LocalizationManager();
            using var provider = manager.RegisterDirectory(
                "RtlHotScope",
                tempDir,
                priority: 100,
                enableHotReload: true
            );
            manager.SetCulture("ar-SA");
            AvaloniaLocalizationHost.Initialize(manager);

            Window? window = null;
            Border? border = null;
            Dispatcher.UIThread.Invoke(() =>
            {
                border = new Border();
                window = new Window { Content = border };
                LocalizationBehavior.SetManager(border, manager);
                LocalizationBehavior.SetAutoFlowDirection(border, true);
                window.Show();
            });
            FlushUiJobs();
            Assert.AreEqual(FlowDirection.LeftToRight, border!.FlowDirection);

            using var updated = new ManualResetEventSlim(false);
            manager.CultureChanged += (_, _) => updated.Set();

            File.WriteAllText(
                filePath,
                """
                {
                  "$meta": { "code": "ar-SA", "nativeName": "العربية", "isRtl": true },
                  "Title": "A"
                }
                """
            );

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (updated.IsSet is false && DateTime.UtcNow < deadline)
            {
                FlushUiJobs();
                Thread.Sleep(25);
            }

            Assert.IsTrue(
                updated.IsSet,
                "Expected Manager.CultureChanged after hot-reload modifies $meta.isRtl."
            );
            FlushUiJobs();
            Assert.AreEqual(FlowDirection.RightToLeft, border.FlowDirection);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [AvaloniaUiTestMethod]
    public void TrExtension_UnregisteredEnumEmptyKeyAndStaticOnlyArgs_ShouldBehaveSafely()
    {
        var manager = new LocalizationManager();
        var errors = new List<LocalizationErrorEventArgs>();
        var missingKeys = new List<MissingKeyEventArgs>();
        manager.ErrorOccurred += (_, e) => errors.Add(e);
        manager.MissingKeyDetected += (_, e) => missingKeys.Add(e);

        manager.RegisterProvider(
            new Providers.MemoryLocalizationProvider("StaticScope").AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Pair"] = "{0}-{1}" }
            )
        );
        AvaloniaLocalizationHost.Initialize(manager);

        // 1. 未注册枚举应通过 ErrorOccurred 上报明确诊断
        var unregisteredExt = new TrExtension(UnregisteredLangKey.ItemA) { Manager = manager };
        _ = unregisteredExt.ProvideValue(null!);
        Assert.IsTrue(
            errors.Any(e => e.Message.Contains("RegisterKeyMapping", StringComparison.Ordinal))
        );

        // 2. 空键且无 Fallback 不触发 MissingKeyDetected
        var emptyExt = new TrExtension { Manager = manager };
        var emptyBinding = (BindingBase)emptyExt.ProvideValue(null!);
        Window? window = null;
        TextBlock? emptyBlock = null;
        TextBlock? staticArgsBlock = null;
        var staticArgsExt = new TrExtension("Pair")
        {
            Scope = "StaticScope",
            Manager = manager,
            Arg0 = "A",
            Arg1 = 42,
        };
        var staticBindingObj = staticArgsExt.ProvideValue(null!);
        Assert.IsInstanceOfType<BindingBase>(staticBindingObj);
        Assert.IsNotInstanceOfType<MultiBinding>(staticBindingObj);
        var staticBinding = (BindingBase)staticBindingObj;

        Dispatcher.UIThread.Invoke(() =>
        {
            emptyBlock = new TextBlock();
            emptyBlock.Bind(TextBlock.TextProperty, emptyBinding);
            staticArgsBlock = new TextBlock();
            staticArgsBlock.Bind(TextBlock.TextProperty, staticBinding);
            window = new Window
            {
                Content = new StackPanel { Children = { emptyBlock, staticArgsBlock } },
            };
            window.Show();
        });
        FlushUiJobs();

        Assert.AreEqual(string.Empty, emptyBlock!.Text);
        Assert.IsEmpty(missingKeys);
        Assert.AreEqual("A-42", staticArgsBlock!.Text);

        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    [AvaloniaUiTestMethod]
    public void TrExtension_InStyleAndDataTemplate_ShouldBindAndHotSwitchAcrossMultipleInstances()
    {
        var previousCulture = LocalizationManager.Default.CurrentCultureCode;
        var provider = new Providers.MemoryLocalizationProvider("TemplateScope", priority: 200)
            .AddLanguage(
                new LanguageMetadata("en-US", "English"),
                new Dictionary<string, string>
                {
                    ["StyleLabel"] = "Styled En",
                    ["ItemPrefix"] = "Item {0}",
                }
            )
            .AddLanguage(
                new LanguageMetadata("zh-Hans", "简体中文"),
                new Dictionary<string, string>
                {
                    ["StyleLabel"] = "样式中文",
                    ["ItemPrefix"] = "条目 {0}",
                }
            );
        LocalizationManager.Default.RegisterProvider(provider);
        AvaloniaLocalizationHost.Initialize(LocalizationManager.Default);
        LocalizationManager.Default.SetCulture("en-US", forceReload: true);

        try
        {
            const string xaml = """
                <StackPanel xmlns="https://github.com/avaloniaui"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:loc="clr-namespace:HKW.Localization.Avalonia.Extensions;assembly=HKW.Localization.Avalonia">
                  <StackPanel.Styles>
                    <Style Selector="TextBlock.localized">
                      <Setter Property="Text" Value="{loc:Tr StyleLabel, Scope=TemplateScope}" />
                    </Style>
                  </StackPanel.Styles>
                  <TextBlock x:Name="StyledA" Classes="localized" />
                  <TextBlock x:Name="StyledB" Classes="localized" />
                  <ContentControl x:Name="HostA" Content="X">
                    <ContentControl.ContentTemplate>
                      <DataTemplate>
                        <TextBlock Text="{loc:Tr ItemPrefix, Scope=TemplateScope, Arg0={Binding}}" />
                      </DataTemplate>
                    </ContentControl.ContentTemplate>
                  </ContentControl>
                </StackPanel>
                """;

            Window? window = null;
            TextBlock? styledA = null;
            TextBlock? styledB = null;
            ContentControl? hostA = null;
            TextBlock? itemA = null;
            TextBlock? itemB = null;

            Dispatcher.UIThread.Invoke(() =>
            {
                var panel = AvaloniaRuntimeXamlLoader.Parse<StackPanel>(xaml);
                styledA = panel.FindControl<TextBlock>("StyledA");
                styledB = panel.FindControl<TextBlock>("StyledB");
                hostA = panel.FindControl<ContentControl>("HostA");
                var sharedTemplate = hostA!.ContentTemplate!;
                itemA = (TextBlock)sharedTemplate.Build("X")!;
                itemA.DataContext = "X";
                itemB = (TextBlock)sharedTemplate.Build("Y")!;
                itemB.DataContext = "Y";
                panel.Children.Add(itemA);
                panel.Children.Add(itemB);
                window = new Window { Content = panel };
                window.Show();
            });
            FlushUiJobs();

            Assert.AreEqual("Styled En", styledA!.Text);
            Assert.AreEqual("Styled En", styledB!.Text);
            Assert.AreEqual("Item X", itemA!.Text);
            Assert.AreEqual("Item Y", itemB!.Text);

            LocalizationManager.Default.SetCulture("zh-Hans");
            FlushUiJobs();

            Assert.AreEqual("样式中文", styledA.Text);
            Assert.AreEqual("样式中文", styledB.Text);
            Assert.AreEqual("条目 X", itemA.Text);
            Assert.AreEqual("条目 Y", itemB.Text);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            LocalizationManager.Default.UnregisterProvider(provider);
            LocalizationManager.Default.SetCulture(previousCulture, forceReload: true);
        }
    }

    [AvaloniaUiTestMethod]
    public void TypedTrExtension_WithDynamicArg_ShouldResolveScopeOnlyOnceAndFormatStaticArgsWithoutMultiBinding()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new Providers.MemoryLocalizationProvider("CountingScope").AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Pair"] = "{0}:{1}" }
            )
        );
        var scope = manager.GetScope("CountingScope");

        var dynamicExt = new CountingTypedTrExtension(scope, TestLangKey.Common_Summary)
        {
            Arg0 = new Binding { Source = "L" },
            Arg1 = "R",
        };
        var dynamicResult = dynamicExt.ProvideValue(null!);
        Assert.IsInstanceOfType<MultiBinding>(dynamicResult);
        Assert.AreEqual(1, dynamicExt.ResolveScopeCallCount);

        var staticExt = new CountingTypedTrExtension(scope, TestLangKey.Common_Summary)
        {
            Arg0 = "A",
            Arg1 = "B",
        };
        var staticResult = staticExt.ProvideValue(null!);
        Assert.IsInstanceOfType<BindingBase>(staticResult);
        Assert.IsNotInstanceOfType<MultiBinding>(staticResult);
        Assert.AreEqual(1, staticExt.ResolveScopeCallCount);
    }

    [AvaloniaUiTestMethod]
    public void TrExtension_SparseArgSlotsUpToArg3_ShouldPreserveMissingIntermediateSlots()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new Providers.MemoryLocalizationProvider("SparseSlotScope").AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Quad"] = "[{0}|{1}|{2}|{3}]" }
            )
        );
        AvaloniaLocalizationHost.Initialize(manager);

        var extension = new TrExtension("Quad")
        {
            Scope = "SparseSlotScope",
            Manager = manager,
            Arg1 = "mid",
            Arg3 = new Binding { Source = "end" },
        };
        var multiBinding = (MultiBinding)extension.ProvideValue(null!);
        Assert.HasCount(2, multiBinding.Bindings);

        Window? window = null;
        TextBlock? textBlock = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            textBlock = new TextBlock();
            textBlock.Bind(TextBlock.TextProperty, multiBinding);
            window = new Window { Content = textBlock };
            window.Show();
        });
        FlushUiJobs();

        Assert.AreEqual("[|mid||end]", textBlock!.Text);
        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    [AvaloniaUiTestMethod]
    public void UnifiedXmlnsDefinition_ManagerSwitch_AndBindingNotification_ShouldWorkEndToEnd()
    {
        var previousCulture = LocalizationManager.Default.CurrentCultureCode;
        var managerA = new LocalizationManager();
        managerA.RegisterProvider(
            new Providers.MemoryLocalizationProvider("SwitchScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English", isRightToLeft: false),
                    new Dictionary<string, string> { ["Fmt"] = "V={0}" }
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string> { ["Fmt"] = "A={0}" }
                )
        );
        AvaloniaLocalizationHost.Initialize(managerA);
        managerA.SetCulture("en-US", forceReload: true);

        var managerB = new LocalizationManager();
        managerB.RegisterProvider(
            new Providers.MemoryLocalizationProvider("SwitchScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English", isRightToLeft: false),
                    new Dictionary<string, string> { ["Fmt"] = "B={0}" }
                )
                .AddLanguage(
                    new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                    new Dictionary<string, string> { ["Fmt"] = "B-AR={0}" }
                )
        );
        AvaloniaLocalizationHost.Initialize(managerB);
        managerB.SetCulture("ar-SA", forceReload: true);

        var defaultProvider = new Providers.MemoryLocalizationProvider("UnifiedXmlnsScope")
            .AddLanguage(
                new LanguageMetadata("en-US", "English", isRightToLeft: false),
                new Dictionary<string, string> { ["Title"] = "Unified Title" }
            )
            .AddLanguage(
                new LanguageMetadata("ar-SA", "العربية", isRightToLeft: true),
                new Dictionary<string, string> { ["Title"] = "عنوان موحد" }
            );
        LocalizationManager.Default.RegisterProvider(defaultProvider);
        AvaloniaLocalizationHost.Initialize(LocalizationManager.Default);
        LocalizationManager.Default.SetCulture("en-US", forceReload: true);

        try
        {
            // 1. 仅使用单个统一 XmlnsDefinition 命名空间即可同时解析 TrExtension 与 LocalizationBehavior
            const string xaml = """
                <StackPanel xmlns="https://github.com/avaloniaui"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:loc="https://github.com/Hakoyu/HKW.Localization"
                            loc:LocalizationBehavior.AutoFlowDirection="True">
                  <TextBlock x:Name="UnifiedText" Text="{loc:Tr Title, Scope=UnifiedXmlnsScope}" />
                </StackPanel>
                """;

            Window? window = null;
            StackPanel? panel = null;
            TextBlock? unifiedText = null;
            TextBlock? notificationText = null;
            var notifVm = new BindingNotificationViewModel();

            Dispatcher.UIThread.Invoke(() =>
            {
                panel = AvaloniaRuntimeXamlLoader.Parse<StackPanel>(xaml);
                unifiedText = panel.FindControl<TextBlock>("UnifiedText");

                // 2. BindingNotification (含值与纯错误) 端到端验证
                var notifExt = new TrExtension("Fmt")
                {
                    Scope = "SwitchScope",
                    Manager = managerA,
                    Arg0 = new Binding(nameof(BindingNotificationViewModel.Value))
                    {
                        Source = notifVm,
                    },
                };
                notificationText = new TextBlock();
                notificationText.Bind(
                    TextBlock.TextProperty,
                    (BindingBase)notifExt.ProvideValue(null!)
                );
                panel.Children.Add(notificationText);

                window = new Window { Content = panel };
                window.Show();
            });
            FlushUiJobs();

            Assert.AreEqual("Unified Title", unifiedText!.Text);
            Assert.AreEqual(FlowDirection.LeftToRight, panel!.FlowDirection);
            Assert.AreEqual("V=42", notificationText!.Text);

            // 含值 BindingNotification 应解包值; 纯错误 BindingNotification 应清洗为 null
            Dispatcher.UIThread.Invoke(() =>
            {
                notifVm.Value = new BindingNotification(
                    new InvalidOperationException("soft error"),
                    BindingErrorType.DataValidationError,
                    fallbackValue: "99"
                );
            });
            FlushUiJobs();
            Assert.AreEqual("V=99", notificationText.Text);

            Dispatcher.UIThread.Invoke(() =>
            {
                notifVm.Value = new BindingNotification(
                    new InvalidOperationException("hard error"),
                    BindingErrorType.Error
                );
            });
            FlushUiJobs();
            Assert.AreEqual("V=", notificationText.Text);

            // 3. 动态切换 LocalizationBehavior.ManagerProperty 后应自动退订旧 Manager 并响应新 Manager
            Dispatcher.UIThread.Invoke(() => LocalizationBehavior.SetManager(panel!, managerA));
            FlushUiJobs();
            Assert.AreEqual(FlowDirection.LeftToRight, panel.FlowDirection);

            Dispatcher.UIThread.Invoke(() => LocalizationBehavior.SetManager(panel!, managerB));
            FlushUiJobs();
            Assert.AreEqual(FlowDirection.RightToLeft, panel.FlowDirection);

            // 切换旧 managerA 不应再影响 panel
            managerA.SetCulture("ar-SA");
            managerB.SetCulture("en-US");
            FlushUiJobs();
            Assert.AreEqual(FlowDirection.LeftToRight, panel.FlowDirection);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            LocalizationManager.Default.UnregisterProvider(defaultProvider);
            LocalizationManager.Default.SetCulture(previousCulture, forceReload: true);
        }
    }

    [AvaloniaUiTestMethod]
    public void CrossScopeParentChangeAndReattach_ShouldSyncTextAndRtlDirection()
    {
        var manager = new LocalizationManager();
        AvaloniaLocalizationHost.Initialize(manager);

        var uiProvider = new MemoryLocalizationProvider("UiScope")
            .AddLanguage(
                new LanguageMetadata("en", "English"),
                new Dictionary<string, string> { ["Label"] = "English" }
            )
            .AddLanguage(
                new LanguageMetadata("ar", "العربية", isRightToLeft: true),
                new Dictionary<string, string> { ["Label"] = "العربية" }
            );
        manager.RegisterProvider(uiProvider);
        manager.SetCulture("custom-rtl");

        TextBlock? textBlock = null;
        StackPanel? root = null;
        Window? window = null;

        Dispatcher.UIThread.Invoke(() =>
        {
            textBlock = new TextBlock();
            var tr = new TrExtension("Label") { Scope = "UiScope", Manager = manager };
            textBlock.Bind(TextBlock.TextProperty, (BindingBase)tr.ProvideValue(null!));

            root = new StackPanel();
            LocalizationBehavior.SetManager(root, manager);
            LocalizationBehavior.SetAutoFlowDirection(root, true);
            root.Children.Add(textBlock);

            window = new Window { Content = root };
            window.Show();
        });

        Assert.AreEqual("English", Dispatcher.UIThread.Invoke(() => textBlock!.Text));
        Assert.AreEqual(
            FlowDirection.LeftToRight,
            Dispatcher.UIThread.Invoke(() => root!.FlowDirection)
        );

        // 另一模块注册 custom-rtl -> ar (isRtl: true) 元数据后, UiScope 文本与视觉树 RTL 均应自动同步
        var metaProvider = new MemoryLocalizationProvider("MetaScope").AddLanguage(
            new LanguageMetadata(
                "custom-rtl",
                "Custom RTL",
                isRightToLeft: true,
                parentCulture: "ar"
            ),
            new Dictionary<string, string>()
        );
        manager.RegisterProvider(metaProvider, notify: false);
        FlushUiJobs();

        Assert.AreEqual("العربية", Dispatcher.UIThread.Invoke(() => textBlock!.Text));
        Assert.AreEqual(
            FlowDirection.RightToLeft,
            Dispatcher.UIThread.Invoke(() => root!.FlowDirection)
        );

        // 脱离视觉树后注销元数据提供方, 再重挂视觉树应同步恢复 LTR 与 English
        Dispatcher.UIThread.Invoke(() => window!.Content = null);
        Assert.IsTrue(manager.UnregisterProvider(metaProvider));
        FlushUiJobs();

        Dispatcher.UIThread.Invoke(() => window!.Content = root);
        FlushUiJobs();

        Assert.AreEqual("English", Dispatcher.UIThread.Invoke(() => textBlock!.Text));
        Assert.AreEqual(
            FlowDirection.LeftToRight,
            Dispatcher.UIThread.Invoke(() => root!.FlowDirection)
        );

        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    [AvaloniaUiTestMethod]
    public void TrExtension_ArgsCollectionBeyondFourParameters_ShouldSupportMixedBindingsAndStaticFastPath()
    {
        var manager = new LocalizationManager();
        manager.RegisterProvider(
            new MemoryLocalizationProvider("MultiArgsScope")
                .AddLanguage(
                    new LanguageMetadata("en-US", "English"),
                    new Dictionary<string, string> { ["Report"] = "{0}|{1}|{2}|{3}|{4}|{5}" }
                )
                .AddLanguage(
                    new LanguageMetadata("zh-Hans", "简体中文"),
                    new Dictionary<string, string> { ["Report"] = "报告:{0}-{1}-{2}-{3}-{4}-{5}" }
                )
        );
        manager.SetCulture("en-US");
        AvaloniaLocalizationHost.Initialize(manager);

        // 1. 超过 4 个纯静态参数时仍应走单流 ObserveFormat 快路径 (无需 MultiBinding)
        var staticExt = new TrExtension("Report")
        {
            Scope = "MultiArgsScope",
            Manager = manager,
            Arg0 = "S0",
        };
        staticExt.Args.Add("Ignored0");
        staticExt.Args.Add("S1");
        staticExt.Args.Add("S2");
        staticExt.Args.Add("S3");
        staticExt.Args.Add("S4");
        staticExt.Args.Add("S5");

        var staticBindingObj = staticExt.ProvideValue(null!);
        Assert.IsInstanceOfType<BindingBase>(staticBindingObj);
        Assert.IsNotInstanceOfType<MultiBinding>(staticBindingObj);

        // 2. Arg0..Arg3 与 Args 混合动态 Binding (共 6 个参数槽位)
        var vm = new SampleViewModel { OkCount = 10 };
        var dynamicExt = new TrExtension("Report")
        {
            Scope = "MultiArgsScope",
            Manager = manager,
            Arg0 = "Override0",
            Arg2 = new Binding(nameof(SampleViewModel.OkCount)) { Source = vm },
        };
        dynamicExt.Args.Add("Base0");
        dynamicExt.Args.Add("A1");
        dynamicExt.Args.Add("Base2");
        dynamicExt.Args.Add(null); // 槽位 3 留空应保留为空字符串
        dynamicExt.Args.Add("A4");
        dynamicExt.Args.Add(new Binding(nameof(SampleViewModel.OkCount)) { Source = vm });

        var multiBinding = (MultiBinding)dynamicExt.ProvideValue(null!);
        // 1 个模板流 + 2 个动态参数绑定 (槽位 2 与槽位 5)
        Assert.HasCount(3, multiBinding.Bindings);

        Window? window = null;
        TextBlock? staticBlock = null;
        TextBlock? dynamicBlock = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            staticBlock = new TextBlock();
            staticBlock.Bind(TextBlock.TextProperty, (BindingBase)staticBindingObj);
            dynamicBlock = new TextBlock();
            dynamicBlock.Bind(TextBlock.TextProperty, multiBinding);
            window = new Window
            {
                Content = new StackPanel { Children = { staticBlock, dynamicBlock } },
            };
            window.Show();
        });
        FlushUiJobs();

        Assert.AreEqual("S0|S1|S2|S3|S4|S5", staticBlock!.Text);
        Assert.AreEqual("Override0|A1|10||A4|10", dynamicBlock!.Text);

        Dispatcher.UIThread.Invoke(() => vm.OkCount = 25);
        FlushUiJobs();
        Assert.AreEqual("Override0|A1|25||A4|25", dynamicBlock.Text);

        manager.SetCulture("zh-Hans");
        FlushUiJobs();
        Assert.AreEqual("报告:S0-S1-S2-S3-S4-S5", staticBlock.Text);
        Assert.AreEqual("报告:Override0-A1-25--A4-25", dynamicBlock.Text);

        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    private sealed class BindingNotificationViewModel : INotifyPropertyChanged
    {
        private object? _value = 42;

        public object? Value
        {
            get => _value;
            set
            {
                if (Equals(_value, value))
                    return;
                _value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class CountingTypedTrExtension(ILocalizationScope scope, TestLangKey key)
        : TypedTrExtension<TestLangKey>(key)
    {
        public int ResolveScopeCallCount { get; private set; }

        protected override ILocalizationScope ResolveScope()
        {
            ResolveScopeCallCount++;
            return scope;
        }

        protected override string GetRawKey(TestLangKey key) => "Pair";

        protected override string GetFallback(TestLangKey key) => "{0}:{1}";
    }

    private enum UnregisteredLangKey
    {
        ItemA = 0,
    }

    private sealed class SampleViewModel : INotifyPropertyChanged
    {
        private int _okCount;

        public int OkCount
        {
            get => _okCount;
            set
            {
                if (_okCount == value)
                    return;
                _okCount = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OkCount)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class HeadlessTestApplication : Application
    {
        public override void Initialize()
        {
            // Headless 测试无需加载应用资源字典
        }
    }
}
