using System;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Diagnostics;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 缓冲区栈，管理内存块的分配与复用
    /// 避免频繁创建byte[]导致的GC压力，提高内存使用效率
    /// </summary>
    public sealed class BufferStack : IDisposable
    {
        /// <summary>
        /// 初始化缓冲区栈
        /// </summary>
        /// <param name="blockSize">每个内存块的大小（字节）</param>
        /// <param name="countPerSegment">每个内存段包含的块数量</param>
        public BufferStack(int blockSize = 1024, int countPerSegment = 10240)
        {
            // 配置内存块参数（默认1KB/块，每段10240块，约10MB）
            BlockSize = blockSize;
            CountPerSegment = countPerSegment;
            BufferPool = new ConcurrentDictionary<byte[], ConcurrentStack<int>>();

            // 初始添加一个内存段
            AddSegment();
        }

        /// <summary>
        /// 添加一个新的内存段到缓冲区池
        /// 每个段是一个大byte[]，划分为多个固定大小的块
        /// </summary>
        private void AddSegment()
        {
            // 创建一个大缓冲区（大小 = 块大小 × 块数量）
            var buffer = new byte[BlockSize * CountPerSegment];

            // 创建栈存储块的起始索引（从尾部向头部推进，便于Pop）
            var stack = new ConcurrentStack<int>();
            for (int i = buffer.Length - BlockSize; i >= 0; i -= BlockSize)
            {
                stack.Push(i);
            }

            // 将新段添加到缓冲区池
            BufferPool.AddOrUpdate(buffer, stack, (k, v) => stack);
        }

        #region 私有字段

        /// <summary>
        /// 缓冲区池：key为大内存段，value为该段中可用块的索引栈
        /// </summary>
        private ConcurrentDictionary<byte[], ConcurrentStack<int>> BufferPool { get; set; }

        #endregion

        #region 公共属性

        /// <summary>
        /// 每个内存块的大小（字节）
        /// </summary>
        public int BlockSize { get; private set; }

        /// <summary>
        /// 每个内存段包含的块数量
        /// </summary>
        public int CountPerSegment { get; private set; }

        #endregion

        #region 公共方法

        /// <summary>
        /// 为SocketAsyncEventArgs分配缓冲区并设置
        /// 若数据大小超过块大小，则直接使用数据本身作为缓冲区
        /// </summary>
        /// <param name="args">需要设置缓冲区的SocketAsyncEventArgs</param>
        /// <param name="data">需要复制到缓冲区的数据（可选）</param>
        public void SetBuffer(SocketAsyncEventArgs args, byte[] data = null)
        {
            // 数据超过块大小：直接使用数据作为缓冲区（不使用池）
            if (data != null && data.Length > BlockSize)
            {
                Trace.TraceWarning(
                    "无法使用内存栈分配{0}字节数据，使用它自己,块大小支持{1}字节。",
                    data.Length,
                    BlockSize
                );
                args.SetBuffer(data, 0, data.Length);
                return;
            }

            // 遍历缓冲区池，查找可用块
            foreach (var stack in BufferPool)
            {
                int blockIndex;
                if (stack.Value.TryPop(out blockIndex))
                {
                    // 找到可用块：设置缓冲区
                    if (data == null)
                    {
                        // 无数据：仅设置缓冲区（大小为块大小）
                        args.SetBuffer(stack.Key, blockIndex, BlockSize);
                    }
                    else
                    {
                        // 有数据：设置缓冲区并复制数据
                        args.SetBuffer(stack.Key, blockIndex, data.Length);
                        Array.Copy(data, 0, args.Buffer, args.Offset, data.Length);
                    }
                    return;
                }
            }

            // 无可用块：添加新段后重试
            AddSegment();
            SetBuffer(args, data);
        }

        /// <summary>
        /// 释放SocketAsyncEventArgs占用的缓冲区（归还到池）
        /// </summary>
        /// <param name="args">需要释放缓冲区的SocketAsyncEventArgs</param>
        public void FreeBuffer(SocketAsyncEventArgs args)
        {
            ConcurrentStack<int> segment;
            // 查找缓冲区所属的内存段
            if (BufferPool.TryGetValue(args.Buffer, out segment))
            {
                // 将块索引推回栈中（标记为可用）
                segment.Push(args.Offset);
            }
            // 清除args的缓冲区引用
            args.SetBuffer(null, 0, 0);
        }

        /// <summary>
        /// 释放资源（清空缓冲区池）
        /// </summary>
        public void Dispose()
        {
            if (BufferPool == null) return;

            // 清空所有段的可用块栈
            foreach (var item in BufferPool)
            {
                item.Value.Clear();
            }
            // 清空缓冲区池
            BufferPool.Clear();
            BufferPool = null;
        }

        #endregion
    }
}