using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using Jory.Communication.Logging;

namespace Jory.Communication.Buffers
{
    /// <summary>
    /// 固定块大小的分段缓冲区池。
    /// 每个段为单个大数组并按 BlockSize 切块，块以偏移量租赁；段数量受 MaxSegments 限制，
    /// 达到上限后 TryRent 返回 false，由调用方决定降级策略（避免无限扩容）。
    /// </summary>
    public sealed class SegmentBufferPool : IDisposable
    {
        /// <summary>单块默认字节数，对应一个典型 Socket 接收缓冲区大小</summary>
        public const int DefaultBlockSize = 8192;

        /// <summary>每段默认块数，默认段容量 = 8192 * 64 = 512KB</summary>
        public const int DefaultBlocksPerSegment = 64;

        /// <summary>默认段数量上限，默认池容量 = 8 * 512KB = 4MB</summary>
        public const int DefaultMaxSegments = 8;

        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(SegmentBufferPool));

        /// <summary>段索引，按数组引用比较（普通字典会逐元素比较内容，开销不可接受）</summary>
        private readonly ConcurrentDictionary<byte[], Segment> _segments =
            new ConcurrentDictionary<byte[], Segment>(ReferenceComparer<byte[]>.Instance);

        /// <summary>单块字节数，构造后不可变</summary>
        private readonly int _blockSize;

        /// <summary>每段块数，段容量 = _blockSize * _blocksPerSegment</summary>
        private readonly int _blocksPerSegment;

        /// <summary>段数量上限，达到后 TryRent 不再扩容</summary>
        private readonly int _maxSegments;

        /// <summary>当前段数量，经 CAS 递增，读取需用 Volatile</summary>
        private int _segmentCount;

        /// <summary>已租出且未归还的块数，用于观测池占用</summary>
        private int _rentedBlockCount;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>耗尽告警去重标记，0 表示尚未记录</summary>
        private int _exhaustedLogged;

        /// <param name="blockSize">单块字节数</param>
        /// <param name="blocksPerSegment">每段块数，段容量 = blockSize * blocksPerSegment</param>
        /// <param name="maxSegments">段数量上限，达到后不再扩容</param>
        /// <exception cref="ArgumentOutOfRangeException">任一参数小于等于 0</exception>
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

        /// <summary>单块字节数</summary>
        public int BlockSize => _blockSize;

        /// <summary>段数量上限</summary>
        public int MaxSegments => _maxSegments;

        /// <summary>当前已分配的段数量</summary>
        public int SegmentCount => Volatile.Read(ref _segmentCount);

        /// <summary>当前已租出未归还的块数</summary>
        public int RentedBlockCount => Volatile.Read(ref _rentedBlockCount);

        /// <summary>按已分配段估算的总块数，非实时快照，仅用于观测</summary>
        public int CapacityBlocks => SegmentCount * _blocksPerSegment;

        /// <summary>是否已释放</summary>
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>
        /// 租赁一个块。缓冲区全部占用且已达段上限时返回 false。
        /// </summary>
        /// <param name="buffer">租到的段数组</param>
        /// <param name="offset">块在段数组中的起始下标，块长度固定为 BlockSize</param>
        /// <returns>成功取得块为 true</returns>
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
                        _log.Warn(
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
        /// <param name="buffer">租赁时返回的段数组</param>
        /// <param name="offset">租赁时返回的块偏移</param>
        /// <returns>归还成功为 true；重复归还返回 false，可用于检测块泄漏</returns>
        public bool Return(byte[] buffer, int offset)
        {
            if (buffer == null) return false;

            Segment segment;
            if (!_segments.TryGetValue(buffer, out segment)) return false;
            if (!segment.ReturnBlock(offset)) return false;

            Interlocked.Decrement(ref _rentedBlockCount);
            return true;
        }

        /// <summary>释放池，清空所有段；已租出的块不受影响，但后续归还返回 false</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _segments.Clear();
            Volatile.Write(ref _segmentCount, 0);
            Volatile.Write(ref _rentedBlockCount, 0);
        }

        /// <summary>在段数量上限内新增一个段并加入索引</summary>
        /// <returns>已达上限返回 false</returns>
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

        /// <summary>单个段：一块连续大数组，按块偏移分发</summary>
        private sealed class Segment
        {
            /// <summary>单块字节数，与所属池一致</summary>
            private readonly int _blockSize;

            /// <summary>本段块总数</summary>
            private readonly int _blockCount;

            /// <summary>块占用标记，下标为块序号，1 表示已租出</summary>
            private readonly int[] _rentedFlags;

            /// <summary>可租块偏移的候选项，命中时仍需校验占用标记</summary>
            private readonly ConcurrentStack<int> _freeOffsets;

            /// <summary>按块数一次性分配底层数组，块偏移从尾部块开始入栈</summary>
            /// <param name="blockSize">单块字节数</param>
            /// <param name="blockCount">块总数</param>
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

            /// <summary>段底层数组，同时作为字典键使用</summary>
            internal byte[] Buffer { get; }

            /// <summary>取出一个空闲块，块偏移为 _blockSize 的整数倍</summary>
            /// <param name="offset">取得的块偏移</param>
            /// <returns>本段无空闲块时为 false</returns>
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

            /// <summary>归还块偏移并清占用标记</summary>
            /// <param name="offset">块偏移，须为 _blockSize 的整数倍且在本段范围内</param>
            /// <returns>偏移非法或该块本就空闲时返回 false</returns>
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

        /// <summary>按引用比较的泛型比较器，用于以数组实例本身为键</summary>
        /// <typeparam name="T">引用类型</typeparam>
        private sealed class ReferenceComparer<T> : System.Collections.Generic.IEqualityComparer<T>
            where T : class
        {
            /// <summary>无状态单例，避免每次查找重新分配</summary>
            internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();

            /// <summary>引用相同即视为相等</summary>
            /// <param name="x">比较左值</param>
            /// <param name="y">比较右值</param>
            /// <returns>两者为同一实例时返回 true</returns>
            public bool Equals(T x, T y) => ReferenceEquals(x, y);

            /// <summary>取运行时对象标识哈希，不受数组内容影响</summary>
            /// <param name="obj">目标对象</param>
            /// <returns>对象标识哈希码</returns>
            public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
