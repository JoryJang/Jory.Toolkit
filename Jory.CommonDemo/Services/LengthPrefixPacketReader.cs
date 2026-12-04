using System;
using System.Collections.Generic;
using Jory.Common;
using Jory.Communication;

namespace Jory.CommonDemo.Services
{
    /// <summary>
    /// 长度前缀分包器：4 字节大端长度头 + 负载，用于演示自定义 <see cref="IPacketReader"/>。
    /// 同一实例只被一个接收循环使用，无需线程安全。
    /// </summary>
    public sealed class LengthPrefixPacketReader : IPacketReader
    {
        private const int HeaderSize = ProtocolCodec.LengthHeaderSize;

        private readonly int _maxFrameSize;
        private byte[] _pending = new byte[1024];
        private int _pendingLength;
        private bool _disposed;

        /// <param name="maxFrameSize">单帧负载上限，超过视为协议错乱并清空缓存</param>
        public LengthPrefixPacketReader(int maxFrameSize = 1024 * 1024)
        {
            if (maxFrameSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrameSize));
            _maxFrameSize = maxFrameSize;
        }

        public int PendingBytes
        {
            get { return _pendingLength; }
        }

        public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
        {
            if (_disposed) return null;
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return null;

            Append(buffer, offset, count);

            List<byte[]> packets = null;
            int consumed = 0;

            while (true)
            {
                int available = _pendingLength - consumed;
                if (available < HeaderSize) break;

                int bodyLength = _pending.ReadBigEndianInt32(consumed);
                if (bodyLength < 0 || bodyLength > _maxFrameSize)
                {
                    // 长度头不可信时不能继续按该长度等待，整段丢弃避免无限缓存
                    consumed = _pendingLength;
                    break;
                }

                if (available - HeaderSize < bodyLength) break;

                byte[] frame = new byte[bodyLength];
                if (bodyLength > 0)
                {
                    Buffer.BlockCopy(_pending, consumed + HeaderSize, frame, 0, bodyLength);
                }

                if (packets == null) packets = new List<byte[]>(4);
                packets.Add(frame);
                consumed += HeaderSize + bodyLength;
            }

            if (consumed > 0) RemoveConsumed(consumed);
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
            int required = _pendingLength + count;
            if (required > _maxFrameSize + HeaderSize)
            {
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
