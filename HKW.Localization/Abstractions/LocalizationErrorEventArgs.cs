namespace HKW.Localization;

/// <summary>
/// 本地化运行时错误诊断事件参数 (用于捕获资源加载失败, 磁盘读取异常或模板格式化错误)
/// </summary>
public sealed class LocalizationErrorEventArgs : EventArgs
{
    /// <summary>
    /// 发生错误的作用域名称
    /// </summary>
    public string Scope { get; }

    /// <summary>
    /// 错误来源标识 (例如资源名, 文件路径或键名)
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// 错误说明消息
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// 关联的异常对象 (若存在)
    /// </summary>
    public Exception? Exception { get; }

    /// <summary>
    /// 初始化本地化错误事件参数
    /// </summary>
    /// <param name="scope">作用域名称</param>
    /// <param name="source">错误来源标识</param>
    /// <param name="message">错误说明消息</param>
    /// <param name="exception">关联异常对象</param>
    public LocalizationErrorEventArgs(
        string scope,
        string source,
        string message,
        Exception? exception = null
    )
    {
        Scope = scope;
        Source = source;
        Message = message;
        Exception = exception;
    }
}
