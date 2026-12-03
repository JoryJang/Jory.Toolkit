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
        /// <summary>帧边界字节，与输入流中该字节做逐字节比较</summary>
        private readonly byte _delimiter;

        /// <summary>为 true 时返回的包保留末尾分隔符；为 false 时剔除</summary>
        private readonly bool _includeDelimiter;

        /// <summary>单包字节数上限，超限时丢弃整个缓存，取值由构造函数校验为正数</summary>
        private readonly int _maxFrameSize;

        /// <summary>半包缓存，容量按需倍增，初始 512 字节</summary>
        private byte[] _pending = new byte[512];

        /// <summary>_pending 中有效字节数，数据从下标 0 连续存放</summary>
        private int _pendingLength;

        /// <summary>是否已释放，为 true 后 TryReadPackets 直接返回 null</summary>
        private bool _disposed;

        /// <param name="delimiter">分隔符字节，默认 0x0A</param>
        /// <param name="includeDelimiter">返回的包是否包含分隔符</param>
        /// <param name="maxFrameSize">单包上限字节数，超限丢弃缓存</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxFrameSize"/> 小于等于 0</exception>
        public DelimiterPacketReader(byte delimiter = (byte)'\n', bool includeDelimiter = false, int maxFrameSize = 1024 * 1024)
        {
            if (maxFrameSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrameSize));

            _delimiter = delimiter;
            _includeDelimiter = includeDelimiter;
            _maxFrameSize = maxFrameSize;
        }

        /// <summary>当前缓存的半包字节数</summary>
        public int PendingBytes => _pendingLength;

        /// <summary>
        /// 追加本次接收数据后扫描分隔符，每命中一个分隔符切出一个包。
        /// 零长度帧（相邻分隔符）不产出包，直接跳过。
        /// </summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次切出的完整包；未切出时为 null</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 或 <paramref name="count"/> 越界</exception>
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

        /// <summary>丢弃已缓存的半包数据，保留配置</summary>
        public void Reset()
        {
            _pendingLength = 0;
        }

        /// <summary>释放缓存并把实例标记为不可用，重复调用无副作用</summary>
        public void Dispose()
        {
            _disposed = true;
            _pending = new byte[0];
            _pendingLength = 0;
        }

        /// <summary>
        /// 把新数据追加到半包缓存尾部，必要时扩容。
        /// 追加后总长度超过 _maxFrameSize 时先丢弃旧缓存，再容纳本次数据。
        /// </summary>
        /// <param name="buffer">源缓冲区</param>
        /// <param name="offset">源起始偏移</param>
        /// <param name="count">复制字节数</param>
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

        /// <summary>把缓存容量翻倍至不小于 required，保留已有半包数据</summary>
        /// <param name="required">所需最小容量</param>
        private void EnsureCapacity(int required)
        {
            if (_pending.Length >= required) return;

            int size = _pending.Length;
            while (size < required) size *= 2;

            byte[] resized = new byte[size];
            if (_pendingLength > 0) Buffer.BlockCopy(_pending, 0, resized, 0, _pendingLength);
            _pending = resized;
        }

        /// <summary>从缓存头部移出已切包的字节，剩余半包前移</summary>
        /// <param name="consumed">已消费字节数</param>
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
