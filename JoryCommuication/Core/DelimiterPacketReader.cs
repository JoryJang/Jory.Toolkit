using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Jory.Communication
{
    /// <summary>
    /// 按单字节分隔符分包，适用于以固定字节（\n、\r、0x03 等）作为帧边界的协议。
    /// 半包数据缓存在内部，超过 MaxFrameSize 时丢弃并重置缓存。
    /// </summary>
    public sealed class DelimiterPacketReader : IPacketReader
    {
        private readonly byte _delimiter;
        private readonly bool _includeDelimiter;
        private readonly int _maxFrameSize;

        private byte[] _pending = new byte[512];
        private int _pendingLength;
        private bool _disposed;

        /// <param name="delimiter">分隔符字节，默认 0x0A</param>
        /// <param name="includeDelimiter">返回的包是否包含分隔符</param>
        /// <param name="maxFrameSize">单包上限字节数，超限丢弃缓存</param>
        public DelimiterPacketReader(byte delimiter = (byte)'\n', bool includeDelimiter = false, int maxFrameSize = 1024 * 1024)
        {
            if (maxFrameSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrameSize));

            _delimiter = delimiter;
            _includeDelimiter = includeDelimiter;
            _maxFrameSize = maxFrameSize;
        }

        /// <summary>当前缓存的半包字节数</summary>
        public int PendingBytes => _pendingLength;

        public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
        {
            if (_disposed) return null;
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return null;

            Append(buffer, offset, count);

            List<byte[]> packets = null;
            int frameStart = 0;

            for (int i = 0; i < _pendingLength; i++)
            {
                if (_pending[i] != _delimiter) continue;

                int frameEnd = _includeDelimiter ? i + 1 : i;
                int length = frameEnd - frameStart;
                if (length > 0)
                {
                    if (packets == null) packets = new List<byte[]>(4);
                    byte[] frame = new byte[length];
                    Buffer.BlockCopy(_pending, frameStart, frame, 0, length);
                    packets.Add(frame);
                }

                frameStart = i + 1;
            }

            if (frameStart > 0) RemoveConsumed(frameStart);
            return packets;
        }

        public void Reset()
        {
            _pendingLength = 0;
        }

        public void Dispose()
        {
            _disposed = true;
            _pending = new byte[0];
            _pendingLength = 0;
        }

        private void Append(byte[] buffer, int offset, int count)
        {
            if (_pendingLength + count > _maxFrameSize)
            {
                Trace.TraceWarning(
                    "分包缓存超过上限 {0} 字节，丢弃已缓存的 {1} 字节。",
                    _maxFrameSize,
                    _pendingLength);
                _pendingLength = 0;
            }

            EnsureCapacity(_pendingLength + count);
            Buffer.BlockCopy(buffer, offset, _pending, _pendingLength, count);
            _pendingLength += count;
        }

        private void EnsureCapacity(int required)
        {
            if (_pending.Length >= required) return;

            int size = _pending.Length;
            while (size < required) size *= 2;

            byte[] resized = new byte[size];
            if (_pendingLength > 0) Buffer.BlockCopy(_pending, 0, resized, 0, _pendingLength);
            _pending = resized;
        }

        private void RemoveConsumed(int consumed)
        {
            int remaining = _pendingLength - consumed;
            if (remaining > 0)
            {
                Buffer.BlockCopy(_pending, consumed, _pending, 0, remaining);
            }

            _pendingLength = remaining;
        }
    }
}
