using System;

namespace Jory.Communication.Buffers
{
    /// <summary>
    /// 与 <c>System.Buffers.ArrayPool&lt;byte&gt;</c> 同语义的字节数组池，零依赖实现，兼容 .NET Framework。
    /// </summary>
    /// <remarks>
    /// <para>按 2 的幂分桶（16 字节起），每个桶是以数组为基础的后进先出栈，容量受 MaxArraysPerBucket 限制，
    /// 超出的归还直接丢弃交给 GC，避免空闲期内存膨胀。</para>
    /// <para>只回收恰好等于桶尺寸的数组；大于 MaxArrayLength 的租赁直接新建，归还时忽略。</para>
    /// <para>多目标改造后可将其实现替换为 <c>ArrayPool&lt;byte&gt;.Shared</c>，调用方 API 保持不变。</para>
    /// </remarks>
    public sealed class ByteArrayPool
    {
        /// <summary>最小桶尺寸，小于该值的租赁统一按该值分配</summary>
        private const int MinBucketSize = 16;

        /// <summary>进程级共享池</summary>
        public static ByteArrayPool Shared { get; } = new ByteArrayPool();

        /// <summary>各尺寸桶，下标越大尺寸越大（16 起按 2 倍递增）</summary>
        private readonly Bucket[] _buckets;

        /// <summary>可回收的最大数组长度</summary>
        private readonly int _maxArrayLength;

        /// <summary>创建池</summary>
        /// <param name="maxArrayLength">可回收的最大数组长度，默认 1MB；更大的数组不进池</param>
        /// <param name="maxArraysPerBucket">每桶最多保留的数组数量，默认 32</param>
        /// <exception cref="ArgumentOutOfRangeException">任一参数小于安全下限</exception>
        public ByteArrayPool(int maxArrayLength = 1024 * 1024, int maxArraysPerBucket = 32)
        {
            if (maxArrayLength < MinBucketSize * 2) throw new ArgumentOutOfRangeException(nameof(maxArrayLength));
            if (maxArraysPerBucket <= 0) throw new ArgumentOutOfRangeException(nameof(maxArraysPerBucket));

            _maxArrayLength = maxArrayLength;
            _buckets = new Bucket[SelectBucketIndex(maxArrayLength) + 1];

            int size = MinBucketSize;
            for (int i = 0; i < _buckets.Length; i++)
            {
                _buckets[i] = new Bucket(size, maxArraysPerBucket);
                size <<= 1;
            }
        }

        /// <summary>可回收的最大数组长度</summary>
        public int MaxArrayLength
        {
            get { return _maxArrayLength; }
        }

        /// <summary>
        /// 租赁一个不小于 minimumLength 的字节数组。归还前内容未清零。
        /// </summary>
        /// <param name="minimumLength">所需最小字节数</param>
        /// <returns>长度不小于 minimumLength 的数组</returns>
        /// <exception cref="ArgumentOutOfRangeException">minimumLength 为负数</exception>
        public byte[] Rent(int minimumLength)
        {
            if (minimumLength < 0) throw new ArgumentOutOfRangeException(nameof(minimumLength));

            int index = SelectBucketIndex(minimumLength);
            if (index < _buckets.Length) return _buckets[index].Rent();

            return new byte[minimumLength == 0 ? 1 : minimumLength];
        }

        /// <summary>
        /// 归还数组。非本池分配的尺寸（不是 2 的幂桶尺寸）或超限数组会被忽略。
        /// </summary>
        /// <param name="array">待归还数组，为 null 时忽略</param>
        /// <param name="clearArray">为 true 时归还前清零，避免敏感数据残留</param>
        public void Return(byte[] array, bool clearArray = false)
        {
            if (array == null) return;

            int index = SelectBucketIndex(array.Length);
            if (index >= _buckets.Length) return;
            if (array.Length != _buckets[index].Size) return;

            _buckets[index].Return(array, clearArray);
        }

        /// <summary>返回不小于 size 的最小桶下标（16 对应 0）</summary>
        /// <param name="size">目标字节数</param>
        /// <returns>桶下标</returns>
        private static int SelectBucketIndex(int size)
        {
            int index = 0;
            int current = MinBucketSize;
            while (current < size)
            {
                int next = current << 1;
                if (next <= 0) return int.MaxValue; // 超出分桶范围，调用方按非池化处理

                current = next;
                index++;
            }

            return index;
        }

        /// <summary>单尺寸桶：固定尺寸数组的栈式缓存</summary>
        private sealed class Bucket
        {
            /// <summary>保护栈的同步对象，临界区极短</summary>
            private readonly object _sync = new object();

            /// <summary>空闲数组栈，前 _count 项有效</summary>
            private readonly byte[][] _items;

            /// <summary>本桶允许保留的最大数组数量</summary>
            private readonly int _maxCount;

            /// <summary>当前空闲数组数量</summary>
            private int _count;

            /// <summary>创建桶</summary>
            /// <param name="size">数组尺寸</param>
            /// <param name="maxCount">最大保留数量</param>
            internal Bucket(int size, int maxCount)
            {
                Size = size;
                _maxCount = maxCount;
                _items = new byte[maxCount][];
            }

            /// <summary>本桶数组尺寸</summary>
            internal int Size { get; }

            /// <summary>取一个空闲数组，无空闲时新建</summary>
            /// <returns>本桶尺寸的数组</returns>
            internal byte[] Rent()
            {
                lock (_sync)
                {
                    if (_count > 0)
                    {
                        byte[] array = _items[--_count];
                        _items[_count] = null;
                        return array;
                    }
                }

                return new byte[Size];
            }

            /// <summary>归还数组，超出容量时直接丢弃</summary>
            /// <param name="array">本桶尺寸的数组</param>
            /// <param name="clear">是否清零</param>
            internal void Return(byte[] array, bool clear)
            {
                if (clear) Array.Clear(array, 0, array.Length);

                lock (_sync)
                {
                    if (_count >= _maxCount) return;

                    _items[_count++] = array;
                }
            }
        }
    }
}
