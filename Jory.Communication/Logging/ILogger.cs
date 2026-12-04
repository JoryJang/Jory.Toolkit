using System;

namespace Jory.Communication.Logging
{
    /// <summary>
    /// 库内日志接口，与具体日志框架解耦。宿主通过 <see cref="Log.Factory"/> 注入实现即可接入
    /// NLog、log4net、Microsoft.Extensions.Logging 等体系。
    /// </summary>
    /// <remarks>
    /// <para>实现方需保证线程安全，库会从多个收发线程调用。</para>
    /// <para>
    /// NLog 适配示例（宿主侧，不进入库）：
    /// <code>
    /// Log.Factory = new NLogLoggerFactory();
    ///
    /// sealed class NLogLoggerFactory : ILoggerFactory
    /// {
    ///     public ILogger CreateLogger(string categoryName) =&gt;
    ///         new NLogLogger(NLog.LogManager.GetLogger(categoryName));
    /// }
    ///
    /// sealed class NLogLogger : ILogger
    /// {
    ///     private readonly NLog.ILogger _logger;
    ///     public NLogLogger(NLog.ILogger logger) { _logger = logger; }
    ///     public bool IsEnabled(LogLevel level) =&gt; _logger.IsEnabled(ToNLog(level));
    ///     public void Log(LogLevel level, Exception exception, string message, params object[] args)
    ///         =&gt; _logger.Log(ToNLog(level), exception, message, args);
    /// }
    /// </code>
    /// </para>
    /// </remarks>
    public interface ILogger
    {
        /// <summary>指定级别是否会被输出，用于在格式化前短路</summary>
        /// <param name="level">日志级别</param>
        /// <returns>会输出时为 true</returns>
        bool IsEnabled(LogLevel level);

        /// <summary>写入一条日志</summary>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常，可为 null</param>
        /// <param name="message">消息模板，占位符采用 <see cref="string.Format(string, object[])"/> 语法</param>
        /// <param name="args">模板参数，可为 null 或空</param>
        void Log(LogLevel level, Exception exception, string message, params object[] args);
    }

    /// <summary>
    /// 按分类名创建日志器的工厂，宿主实现后赋给 <see cref="Log.Factory"/>。
    /// </summary>
    public interface ILoggerFactory
    {
        /// <summary>获取或创建指定分类的日志器</summary>
        /// <param name="categoryName">分类名，库内使用完整类型名</param>
        /// <returns>日志器实例</returns>
        ILogger CreateLogger(string categoryName);
    }
}
