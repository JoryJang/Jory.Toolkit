using System;

namespace Jory.Communication.Logging
{
    /// <summary>
    /// 日志器扩展：按级别写入，未启用时不格式化消息。库内统一使用这些方法。
    /// </summary>
    public static class LoggerExtensions
    {
        /// <summary>写入 Trace 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Trace(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Trace, null, message, args);
        }

        /// <summary>写入带异常的 Trace 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="exception">关联异常</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Trace(this ILogger logger, Exception exception, string message, params object[] args)
        {
            Write(logger, LogLevel.Trace, exception, message, args);
        }

        /// <summary>写入 Debug 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Debug(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Debug, null, message, args);
        }

        /// <summary>写入 Info 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Info(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Info, null, message, args);
        }

        /// <summary>写入 Warn 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Warn(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Warn, null, message, args);
        }

        /// <summary>写入带异常的 Warn 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="exception">关联异常</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Warn(this ILogger logger, Exception exception, string message, params object[] args)
        {
            Write(logger, LogLevel.Warn, exception, message, args);
        }

        /// <summary>写入 Error 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Error(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Error, null, message, args);
        }

        /// <summary>写入带异常的 Error 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="exception">关联异常</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Error(this ILogger logger, Exception exception, string message, params object[] args)
        {
            Write(logger, LogLevel.Error, exception, message, args);
        }

        /// <summary>写入 Critical 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Critical(this ILogger logger, string message, params object[] args)
        {
            Write(logger, LogLevel.Critical, null, message, args);
        }

        /// <summary>写入带异常的 Critical 级别日志</summary>
        /// <param name="logger">目标日志器</param>
        /// <param name="exception">关联异常</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public static void Critical(this ILogger logger, Exception exception, string message, params object[] args)
        {
            Write(logger, LogLevel.Critical, exception, message, args);
        }

        /// <summary>级别启用时交给实现方写入，任何日志异常都被吞掉</summary>
        /// <param name="logger">目标日志器，可为 null</param>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常，可为 null</param>
        /// <param name="message">消息模板，为 null 时忽略</param>
        /// <param name="args">模板参数</param>
        private static void Write(ILogger logger, LogLevel level, Exception exception, string message, object[] args)
        {
            if (logger == null || message == null || !logger.IsEnabled(level)) return;

            try
            {
                logger.Log(level, exception, message, args);
            }
            catch (Exception)
            {
                // 宿主日志实现异常不影响通信流程
            }
        }
    }
}
