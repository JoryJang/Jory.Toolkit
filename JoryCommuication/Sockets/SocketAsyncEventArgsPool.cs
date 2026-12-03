using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Buffers;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// SocketAsyncEventArgs 对象池。
    /// 完成事件在对象创建时订阅一次，通过 UserToken 分发到 ISocketOperationOwner，
    /// 归还时清空 UserToken，避免旧会话被事件委托长期持有。
    /// </summary>
    public sealed class SocketAsyncEventArgsPool : IDisposable
    {
        private readonly ConcurrentStack<SocketAsyncEventArgs> _freeItems = new ConcurrentStack<SocketAsyncEventArgs>();
        private readonly SegmentBufferPool _bufferPool;
        private readonly int _maxRetained;
        private int _disposed;

        /// <param name="bufferSize">默认单次操作缓冲区字节数</param>
        /// <param name="blocksPerSegment">缓冲区池每段块数</param>
        /// <param name="maxRetained">池内保留的空闲对象上限，超出后直接释放</param>
        public SocketAsyncEventArgsPool(
            int bufferSize = SegmentBufferPool.DefaultBlockSize,
            int blocksPerSegment = SegmentBufferPool.DefaultBlocksPerSegment,
            int maxRetained = 4096)
        {
            if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
            if (blocksPerSegment <= 0) throw new ArgumentOutOfRangeException(nameof(blocksPerSegment));
            if (maxRetained <= 0) throw new ArgumentOutOfRangeException(nameof(maxRetained));

            BufferSize = bufferSize;
            _maxRetained = maxRetained;
            _bufferPool = new SegmentBufferPool(bufferSize, blocksPerSegment);
        }

        public int BufferSize { get; }

        public SegmentBufferPool BufferPool => _bufferPool;

        public int FreeCount => _freeItems.Count;

        /// <summary>
        /// 租赁一个对象并附加接收缓冲区。缓冲区来自池，归还时自动回池。
        /// </summary>
        public SocketAsyncEventArgs Rent(ISocketOperationOwner owner, int bufferSize)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));

            SocketAsyncEventArgs args = TakeOrCreate();
            args.UserToken = owner;
            args.AcceptSocket = null;
            args.RemoteEndPoint = null;
            args.SocketError = SocketError.Success;

            byte[] buffer;
            int offset;
            if (bufferSize <= _bufferPool.BlockSize && _bufferPool.TryRent(out buffer, out offset))
            {
                args.SetBuffer(buffer, offset, bufferSize);
            }
            else
            {
                args.SetBuffer(new byte[bufferSize], 0, bufferSize);
            }

            return args;
        }

        /// <summary>
        /// 租赁一个不带缓冲区的对象（Accept 等不涉及数据缓冲的操作）。
        /// </summary>
        public SocketAsyncEventArgs RentWithoutBuffer(ISocketOperationOwner owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));

            SocketAsyncEventArgs args = TakeOrCreate();
            args.UserToken = owner;
            args.AcceptSocket = null;
            args.RemoteEndPoint = null;
            args.SocketError = SocketError.Success;
            args.SetBuffer(null, 0, 0);
            return args;
        }

        /// <summary>
        /// 归还对象。池内缓冲区回池，外部缓冲区仅解除引用。
        /// </summary>
        public void Return(SocketAsyncEventArgs args)
        {
            if (args == null) return;

            byte[] buffer = args.Buffer;
            int offset = args.Offset;

            if (buffer != null && !_bufferPool.Return(buffer, offset))
            {
                // 非池内缓冲区（如发送负载）：生命周期由调用方保证
            }

            args.SetBuffer(null, 0, 0);
            args.UserToken = null;
            args.AcceptSocket = null;
            args.RemoteEndPoint = null;
            args.SocketError = SocketError.Success;

            if (Volatile.Read(ref _disposed) != 0 || _freeItems.Count >= _maxRetained)
            {
                DisposeArgs(args);
                return;
            }

            _freeItems.Push(args);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            SocketAsyncEventArgs args;
            while (_freeItems.TryPop(out args))
            {
                DisposeArgs(args);
            }

            _bufferPool.Dispose();
        }

        private SocketAsyncEventArgs TakeOrCreate()
        {
            SocketAsyncEventArgs args;
            if (_freeItems.TryPop(out args)) return args;

            args = new SocketAsyncEventArgs();
            args.Completed += HandleCompleted;
            return args;
        }

        private void HandleCompleted(object sender, SocketAsyncEventArgs args)
        {
            var owner = args.UserToken as ISocketOperationOwner;
            if (owner == null)
            {
                Trace.TraceWarning("SocketAsyncEventArgs 完成回调缺少 ISocketOperationOwner，操作 {0} 被忽略。", args.LastOperation);
                return;
            }

            owner.OnSocketOperationCompleted(args);
        }

        private void DisposeArgs(SocketAsyncEventArgs args)
        {
            args.Completed -= HandleCompleted;
            try
            {
                args.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceError("释放 SocketAsyncEventArgs 异常：{0}", ex);
            }
        }
    }
}
