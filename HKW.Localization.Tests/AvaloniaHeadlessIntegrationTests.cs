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

    private sealed class HeadlessTestApplication : Application
    {
        public override void Initialize()
        {
            // Headless tests do not load an application resource dictionary.
        }
    }
}
