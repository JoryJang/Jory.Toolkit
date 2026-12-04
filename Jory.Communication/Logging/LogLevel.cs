namespace Jory.Communication.Logging
{
    /// <summary>
    /// 日志级别，数值递增，宿主可按级别过滤。
    /// </summary>
    public enum LogLevel
    {
        /// <summary>最详细的诊断信息</summary>
        Trace = 0,

        /// <summary>调试信息</summary>
        Debug = 1,

        /// <summary>常规运行信息</summary>
        Info = 2,

        /// <summary>可恢复的异常或异常配置</summary>
        Warn = 3,

        /// <summary>影响当前操作的错误</summary>
        Error = 4,

        /// <summary>影响整体可用性的严重错误</summary>
        Critical = 5
    }
}
