using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Jory.Communication.Buffers
{
    /// <summary>
    /// 固定块大小的分段缓冲区池。
    /// 每个段为单个大数组并按 BlockSize 切块，块以偏移量租赁；段数量受 MaxSegments 限制，
    /// 达到上限后 TryRent 返回 false，由调用方决定降级策略（避免无限扩容）。
    /// </summary>
    public sealed class SegmentBufferPool : IDisposable
    {
        public const int DefaultBlockSize = 8192;
        public const int DefaultBlocksPerSegment = 64;
        public const int DefaultMaxSegments = 8;

        private readonly ConcurrentDictionary<byte[], Segment> _segments =
            new ConcurrentDictionary<byte[], Segment>(ReferenceComparer<byte[]>.Instance);

        private readonly int _blockSize;
        private readonly int _blocksPerSegment;
        private readonly int _maxSegments;

        private int _segmentCount;
        private int _rentedBlockCount;
        private int _disposed;
        private int _exhaustedLogged;

        /// <param name="blockSize">单块字节数</param>
        /// <param name="blocksPerSegment">每段块数，段容量 = blockSize * blocksPerSegment</param>
        /// <param name="maxSegments">段数量上限，达到后不再扩容</param>
        public SegmentBufferPool(
            int blockSize = DefaultBlockSize,
            int blocksPerSegment = DefaultBlocksPerSegment,
            int maxSegments = DefaultMaxSegments)
        {
            if (blockSize <= 0) throw new ArgumentOutOfRangeException(nameof(blockSize));
            if (blocksPerSegment <= 0) throw new ArgumentOutOfRangeException(nameof(blocksPerSegment));
            if (maxSegments <= 0) throw new ArgumentOutOfRangeException(nameof(maxSegments));

            _blockSize = blockSize;
            _blocksPerSegment = blocksPerSegment;
            _maxSegments = maxSegments;

            AddSegment();
        }

        public int BlockSize => _blockSize;

        public int MaxSegments => _maxSegments;

        public int SegmentCount => Volatile.Read(ref _segmentCount);

        public int RentedBlockCount => Volatile.Read(ref _rentedBlockCount);

        public int CapacityBlocks => SegmentCount * _blocksPerSegment;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>
        /// 租赁一个块。缓冲区全部占用且已达段上限时返回 false。
        /// </summary>
        public bool TryRent(out byte[] buffer, out int offset)
        {
            buffer = null;
            offset = 0;

            if (Volatile.Read(ref _disposed) != 0) return false;

            while (true)
            {
                foreach (var pair in _segments)
                {
                    int blockOffset;
                    if (!pair.Value.TryTakeBlock(out blockOffset)) continue;

                    Interlocked.Increment(ref _rentedBlockCount);
                    buffer = pair.Key;
                    offset = blockOffset;
                    return true;
                }

                if (!AddSegment())
                {
                    if (Interlocked.Exchange(ref _exhaustedLogged, 1) == 0)
                    {
                        Trace.TraceWarning(
                            "缓冲区池已耗尽：blockSize={0}, segments={1}，请提高 MaxSegments 或降低并发。",
                            _blockSize,
                            SegmentCount);
                    }
                    return false;
                }
            }
        }

        /// <summary>
        /// 归还块。非池内缓冲区、偏移非法或重复归还时返回 false。
        /// </summary>
        public bool Return(byte[] buffer, int offset)
        {
            if (buffer == null) return false;

            Segment segment;
            if (!_segments.TryGetValue(buffer, out segment)) return false;
            if (!segment.ReturnBlock(offset)) return false;

            Interlocked.Decrement(ref _rentedBlockCount);
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _segments.Clear();
            Volatile.Write(ref _segmentCount, 0);
            Volatile.Write(ref _rentedBlockCount, 0);
        }

        private bool AddSegment()
        {
            while (true)
            {
                int current = Volatile.Read(ref _segmentCount);
                if (current >= _maxSegments) return false;
                if (Interlocked.CompareExchange(ref _segmentCount, current + 1, current) != current) continue;

                var segment = new Segment(_blockSize, _blocksPerSegment);
                _segments[segment.Buffer] = segment;
                return true;
            }
        }

        private sealed class Segment
        {
            private readonly int _blockSize;
            private readonly int _blockCount;
            private readonly int[] _rentedFlags;
            private readonly ConcurrentStack<int> _freeOffsets;

            internal Segment(int blockSize, int blockCount)
            {
                _blockSize = blockSize;
                _blockCount = blockCount;
                _rentedFlags = new int[blockCount];
                _freeOffsets = new ConcurrentStack<int>();
                Buffer = new byte[blockSize * blockCount];

                for (int i = blockCount - 1; i >= 0; i--)
                {
                    _freeOffsets.Push(i * blockSize);
                }
            }

            internal byte[] Buffer { get; }

            internal bool TryTakeBlock(out int offset)
            {
                while (_freeOffsets.TryPop(out offset))
                {
                    int index = offset / _blockSize;
                    if (index < 0 || index >= _blockCount) continue;
                    if (Interlocked.Exchange(ref _rentedFlags[index], 1) == 0) return true;
                }

                offset = 0;
                return false;
            }

            internal bool ReturnBlock(int offset)
            {
                if (offset < 0 || offset >= Buffer.Length || offset % _blockSize != 0) return false;

                int index = offset / _blockSize;
                if (index >= _blockCount) return false;
                if (Interlocked.Exchange(ref _rentedFlags[index], 0) == 0) return false;

                _freeOffsets.Push(offset);
                return true;
            }
        }

        private sealed class ReferenceComparer<T> : System.Collections.Generic.IEqualityComparer<T>
            where T : class
        {
            internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();

            public bool Equals(T x, T y) => ReferenceEquals(x, y);

            public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
