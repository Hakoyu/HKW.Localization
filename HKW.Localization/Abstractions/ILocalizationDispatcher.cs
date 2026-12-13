namespace HKW.Localization;

/// <summary>
/// 跨线程通知调度器接口 (用于 UI 框架封送到 UI 线程)
/// </summary>
public interface ILocalizationDispatcher
{
    /// <summary>
    /// 在目标线程上执行操作
    /// </summary>
    void Dispatch(Action action);
}
