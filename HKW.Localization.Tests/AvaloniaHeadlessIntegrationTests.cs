using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using HKW.Localization.Avalonia;
using HKW.Localization.Avalonia.Extensions;

namespace HKW.Localization.Tests;

[TestClass]
public sealed class AvaloniaHeadlessIntegrationTests
{
    private static readonly object SetupLock = new();

    [ClassInitialize]
    public static void InitializeHeadless(TestContext context)
    {
        lock (SetupLock)
        {
            if (Application.Current is null)
            {
                AppBuilder
                    .Configure<HeadlessTestApplication>()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                    .SetupWithoutStarting();
            }
        }
    }

    [TestMethod]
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
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual(FlowDirection.LeftToRight, border.FlowDirection);

        Dispatcher.UIThread.Invoke(() => window!.Close());
        manager.SetCulture("ar-SA");
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual(FlowDirection.LeftToRight, border.FlowDirection);
    }

    [TestMethod]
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
        Assert.HasCount(3, multiBinding.Bindings);

        Window? window = null;
        TextBlock? textBlock = null;
        Dispatcher.UIThread.Invoke(() =>
        {
            textBlock = new TextBlock();
            textBlock.Bind(TextBlock.TextProperty, multiBinding);
            window = new Window { Content = textBlock };
            window.Show();
        });
        Dispatcher.UIThread.RunJobs();

        Assert.AreEqual("成功  / 失败 4", textBlock!.Text);
        manager.SetCulture("en-US");
        Dispatcher.UIThread.RunJobs();
        Assert.AreEqual("Success  / Fail 4", textBlock.Text);

        Dispatcher.UIThread.Invoke(() => window!.Close());
    }

    [TestMethod]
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

            Dispatcher.UIThread.Invoke(() =>
            {
                panel = AvaloniaRuntimeXamlLoader.Parse<StackPanel>(xaml);
                panel.DataContext = new SampleViewModel { OkCount = 3 };
                enumText = panel.FindControl<TextBlock>("EnumText");
                typedText = panel.FindControl<TextBlock>("TypedText");
                argText = panel.FindControl<TextBlock>("StaticAndDynamicArgText");
                window = new Window { Content = panel };
                window.Show();
            });
            Dispatcher.UIThread.RunJobs();

            Assert.AreEqual(FlowDirection.LeftToRight, panel!.FlowDirection);
            Assert.AreEqual("保存", enumText!.Text);
            Assert.AreEqual("保存", typedText!.Text);
            Assert.AreEqual("成功 3 / 失败 9", argText!.Text);

            LocalizationManager.Default.SetCulture("ar-SA");
            Dispatcher.UIThread.RunJobs();

            Assert.AreEqual(FlowDirection.RightToLeft, panel.FlowDirection);
            Assert.AreEqual("حفظ", enumText.Text);
            Assert.AreEqual("حفظ", typedText.Text);
            Assert.AreEqual("نجاح 3 / فشل 9", argText.Text);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            LocalizationManager.Default.UnregisterProvider(provider);
            LocalizationManager.Default.SetCulture(previousCulture, forceReload: true);
        }
    }

    [TestMethod]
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
            Dispatcher.UIThread.RunJobs();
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
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            Assert.IsTrue(
                updated.IsSet,
                "Expected Manager.CultureChanged after hot-reload modifies $meta.isRtl."
            );
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(FlowDirection.RightToLeft, border.FlowDirection);

            Dispatcher.UIThread.Invoke(() => window!.Close());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    private sealed class SampleViewModel
    {
        public int OkCount { get; set; }
    }

    private sealed class HeadlessTestApplication : Application
    {
        public override void Initialize()
        {
            // Headless tests do not load an application resource dictionary.
        }
    }
}
