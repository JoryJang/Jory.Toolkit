using System;
using System.Collections.Generic;
using System.IO;

namespace Jory.Communication
{
    /// <summary>
    /// 按长度前缀分包：每帧以固定字节数的长度字段开头，长度字段可表示负载长度或整帧长度。
    /// 返回的包只包含负载，不包含长度前缀。
    /// </summary>
    /// <remarks>
    /// 长度字段非法（为负、小于前缀、超过 MaxFrameSize）时清空缓存并抛出 <see cref="InvalidDataException"/>，
    /// 由接收循环上报错误；流已失步，调用方应重建连接而非继续解析。
    /// </remarks>
    public sealed class LengthPrefixPacketReader : IPacketReader
    {
        /// <summary>长度字段字节数，取值 1、2、4</summary>
        private readonly int _prefixBytes;

        /// <summary>长度字段是否小端存放</summary>
        private readonly bool _littleEndian;

        /// <summary>长度字段是否包含前缀自身字节数</summary>
        private readonly bool _lengthIncludesPrefix;

        /// <summary>整帧字节数上限（含前缀）</summary>
        private readonly int _maxFrameSize;

        /// <summary>累积缓冲区，持有半包数据</summary>
        private readonly FrameBuffer _buffer = new FrameBuffer();

        /// <summary>是否已释放，为 true 后 TryReadPackets 直接返回 null</summary>
        private bool _disposed;

        /// <param name="prefixBytes">长度字段字节数，只能是 1、2、4，默认 4</param>
        /// <param name="littleEndian">长度字段是否小端，默认 true</param>
        /// <param name="lengthIncludesPrefix">长度值是否包含前缀自身字节数，默认 false（只表示负载长度）</param>
        /// <param name="maxFrameSize">整帧字节数上限（含前缀），默认 1MB</param>
        /// <exception cref="ArgumentOutOfRangeException">前缀字节数非法，或上限不足以容纳前缀</exception>
        public LengthPrefixPacketReader(
            int prefixBytes = 4,
            bool littleEndian = true,
            bool lengthIncludesPrefix = false,
            int maxFrameSize = 1024 * 1024)
        {
            if (prefixBytes != 1 && prefixBytes != 2 && prefixBytes != 4)
            {
                throw new ArgumentOutOfRangeException(nameof(prefixBytes), "长度前缀只能是 1、2 或 4 字节。");
            }

            if (maxFrameSize <= prefixBytes) throw new ArgumentOutOfRangeException(nameof(maxFrameSize));

            _prefixBytes = prefixBytes;
            _littleEndian = littleEndian;
            _lengthIncludesPrefix = lengthIncludesPrefix;
            _maxFrameSize = maxFrameSize;
        }

        /// <summary>当前缓存的半包字节数</summary>
        public int PendingBytes => _disposed ? 0 : _buffer.ReadableLength;

        /// <summary>追加本次接收数据并尽量多地切出完整帧</summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次解析出的完整包；未切出时为 null</returns>
        /// <exception cref="InvalidDataException">长度字段非法，缓存已清空</exception>
        public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (_disposed || count == 0) return null;

            _buffer.Append(buffer, offset, count);

            List<byte[]> packets = null;

            while (true)
            {
                int readable = _buffer.ReadableLength;
                if (readable < _prefixBytes) break;

                int declared = ReadPrefix(_buffer.Underlying, _buffer.Start);
                long total = _lengthIncludesPrefix ? declared : (long)declared + _prefixBytes;

                if (declared < 0 || total < _prefixBytes || total > _maxFrameSize)
                {
                    _buffer.Reset();
                    throw new InvalidDataException(
                        string.Format("长度前缀非法：声明 {0} 字节，前缀 {1} 字节，上限 {2} 字节。", declared, _prefixBytes, _maxFrameSize));
                }

                if (readable < total) break;

                if (packets == null) packets = new List<byte[]>(4);
                packets.Add(_buffer.Slice(_buffer.Start + _prefixBytes, (int)total - _prefixBytes));
                _buffer.Consume((int)total);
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

        /// <summary>读取长度字段</summary>
        /// <param name="data">底层缓冲区</param>
        /// <param name="offset">字段起始绝对偏移</param>
        /// <returns>长度值</returns>
        private int ReadPrefix(byte[] data, int offset)
        {
            switch (_prefixBytes)
            {
                case 1:
                    return data[offset];

                case 2:
                    return _littleEndian
                        ? data[offset] | (data[offset + 1] << 8)
                        : (data[offset] << 8) | data[offset + 1];

                default:
                    return _littleEndian
                        ? data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24)
                        : (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
            }
        }
    }
}
