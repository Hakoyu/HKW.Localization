using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;

[assembly: XmlnsPrefix("https://github.com/Hakoyu/HKW.Localization", "loc")]
[assembly: XmlnsDefinition(
    "https://github.com/Hakoyu/HKW.Localization",
    "HKW.Localization.Avalonia"
)]
[assembly: XmlnsDefinition(
    "https://github.com/Hakoyu/HKW.Localization",
    "HKW.Localization.Avalonia.Extensions"
)]

namespace HKW.Localization.Avalonia;

/// <summary>
/// Avalonia UI 线程调度器实现 (确保跨线程语言切换或外部文件热重载时安全在 UI 线程触发刷新)
/// </summary>
public sealed class AvaloniaLocalizationDispatcher : ILocalizationDispatcher
{
    /// <summary>
    /// 全局共享的 Avalonia UI 线程调度器单例
    /// </summary>
    public static AvaloniaLocalizationDispatcher Instance { get; } = new();

    /// <summary>
    /// 若当前处于 UI 线程则立即执行, 否则投递到 Avalonia UI 线程队列执行
    /// </summary>
    /// <param name="action">待执行的操作委托</param>
    public void Dispatch(Action action)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }
}

/// <summary>
/// Avalonia 本地化宿主初始化入口
/// </summary>
public static class AvaloniaLocalizationHost
{
    /// <summary>
    /// 将 Avalonia UI 线程调度器接入指定的 LocalizationManager (默认接入全局单例)
    /// </summary>
    /// <param name="manager">可选的目标本地化管理器, 为 null 时使用 LocalizationManager.Default</param>
    public static void Initialize(LocalizationManager? manager = null)
    {
        var target = manager ?? LocalizationManager.Default;
        target.Dispatcher = AvaloniaLocalizationDispatcher.Instance;
    }
}

/// <summary>
/// Avalonia 本地化附加行为 (自动根据当前语言元信息同步 RTL FlowDirection, 遵循视觉树生命周期防泄漏)
/// </summary>
public static class LocalizationBehavior
{
    /// <summary>
    /// 启用自动 RTL FlowDirection 同步
    /// </summary>
    public static readonly AttachedProperty<bool> AutoFlowDirectionProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>(
            "AutoFlowDirection",
            typeof(LocalizationBehavior),
            defaultValue: false
        );

    /// <summary>
    /// 可选绑定的 LocalizationManager 实例 (为 null 时默认使用 LocalizationManager.Default)
    /// </summary>
    public static readonly AttachedProperty<LocalizationManager?> ManagerProperty =
        AvaloniaProperty.RegisterAttached<Control, LocalizationManager?>(
            "Manager",
            typeof(LocalizationBehavior),
            defaultValue: null
        );

    private sealed class SubscriptionState
    {
        public LocalizationManager? SubscribedManager;
        public EventHandler<CultureChangedEventArgs>? CultureChangedHandler;
    }

    private static readonly ConditionalWeakTable<Control, SubscriptionState> States = [];

    static LocalizationBehavior()
    {
        AutoFlowDirectionProperty.Changed.AddClassHandler<Control>(OnAutoFlowDirectionChanged);
        ManagerProperty.Changed.AddClassHandler<Control>(OnManagerChanged);
    }

    /// <summary>
    /// 获取控件是否启用自动 RTL FlowDirection 同步
    /// </summary>
    public static bool GetAutoFlowDirection(Control element) =>
        element.GetValue(AutoFlowDirectionProperty);

    /// <summary>
    /// 设置控件是否启用自动 RTL FlowDirection 同步
    /// </summary>
    public static void SetAutoFlowDirection(Control element, bool value) =>
        element.SetValue(AutoFlowDirectionProperty, value);

    /// <summary>
    /// 获取控件绑定的自定义 LocalizationManager 实例
    /// </summary>
    public static LocalizationManager? GetManager(Control element) =>
        element.GetValue(ManagerProperty);

    /// <summary>
    /// 设置控件绑定的自定义 LocalizationManager 实例
    /// </summary>
    public static void SetManager(Control element, LocalizationManager? value) =>
        element.SetValue(ManagerProperty, value);

    private static void OnAutoFlowDirectionChanged(
        Control control,
        AvaloniaPropertyChangedEventArgs e
    )
    {
        if (e.NewValue is true)
        {
            var manager = ResolveManager(control);
            ApplyFlowDirection(control, manager);

            // 防止重复挂接视觉树生命周期事件
            control.AttachedToVisualTree -= OnControlAttached;
            control.DetachedFromVisualTree -= OnControlDetached;
            control.AttachedToVisualTree += OnControlAttached;
            control.DetachedFromVisualTree += OnControlDetached;

            if (control.IsAttachedToVisualTree())
                SubscribeCultureChanged(control, manager);
        }
        else
        {
            control.AttachedToVisualTree -= OnControlAttached;
            control.DetachedFromVisualTree -= OnControlDetached;
            UnsubscribeCultureChanged(control);
        }
    }

    private static void OnManagerChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        if (GetAutoFlowDirection(control) is false)
            return;

        var manager = ResolveManager(control);
        ApplyFlowDirection(control, manager);
        if (control.IsAttachedToVisualTree())
            SubscribeCultureChanged(control, manager);
    }

    private static void OnControlAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control && GetAutoFlowDirection(control))
        {
            var manager = ResolveManager(control);
            ApplyFlowDirection(control, manager);
            SubscribeCultureChanged(control, manager);
        }
    }

    private static void OnControlDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control control)
            UnsubscribeCultureChanged(control);
    }

    private static void SubscribeCultureChanged(Control control, LocalizationManager manager)
    {
        UnsubscribeCultureChanged(control);

        var state = States.GetOrCreateValue(control);

        state.SubscribedManager = manager;
        state.CultureChangedHandler = handler;
        manager.CultureChanged += handler;

        void handler(object? _, CultureChangedEventArgs args) =>
            DispatchApplyFlowDirection(control);
    }

    private static void UnsubscribeCultureChanged(Control control)
    {
        if (States.TryGetValue(control, out var state))
        {
            if (state.SubscribedManager is not null && state.CultureChangedHandler is not null)
            {
                state.SubscribedManager.CultureChanged -= state.CultureChangedHandler;
            }
            state.SubscribedManager = null;
            state.CultureChangedHandler = null;
            States.Remove(control);
        }
    }

    private static LocalizationManager ResolveManager(Control control) =>
        GetManager(control) ?? LocalizationManager.Default;

    private static void ApplyFlowDirection(Control control, LocalizationManager manager)
    {
        var meta = manager.CurrentLanguageMetadata;
        var isRtl = meta?.IsRightToLeft ?? manager.CurrentCultureInfo.TextInfo.IsRightToLeft;
        // 属性首次设置时立即应用当前方向; 后续语言事件由 DispatchApplyFlowDirection 线程封送并实时读取最新状态
        ApplyFlowDirection(control, isRtl);
    }

    private static void DispatchApplyFlowDirection(Control control)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            if (GetAutoFlowDirection(control) && control.IsAttachedToVisualTree())
                ApplyFlowDirection(control, ResolveManager(control));
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (GetAutoFlowDirection(control) && control.IsAttachedToVisualTree())
                    ApplyFlowDirection(control, ResolveManager(control));
            });
        }
    }

    private static void ApplyFlowDirection(Control control, bool isRtl)
    {
        control.FlowDirection = isRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}
