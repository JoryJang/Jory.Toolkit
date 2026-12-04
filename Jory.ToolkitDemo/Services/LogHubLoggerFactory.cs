using System;
using Jory.Communication.Logging;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// 通信库日志适配器：把 <see cref="ILoggerFactory"/> 桥接到界面日志中枢。
    /// </summary>
    /// <remarks>
    /// 重构后的 Communication 只依赖自己的 <see cref="ILogger"/> 抽象（默认写 Trace），
    /// 宿主在创建通信对象之前给 <see cref="Log.Factory"/> 赋值即可接入任意日志体系；
    /// 这里演示接入 Demo 的 <see cref="LogHub"/>，库内日志与面板日志会汇总到同一处。
    /// </remarks>
    public sealed class LogHubLoggerFactory : ILoggerFactory
    {
        private readonly LogHub _hub;

        /// <param name="hub">界面日志中枢</param>
        /// <exception cref="ArgumentNullException"><paramref name="hub"/> 为 null</exception>
        public LogHubLoggerFactory(LogHub hub)
        {
            if (hub == null) throw new ArgumentNullException(nameof(hub));
            _hub = hub;
        }

        /// <summary>按分类名创建日志器；分类名通常是库内的完整类型名，界面只显示短名。</summary>
        /// <param name="categoryName">分类名</param>
        /// <returns>日志器实例</returns>
        public ILogger CreateLogger(string categoryName)
        {
            return new LogHubLogger(_hub, ShortName(categoryName));
        }

        /// <summary>取类型名最后一段，避免日志来源列过长。</summary>
        private static string ShortName(string categoryName)
        {
            if (string.IsNullOrEmpty(categoryName)) return "Communication";

            int index = categoryName.LastIndexOf('.');
            return index < 0 || index == categoryName.Length - 1 ? categoryName : categoryName.Substring(index + 1);
        }
    }

    /// <summary>把库内日志写入 <see cref="LogHub"/>，级别映射到界面日志级别。</summary>
    internal sealed class LogHubLogger : ILogger
    {
        private readonly LogHub _hub;
        private readonly string _category;

        internal LogHubLogger(LogHub hub, string category)
        {
            _hub = hub;
            _category = category;
        }

        /// <summary>界面日志不过滤级别，一律接收。</summary>
        /// <param name="level">日志级别</param>
        /// <returns>恒为 true</returns>
        public bool IsEnabled(LogLevel level)
        {
            return true;
        }

        /// <summary>按级别写入界面日志；模板格式化失败时退化为原始模板，不影响通信流程。</summary>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常，可为 null</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public void Log(LogLevel level, Exception exception, string message, params object[] args)
        {
            string text;
            try
            {
                text = args == null || args.Length == 0 ? message : string.Format(message, args);
            }
            catch (FormatException)
            {
                text = message;
            }

            if (exception != null) text += "：" + exception.Message;

            switch (level)
            {
                case LogLevel.Trace:
                case LogLevel.Debug:
                    _hub.Debug(_category, text);
                    break;

                case LogLevel.Warn:
                    _hub.Warn(_category, text);
                    break;

                case LogLevel.Error:
                case LogLevel.Critical:
                    _hub.Error(_category, text);
                    break;

                default:
                    _hub.Info(_category, text);
                    break;
            }
        }
    }
}
