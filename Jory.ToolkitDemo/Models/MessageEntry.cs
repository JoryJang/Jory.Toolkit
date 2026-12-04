using System;
using System.Text;
using Jory.Common;

namespace Jory.ToolkitDemo.Models
{
    /// <summary>
    /// 一条收发记录：时间、方向、对端、可读内容预览与十六进制明细。
    /// 由 <see cref="ViewModels.TransportViewModelBase.LogFrame"/> 统一生成，界面按行渲染。
    /// </summary>
    public sealed class MessageEntry
    {
        public MessageEntry(DateTime time, string direction, string peer, byte[] payload)
        {
            Time = time;
            Direction = direction ?? string.Empty;
            Peer = string.IsNullOrEmpty(peer) ? "-" : peer;
            Length = payload == null ? 0 : payload.Length;
            Hex = Length == 0 ? "<空>" : payload.ToHexString(" ");
            Preview = BuildPreview(payload);
        }

        /// <summary>记录时间</summary>
        public DateTime Time { get; }

        /// <summary>界面显示的时间，精确到毫秒</summary>
        public string TimeText
        {
            get { return Time.ToString("HH:mm:ss.fff"); }
        }

        /// <summary>方向标记，约定 TX 开头为发送，其余为接收</summary>
        public string Direction { get; }

        /// <summary>是否为发送方向</summary>
        public bool IsSend
        {
            get { return Direction.StartsWith("TX", StringComparison.Ordinal); }
        }

        /// <summary>界面显示的方向文案，如“→ 发送”“← 接收”“→ 回显”</summary>
        public string DirectionText
        {
            get
            {
                string arrow = IsSend ? "→ " : "← ";
                string tag = ExtractTag(Direction);

                if (tag == null) return arrow + (IsSend ? "发送" : "接收");

                switch (tag)
                {
                    case "ECHO":
                        return arrow + "回显";
                    case "RAW":
                        return arrow + "原始块";
                    case "PING":
                        return arrow + "Ping";
                    default:
                        return arrow + tag;
                }
            }
        }

        /// <summary>对端端点或会话标识</summary>
        public string Peer { get; }

        /// <summary>可读文本预览；二进制内容回退为提示文案</summary>
        public string Preview { get; }

        /// <summary>十六进制明细，作为预览的悬停提示</summary>
        public string Hex { get; }

        /// <summary>负载字节数</summary>
        public int Length { get; }

        /// <summary>界面显示的字节数</summary>
        public string LengthText
        {
            get { return Length + " B"; }
        }

        /// <summary>取出括号内的方向标签，如 TX(ECHO) 返回 ECHO。</summary>
        private static string ExtractTag(string direction)
        {
            int open = direction.IndexOf('(');
            if (open < 0) return null;

            int close = direction.IndexOf(')', open);
            if (close <= open) return null;

            return direction.Substring(open + 1, close - open - 1);
        }

        /// <summary>
        /// 生成单行文本预览：可打印内容原样展示并转义换行，含控制字符则视为二进制。
        /// </summary>
        private static string BuildPreview(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return "<空>";

            string text = Encoding.UTF8.GetString(payload);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r' || c == '\n' || c == '\t') continue;
                if (char.IsControl(c) || c == '\uFFFD') return "<二进制 " + payload.Length + " 字节，悬停查看 HEX>";
            }

            return text.Replace("\r", "\\r").Replace("\n", "\\n").Trim();
        }
    }
}
