using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.Log;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// 日志中枢：同时写入 NLog（文件/控制台）与界面集合。
    /// 界面集合只在 UI 线程变更，非 UI 线程调用自动调度。
    /// </summary>
    public sealed class LogHub : PropertyChangedModel
    {
        public const int MaxEntries = 800;

        private readonly ObservableCollection<LogEntry> _entries = new ObservableCollection<LogEntry>();
        private readonly object _sync = new object();

        private int _warningCount;
        private int _errorCount;

        public LogHub()
        {
            Entries = new ReadOnlyObservableCollection<LogEntry>(_entries);
        }

        public ReadOnlyObservableCollection<LogEntry> Entries { get; }

        public int WarningCount
        {
            get { return _warningCount; }
        }

        public int ErrorCount
        {
            get { return _errorCount; }
        }

        public event Action<LogEntry> EntryAdded;

        public void Debug(string source, string message)
        {
            Write("DEBUG", source, message);
        }

        public void Info(string source, string message)
        {
            Write("INFO", source, message);
        }

        public void Warn(string source, string message)
        {
            Write("WARN", source, message);
        }

        public void Error(string source, string message)
        {
            Write("ERROR", source, message);
        }

        public void Error(string source, string message, Exception ex)
        {
            Write("ERROR", source, message + "：" + ex.Message);

            if (ex != null)
            {
                NLogger.WriteError("{0} {1}", source, ex.ToString());
            }
        }

        /// <summary>清空界面日志集合；NLog 文件日志不受影响。</summary>
        public void Clear()
        {
            Dispatcher dispatcher = GetDispatcher();
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                _entries.Clear();
                _warningCount = 0;
                _errorCount = 0;
                OnPropertyChanged("WarningCount");
                OnPropertyChanged("ErrorCount");
                return;
            }

            dispatcher.BeginInvoke(new Action(Clear));
        }

        /// <summary>
        /// 把当前界面日志导出为文本文件，返回文件路径与字节数。
        /// 使用 Jory.Common 的目录/文件辅助类完成落盘。
        /// </summary>
        public string ExportToFile(out long fileSize)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DemoLogs");
            Functions.EnsureDirectory(dir);

            string path = Path.Combine(dir, "log-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");

            // 整份导出需覆盖写；FileHelper.WriteFile 为按行追加语义，故用 DirectoryHelper.WriteText
            DirectoryHelper.WriteText(path, BuildExportText(), Encoding.UTF8);
            fileSize = DirectoryHelper.GetFileSize(path);
            return path;
        }

        private string BuildExportText()
        {
            var builder = new StringBuilder();
            builder.AppendLine("Jory.ToolkitDemo 运行日志");
            builder.AppendLine("导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            builder.AppendLine(new string('-', 80));

            foreach (LogEntry entry in _entries)
            {
                builder.AppendFormat("{0} [{1}] {2} {3}{4}",
                    entry.TimeText, entry.Level, entry.Source, entry.Message, Environment.NewLine);
            }

            return builder.ToString();
        }

        private void Write(string level, string source, string message)
        {
            string text = string.Format("{0} - {1}", source, message);

            switch (level)
            {
                case "DEBUG":
                    NLogger.WriteDebug("{0}", text);
                    break;
                case "WARN":
                    NLogger.WriteWarn("{0}", text);
                    break;
                case "ERROR":
                    NLogger.WriteError("{0}", text);
                    break;
                default:
                    NLogger.WriteInfo("{0}", text);
                    break;
            }

            var entry = new LogEntry(DateTime.Now, level, source, message);
            Dispatcher dispatcher = GetDispatcher();

            if (dispatcher == null || dispatcher.CheckAccess())
            {
                Push(entry);
            }
            else
            {
                dispatcher.BeginInvoke(new Action<LogEntry>(Push), entry);
            }
        }

        private void Push(LogEntry entry)
        {
            lock (_sync)
            {
                _entries.Add(entry);
                while (_entries.Count > MaxEntries) _entries.RemoveAt(0);

                if (entry.Level == "WARN")
                {
                    _warningCount++;
                    OnPropertyChanged("WarningCount");
                }
                else if (entry.Level == "ERROR")
                {
                    _errorCount++;
                    OnPropertyChanged("ErrorCount");
                }
            }

            var handler = EntryAdded;
            if (handler != null) handler(entry);
        }

        private static Dispatcher GetDispatcher()
        {
            Application app = Application.Current;
            return app == null ? null : app.Dispatcher;
        }
    }
}
