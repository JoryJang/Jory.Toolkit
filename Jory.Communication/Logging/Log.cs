using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace Jory.Communication.Logging
{
    // CategoryLogger 内部有同名方法 Log，这里用别名避免与静态门面混淆
    using LogFacade = Jory.Communication.Logging.Log;

    /// <summary>
    /// 日志门面：进程级工厂入口与按分类缓存的日志器。
    /// 默认输出到 <see cref="Trace"/>，宿主可在使用库之前替换 <see cref="Factory"/> 接入自己的日志体系。
    /// </summary>
    /// <remarks>
    /// <para>切换工厂后无需重启或刷新缓存：<see cref="CategoryLogger"/> 会在版本变化时重新向新工厂取日志器。</para>
    /// <para>日志写失败不会影响通信流程，异常在门面层被吞掉。</para>
    /// </remarks>
    public static class Log
    {
        /// <summary>分类名到日志器代理的缓存，分类名区分大小写</summary>
        private static readonly ConcurrentDictionary<string, ILogger> Cache =
            new ConcurrentDictionary<string, ILogger>(StringComparer.Ordinal);

        /// <summary>当前工厂，默认 Trace 实现</summary>
        private static ILoggerFactory _factory = TraceLoggerFactory.Instance;

        /// <summary>工厂版本号，切换时递增，驱动已缓存代理重新解析</summary>
        private static int _version = 1;

        /// <summary>
        /// 当前日志工厂。赋 null 表示恢复默认 Trace 输出。
        /// 建议在创建任何通信对象之前设置。
        /// </summary>
        public static ILoggerFactory Factory
        {
            get { return Volatile.Read(ref _factory); }
            set
            {
                Volatile.Write(ref _factory, value ?? TraceLoggerFactory.Instance);
                Interlocked.Increment(ref _version);
            }
        }

        /// <summary>当前工厂版本号</summary>
        internal static int Version
        {
            get { return Volatile.Read(ref _version); }
        }

        /// <summary>向当前工厂索取日志器</summary>
        /// <param name="name">分类名</param>
        /// <returns>工厂创建的日志器</returns>
        internal static ILogger CreateLogger(string name)
        {
            return Factory.CreateLogger(name);
        }

        /// <summary>获取指定分类名的日志器，同一分类返回同一代理实例</summary>
        /// <param name="categoryName">分类名，不能为空</param>
        /// <returns>日志器代理</returns>
        /// <exception cref="ArgumentNullException"><paramref name="categoryName"/> 为 null</exception>
        public static ILogger GetLogger(string categoryName)
        {
            if (categoryName == null) throw new ArgumentNullException(nameof(categoryName));

            return Cache.GetOrAdd(categoryName, name => new CategoryLogger(name));
        }

        /// <summary>以类型全名作为分类名获取日志器</summary>
        /// <param name="type">目标类型，不能为空</param>
        /// <returns>日志器代理</returns>
        /// <exception cref="ArgumentNullException"><paramref name="type"/> 为 null</exception>
        public static ILogger GetLogger(Type type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));

            return GetLogger(type.FullName);
        }

        /// <summary>以类型全名作为分类名获取日志器</summary>
        /// <param name="type">目标类型，不能为空</param>
        /// <returns>日志器代理</returns>
        /// <exception cref="ArgumentNullException"><paramref name="type"/> 为 null</exception>
        public static ILogger For(Type type)
        {
            return GetLogger(type);
        }

        /// <summary>以泛型类型全名作为分类名获取日志器</summary>
        /// <typeparam name="T">目标类型</typeparam>
        /// <returns>日志器代理</returns>
        public static ILogger For<T>()
        {
            return GetLogger(typeof(T));
        }
    }

    /// <summary>
    /// 分类日志器代理：持有分类名，工厂切换后自动重新解析，避免静态字段缓存旧实现。
    /// </summary>
    internal sealed class CategoryLogger : ILogger
    {
        /// <summary>分类名</summary>
        private readonly string _name;

        /// <summary>最近一次解析得到的实际日志器</summary>
        private ILogger _inner;

        /// <summary>解析时的工厂版本号</summary>
        private int _version;

        /// <summary>创建代理并完成首次解析</summary>
        /// <param name="name">分类名</param>
        internal CategoryLogger(string name)
        {
            _name = name;
            _inner = LogFacade.CreateLogger(name);
            _version = LogFacade.Version;
        }

        /// <summary>按当前工厂判断级别是否启用</summary>
        /// <param name="level">日志级别</param>
        /// <returns>启用时为 true</returns>
        public bool IsEnabled(LogLevel level)
        {
            return Current().IsEnabled(level);
        }

        /// <summary>转发到当前工厂创建的日志器</summary>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常，可为 null</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public void Log(LogLevel level, Exception exception, string message, params object[] args)
        {
            Current().Log(level, exception, message, args);
        }

        /// <summary>工厂版本已变化时重新解析，否则返回缓存实例</summary>
        /// <returns>实际日志器</returns>
        private ILogger Current()
        {
            int version = LogFacade.Version;
            if (version == _version) return _inner;

            ILogger resolved = LogFacade.CreateLogger(_name);
            _inner = resolved;
            Volatile.Write(ref _version, version);
            return resolved;
        }
    }

    /// <summary>
    /// 默认日志工厂：为每个分类创建输出到 <see cref="Trace"/> 的日志器。
    /// </summary>
    public sealed class TraceLoggerFactory : ILoggerFactory
    {
        /// <summary>共享实例</summary>
        public static readonly TraceLoggerFactory Instance = new TraceLoggerFactory();

        private TraceLoggerFactory()
        {
        }

        /// <summary>创建 Trace 日志器</summary>
        /// <param name="categoryName">分类名</param>
        /// <returns>Trace 日志器</returns>
        public ILogger CreateLogger(string categoryName)
        {
            return new TraceLogger(categoryName);
        }
    }

    /// <summary>
    /// 输出到 <see cref="Trace"/> 的默认日志器，行为与改造前一致，便于零配置迁移。
    /// </summary>
    public sealed class TraceLogger : ILogger
    {
        /// <summary>分类名前缀，便于在 Trace 输出中识别来源</summary>
        private readonly string _prefix;

        /// <summary>创建 Trace 日志器</summary>
        /// <param name="categoryName">分类名，为 null 时使用库名</param>
        public TraceLogger(string categoryName)
        {
            _prefix = "[" + (categoryName ?? "Jory.Communication") + "] ";
        }

        /// <summary>Trace 监听器自身的开关决定是否输出，此处恒为 true</summary>
        /// <param name="level">日志级别</param>
        /// <returns>恒为 true</returns>
        public bool IsEnabled(LogLevel level)
        {
            return true;
        }

        /// <summary>格式化后按级别写入 Trace</summary>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常，可为 null</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public void Log(LogLevel level, Exception exception, string message, params object[] args)
        {
            try
            {
                string text = args == null || args.Length == 0
                    ? message
                    : string.Format(CultureInfo.InvariantCulture, message, args);

                string line = _prefix + text;
                if (exception != null) line = line + Environment.NewLine + exception;

                switch (level)
                {
                    case LogLevel.Trace:
                    case LogLevel.Debug:
                        Trace.WriteLine(line);
                        break;

                    case LogLevel.Info:
                        Trace.TraceInformation(line);
                        break;

                    case LogLevel.Warn:
                        Trace.TraceWarning(line);
                        break;

                    default:
                        Trace.TraceError(line);
                        break;
                }
            }
            catch (Exception)
            {
                // 日志写入失败不影响通信流程
            }
        }
    }

    /// <summary>
    /// 丢弃全部日志的实现，用于关闭日志或测试。
    /// </summary>
    public sealed class NullLogger : ILogger
    {
        /// <summary>共享实例</summary>
        public static readonly NullLogger Instance = new NullLogger();

        private NullLogger()
        {
        }

        /// <summary>恒为 false</summary>
        /// <param name="level">日志级别</param>
        /// <returns>false</returns>
        public bool IsEnabled(LogLevel level)
        {
            return false;
        }

        /// <summary>不做任何处理</summary>
        /// <param name="level">日志级别</param>
        /// <param name="exception">关联异常</param>
        /// <param name="message">消息模板</param>
        /// <param name="args">模板参数</param>
        public void Log(LogLevel level, Exception exception, string message, params object[] args)
        {
        }
    }
}
