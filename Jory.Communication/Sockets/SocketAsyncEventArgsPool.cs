using System;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Buffers;
using Jory.Communication.Logging;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// SocketAsyncEventArgs 对象池。
    /// 完成事件在对象创建时订阅一次，通过 UserToken 分发到 ISocketOperationOwner，
    /// 归还时清空 UserToken，避免旧会话被事件委托长期持有。
    /// </summary>
    public sealed class SocketAsyncEventArgsPool : IDisposable
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(SocketAsyncEventArgsPool));

        /// <summary>空闲对象栈，后进先出以优先复用最近归还的对象</summary>
        private readonly ConcurrentStack<SocketAsyncEventArgs> _freeItems = new ConcurrentStack<SocketAsyncEventArgs>();

        /// <summary>接收缓冲区来源，块大小与本池 bufferSize 相同</summary>
        private readonly SegmentBufferPool _bufferPool;

        /// <summary>空闲对象保留上限，超出后归还即释放，防止空闲期占用内存膨胀</summary>
        private readonly int _maxRetained;

        /// <summary>释放标记，0 为可用、1 为已释放；置位后归还的对象直接销毁</summary>
        private int _disposed;

        /// <param name="bufferSize">默认单次操作缓冲区字节数</param>
        /// <param name="blocksPerSegment">缓冲区池每段块数</param>
        /// <param name="maxRetained">池内保留的空闲对象上限，超出后直接释放</param>
        /// <exception cref="ArgumentOutOfRangeException">任一参数小于等于 0</exception>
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

        /// <summary>默认单次操作缓冲区字节数</summary>
        public int BufferSize { get; }

        /// <summary>底层缓冲区池，供需要复用大块的调用方直接租还</summary>
        public SegmentBufferPool BufferPool => _bufferPool;

        /// <summary>当前可复用的空闲对象数量，非精确快照</summary>
        public int FreeCount => _freeItems.Count;

        /// <summary>
        /// 租赁一个对象并附加接收缓冲区。缓冲区来自池，归还时自动回池。
        /// </summary>
        /// <param name="owner">本次操作完成回调的接收者，写入 UserToken</param>
        /// <param name="bufferSize">所需缓冲区字节数；大于池块大小时改为独立分配</param>
        /// <returns>已设置缓冲区的对象，使用后须经 <see cref="Return"/> 归还</returns>
        /// <exception cref="ArgumentNullException"><paramref name="owner"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="bufferSize"/> 小于等于 0</exception>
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
        /// <param name="owner">本次操作完成回调的接收者，写入 UserToken</param>
        /// <returns>缓冲区为空的参数对象，使用后须经 <see cref="Return"/> 归还</returns>
        /// <exception cref="ArgumentNullException"><paramref name="owner"/> 为 null</exception>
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
        /// <param name="args">待归还对象，为 null 时忽略</param>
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

        /// <summary>销毁全部空闲对象并释放缓冲区池，重复调用无副作用</summary>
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

        /// <summary>从空闲栈取一个对象，无可用对象时新建并订阅完成事件</summary>
        /// <returns>可直接使用的参数对象</returns>
        private SocketAsyncEventArgs TakeOrCreate()
        {
            SocketAsyncEventArgs args;
            if (_freeItems.TryPop(out args)) return args;

            args = new SocketAsyncEventArgs();
            args.Completed += HandleCompleted;
            return args;
        }

        /// <summary>完成事件统一入口，按 UserToken 分发到对应 owner；无 owner 时记录警告并丢弃</summary>
        /// <param name="sender">参数对象自身</param>
        /// <param name="args">已完成的参数对象</param>
        private void HandleCompleted(object sender, SocketAsyncEventArgs args)
        {
            var owner = args.UserToken as ISocketOperationOwner;
            if (owner == null)
            {
                _log.Warn("SocketAsyncEventArgs 完成回调缺少 ISocketOperationOwner，操作 {0} 被忽略。", args.LastOperation);
                return;
            }

            owner.OnSocketOperationCompleted(args);
        }

        /// <summary>退订完成事件后释放对象，释放异常降级为错误日志</summary>
        /// <param name="args">待销毁对象</param>
        private void DisposeArgs(SocketAsyncEventArgs args)
        {
            args.Completed -= HandleCompleted;
            try
            {
                args.Dispose();
            }
            catch (Exception ex)
            {
                _log.Error(ex, "释放 SocketAsyncEventArgs 异常");
            }
        }
    }
}
