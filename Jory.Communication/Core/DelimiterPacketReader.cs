using System;
using System.Collections.Generic;
using Jory.Communication.Logging;

namespace Jory.Communication
{
    /// <summary>
    /// 按分隔符分包，分隔符可为单字节或多字节序列（如 \n、\r\n、0x03 0x04）。
    /// 半包数据缓存在内部，扫描位置随每次解析推进，避免对已扫描区域重复比较；
    /// 缓存超过 MaxFrameSize 时丢弃并重置。
    /// </summary>
    public sealed class DelimiterPacketReader : IPacketReader
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(DelimiterPacketReader));

        /// <summary>分隔符字节序列，构造时复制，长度至少为 1</summary>
        private readonly byte[] _delimiter;

        /// <summary>为 true 时返回的包保留末尾分隔符；为 false 时剔除</summary>
        private readonly bool _includeDelimiter;

        /// <summary>单包字节数上限，超限时丢弃整个缓存</summary>
        private readonly int _maxFrameSize;

        /// <summary>累积缓冲区，持有半包数据</summary>
        private readonly FrameBuffer _buffer = new FrameBuffer();

        /// <summary>下一次扫描的起始绝对偏移，保证不重复扫描已确认无匹配的区域</summary>
        private int _scan;

        /// <summary>是否已释放，为 true 后 TryReadPackets 直接返回 null</summary>
        private bool _disposed;

        /// <param name="delimiter">单字节分隔符，默认 0x0A</param>
        /// <param name="includeDelimiter">返回的包是否包含分隔符</param>
        /// <param name="maxFrameSize">单包上限字节数，超限丢弃缓存</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxFrameSize"/> 小于等于 0</exception>
        public DelimiterPacketReader(byte delimiter = (byte)'\n', bool includeDelimiter = false, int maxFrameSize = 1024 * 1024)
            : this(new[] { delimiter }, includeDelimiter, maxFrameSize)
        {
        }

        /// <param name="delimiter">多字节分隔符序列，如 "\r\n" 的字节表示</param>
        /// <param name="includeDelimiter">返回的包是否包含分隔符</param>
        /// <param name="maxFrameSize">单包上限字节数，超限丢弃缓存</param>
        /// <exception cref="ArgumentNullException"><paramref name="delimiter"/> 为 null</exception>
        /// <exception cref="ArgumentException"><paramref name="delimiter"/> 为空序列</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxFrameSize"/> 小于等于 0</exception>
        public DelimiterPacketReader(byte[] delimiter, bool includeDelimiter = false, int maxFrameSize = 1024 * 1024)
        {
            if (delimiter == null) throw new ArgumentNullException(nameof(delimiter));
            if (delimiter.Length == 0) throw new ArgumentException("分隔符不能为空序列", nameof(delimiter));
            if (maxFrameSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrameSize));

            _delimiter = (byte[])delimiter.Clone();
            _includeDelimiter = includeDelimiter;
            _maxFrameSize = maxFrameSize;
        }

        /// <summary>当前缓存的半包字节数</summary>
        public int PendingBytes => _disposed ? 0 : _buffer.ReadableLength;

        /// <summary>
        /// 追加本次接收数据后从上次扫描位置继续查找分隔符，每命中一个切出一个包。
        /// 零长度帧（相邻分隔符）不产出包。
        /// </summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次切出的完整包；未切出时为 null</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 或 <paramref name="count"/> 越界</exception>
        public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || offset > buffer.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (_disposed || count == 0) return null;

            _buffer.Append(buffer, offset, count);

            if (_buffer.ReadableLength > _maxFrameSize)
            {
                _log.Warn(
                    "分包缓存超过上限 {0} 字节，丢弃已缓存的 {1} 字节。",
                    _maxFrameSize,
                    _buffer.ReadableLength);
                _buffer.Reset();
                _scan = 0;
                return null;
            }

            List<byte[]> packets = null;
            int frameStart = _buffer.Start;
            int scan = Math.Max(_scan, frameStart);

            while (true)
            {
                int match = IndexOfDelimiter(scan, _buffer.End);
                if (match < 0) break;

                int frameEnd = _includeDelimiter ? match + _delimiter.Length : match;
                int length = frameEnd - frameStart;
                if (length > 0)
                {
                    if (packets == null) packets = new List<byte[]>(4);
                    packets.Add(_buffer.Slice(frameStart, length));
                }

                frameStart = match + _delimiter.Length;
                scan = frameStart;
            }

            if (frameStart > _buffer.Start)
            {
                _buffer.Consume(frameStart - _buffer.Start);
                // Consume 只推进起始下标，剩余未扫描数据正好从新的 Start 开始
                _scan = _buffer.Start;
            }
            else
            {
                // 未命中时回退到可能被截断的分隔符起点，避免拆包时漏匹配
                int overlap = _delimiter.Length - 1;
                _scan = Math.Max(_scan, _buffer.End - overlap);
            }

            return packets;
        }

        /// <summary>丢弃已缓存的半包数据，保留配置</summary>
        public void Reset()
        {
            _buffer.Reset();
            _scan = 0;
        }

        /// <summary>释放缓存并把实例标记为不可用，重复调用无副作用</summary>
        public void Dispose()
        {
            _disposed = true;
            _buffer.Reset();
            _scan = 0;
        }

        /// <summary>在 [from, endExclusive) 内查找完整分隔符序列的起始偏移</summary>
        /// <param name="from">搜索起点</param>
        /// <param name="endExclusive">搜索终点（不含）</param>
        /// <returns>命中时返回分隔符首字节偏移，未命中返回 -1</returns>
        private int IndexOfDelimiter(int from, int endExclusive)
        {
            byte[] data = _buffer.Underlying;
            byte[] delimiter = _delimiter;
            int limit = endExclusive - delimiter.Length;

            for (int i = from; i <= limit; i++)
            {
                if (data[i] != delimiter[0]) continue;

                int j = 1;
                while (j < delimiter.Length && data[i + j] == delimiter[j]) j++;
                if (j == delimiter.Length) return i;
            }

            return -1;
        }
    }
}
