using System;
using System.Collections.Generic;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.Communication;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// 协议编解码：统一处理三种分包方式的封帧与分包器创建。
    /// 文本行模式追加 0x0A；长度前缀模式追加 4 字节大端长度头（<see cref="Functions.ToBigEndianBytes(int)"/> 即为大端）。
    /// </summary>
    /// <remarks>
    /// 长度前缀分包器直接复用库内实现，只需把字节序指定为大端、长度只表示负载长度，
    /// 不再需要在 Demo 里维护一份自定义 <see cref="IPacketReader"/>。
    /// </remarks>
    public sealed class ProtocolCodec
    {
        public const byte LineDelimiter = (byte)'\n';

        public const int LengthHeaderSize = 4;

        /// <summary>按模式创建分包器；Raw 返回 null 表示不分包。</summary>
        public IPacketReader CreatePacketReader(ProtocolMode mode)
        {
            switch (mode)
            {
                case ProtocolMode.Line:
                    return new DelimiterPacketReader(LineDelimiter, false);
                case ProtocolMode.LengthPrefix:
                    // 4 字节大端长度头，长度只表示负载长度（不含前缀）
                    return new LengthPrefixPacketReader(LengthHeaderSize, false, false);
                default:
                    return null;
            }
        }

        /// <summary>把业务负载封装为线上字节；Raw 原样返回。</summary>
        public byte[] Encode(ProtocolMode mode, byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));

            switch (mode)
            {
                case ProtocolMode.Line:
                {
                    byte[] frame = new byte[payload.Length + 1];
                    Buffer.BlockCopy(payload, 0, frame, 0, payload.Length);
                    frame[payload.Length] = LineDelimiter;
                    return frame;
                }
                case ProtocolMode.LengthPrefix:
                {
                    byte[] header = Functions.ToBigEndianBytes(payload.Length);
                    byte[] frame = new byte[header.Length + payload.Length];
                    Buffer.BlockCopy(header, 0, frame, 0, header.Length);
                    Buffer.BlockCopy(payload, 0, frame, header.Length, payload.Length);
                    return frame;
                }
                default:
                    return payload;
            }
        }

        /// <summary>把界面输入转换为负载字节；hex 为 true 时按十六进制解析。</summary>
        public static byte[] ParseInput(string text, bool hex)
        {
            if (string.IsNullOrEmpty(text)) return new byte[0];
            return hex ? Functions.HexToBytes(text) : System.Text.Encoding.UTF8.GetBytes(text);
        }

        /// <summary>日志用描述：十六进制 + 可见文本。</summary>
        public static string Describe(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return "<空>";

            string hex = payload.ToHexString(" ");
            string text = System.Text.Encoding.UTF8.GetString(payload)
                .Replace("\r", "\\r")
                .Replace("\n", "\\n");
            return string.Format("{0} 字节 [{1}] \"{2}\"", payload.Length, hex, text);
        }
    }
}
