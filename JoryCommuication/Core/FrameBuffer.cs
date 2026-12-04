using System;

namespace Jory.Communication
{
    /// <summary>
    /// 分包器共享的累积缓冲区：半包数据从头部消费、从尾部追加，按需压缩与扩容。
    /// 不要求线程安全，由单个接收循环独占。
    /// </summary>
    internal sealed class FrameBuffer
    {
        /// <summary>未消费数据与待追加空间所在的底层数组</summary>
        private byte[] _buffer;

        /// <summary>未消费数据起始下标</summary>
        private int _start;

        /// <summary>数据末尾下标（不含）</summary>
        private int _end;

        /// <summary>以指定初始容量创建缓冲</summary>
        /// <param name="initialCapacity">初始容量，最小 64</param>
        internal FrameBuffer(int initialCapacity = 512)
        {
            _buffer = new byte[Math.Max(64, initialCapacity)];
        }

        /// <summary>底层数组，有效区间为 [Start, End)</summary>
        internal byte[] Underlying
        {
            get { return _buffer; }
        }

        /// <summary>未消费数据起始下标</summary>
        internal int Start
        {
            get { return _start; }
        }

        /// <summary>数据末尾下标（不含）</summary>
        internal int End
        {
            get { return _end; }
        }

        /// <summary>未消费字节数</summary>
        internal int ReadableLength
        {
            get { return _end - _start; }
        }

        /// <summary>把新数据追加到末尾，必要时先压缩再扩容</summary>
        /// <param name="source">源缓冲区</param>
        /// <param name="offset">源起始偏移</param>
        /// <param name="count">追加字节数</param>
        internal void Append(byte[] source, int offset, int count)
        {
            EnsureWritable(count);
            Buffer.BlockCopy(source, offset, _buffer, _end, count);
            _end += count;
        }

        /// <summary>从指定绝对偏移复制一段数据为独立数组</summary>
        /// <param name="offset">底层数组中的绝对偏移</param>
        /// <param name="count">复制的字节数</param>
        /// <returns>独立数组</returns>
        internal byte[] Slice(int offset, int count)
        {
            byte[] frame = new byte[count];
            if (count > 0) Buffer.BlockCopy(_buffer, offset, frame, 0, count);
            return frame;
        }

        /// <summary>从头部消费指定字节数，全部消费后复位为 0</summary>
        /// <param name="count">消费字节数</param>
        internal void Consume(int count)
        {
            _start += count;
            if (_start >= _end)
            {
                _start = 0;
                _end = 0;
            }
        }

        /// <summary>丢弃全部缓存</summary>
        internal void Reset()
        {
            _start = 0;
            _end = 0;
        }

        /// <summary>把未消费数据前移到数组头部，释放已消费空间</summary>
        private void Compact()
        {
            if (_start == 0) return;

            int remaining = _end - _start;
            if (remaining > 0) Buffer.BlockCopy(_buffer, _start, _buffer, 0, remaining);

            _start = 0;
            _end = remaining;
        }

        /// <summary>确保末尾有 count 字节可写空间，必要时压缩并倍增扩容</summary>
        /// <param name="count">需要的可写字节数</param>
        private void EnsureWritable(int count)
        {
            if (_buffer.Length - _end >= count) return;

            Compact();
            if (_buffer.Length - _end >= count) return;

            long required = (long)_end + count;
            int size = _buffer.Length;
            while (size < required)
            {
                int next = size << 1;
                if (next <= 0)
                {
                    size = (int)required;
                    break;
                }

                size = next;
            }

            byte[] resized = new byte[size];
            if (_end > 0) Buffer.BlockCopy(_buffer, 0, resized, 0, _end);
            _buffer = resized;
        }
    }
}
