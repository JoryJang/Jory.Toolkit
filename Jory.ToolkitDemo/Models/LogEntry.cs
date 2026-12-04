using System;

namespace Jory.ToolkitDemo.Models
{
    /// <summary>一条界面日志记录；Level 取值 DEBUG/INFO/WARN/ERROR。</summary>
    public sealed class LogEntry
    {
        public LogEntry(DateTime time, string level, string source, string message)
        {
            Time = time;
            Level = level;
            Source = source ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public DateTime Time { get; }

        public string TimeText
        {
            get { return Time.ToString("HH:mm:ss.fff"); }
        }

        public string Level { get; }

        public string Source { get; }

        public string Message { get; }
    }
}
