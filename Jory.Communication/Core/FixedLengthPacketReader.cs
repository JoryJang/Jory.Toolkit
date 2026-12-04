using System;
using System.Collections.Generic;

namespace Jory.Communication
{
    /// <summary>
    /// 按固定长度分包：流中每 FrameLength 字节构成一帧，适用于定长报文协议。
    /// </summary>
    public sealed class FixedLengthPacketReader : IPacketReader
    {
        /// <summary>单帧字节数</summary>
        private readonly int _frameLength;

        /// <summary>累积缓冲区，持有半包数据</summary>
        private readonly FrameBuffer _buffer;

        /// <summary>是否已释放，为 true 后 TryReadPackets 直接返回 null</summary>
        private bool _disposed;

        /// <param name="frameLength">单帧字节数</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="frameLength"/> 小于等于 0</exception>
        public FixedLengthPacketReader(int frameLength)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));

            _frameLength = frameLength;
            _buffer = new FrameBuffer(Math.Max(512, frameLength));
        }

        /// <summary>当前缓存的半包字节数</summary>
        public int PendingBytes => _disposed ? 0 : _buffer.ReadableLength;

        /// <summary>追加本次接收数据并切出所有完整帧</summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次解析出的完整帧；未切出时为 null</returns>
        public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (_disposed || count == 0) return null;

            _buffer.Append(buffer, offset, count);

            List<byte[]> packets = null;
            while (_buffer.ReadableLength >= _frameLength)
            {
                if (packets == null) packets = new List<byte[]>(4);
                packets.Add(_buffer.Slice(_buffer.Start, _frameLength));
                _buffer.Consume(_frameLength);
            }

            return packets;
        }

        /// <summary>丢弃已缓存的半包数据，保留配置</summary>
        public void Reset()
        {
            _buffer.Reset();
        }

        /// <summary>释放缓存并把实例标记为不可用，重复调用无副作用</summary>
        public void Dispose()
        {
            _disposed = true;
            _buffer.Reset();
        }
    }
}
