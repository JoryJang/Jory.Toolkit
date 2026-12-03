using System;
using System.Collections.Concurrent;
using System.Net.Sockets;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// SocketAsyncEventArgs对象池，用于复用异步操作对象
    /// 减少频繁创建和销毁带来的性能开销，降低GC压力
    /// </summary>
    public sealed class SocketAsyncEventArgsStack : IDisposable
    {
        #region 私有字段

        /// <summary>
        /// 线程安全的栈，存储空闲的SocketAsyncEventArgs对象
        /// </summary>
        private ConcurrentStack<SocketAsyncEventArgs> MyStack = new ConcurrentStack<SocketAsyncEventArgs>();

        #endregion

        #region 公共构造函数

        /// <summary>
        /// 初始化SocketAsyncEventArgsStack实例
        /// </summary>
        /// <param name="copyDataUseBufferStack">是否使用BufferStack管理数据缓冲区</param>
        /// <param name="bufferSize">每个缓冲区的大小（字节）</param>
        public SocketAsyncEventArgsStack(bool copyDataUseBufferStack = false, int bufferSize = 1024)
        {
            CopyDataUseBufferStack = copyDataUseBufferStack;
            // 初始化缓冲区栈（默认每个块1024字节，每个段5*32个块）
            BufferStack = new BufferStack(bufferSize, 5 * 32);
        }

        #endregion

        #region 公共属性

        /// <summary>
        /// 缓冲区栈，用于管理数据缓冲区的分配与释放
        /// </summary>
        public BufferStack BufferStack { get; private set; }

        /// <summary>
        /// 是否使用BufferStack复制数据（而非直接使用外部缓冲区）
        /// </summary>
        public bool CopyDataUseBufferStack { get; private set; }

        #endregion

        #region 公共方法

        /// <summary>
        /// 释放资源（清空对象池和缓冲区栈）
        /// </summary>
        public void Dispose()
        {
            MyStack?.Clear();
            MyStack = null;

            BufferStack?.Dispose();
            BufferStack = null;
        }

        /// <summary>
        /// 从对象池获取一个SocketAsyncEventArgs对象
        /// 若池为空则创建新对象，并根据需要配置缓冲区
        /// </summary>
        /// <param name="data">需要关联到对象的初始数据（可选）</param>
        /// <returns>配置好的SocketAsyncEventArgs对象</returns>
        public SocketAsyncEventArgs Pop(byte[] data = null)
        {
            SocketAsyncEventArgs ret;

            // 尝试从栈中获取空闲对象
            if (!MyStack.TryPop(out ret))
            {
                // 池中无对象，创建新实例
                ret = new SocketAsyncEventArgs();
            }

            // 配置缓冲区（根据标志决定是否使用BufferStack）
            if (CopyDataUseBufferStack || data == null)
                BufferStack.SetBuffer(ret, data);
            else
                ret.SetBuffer(data, 0, data.Length);

            return ret;
        }

        /// <summary>
        /// 将SocketAsyncEventArgs对象归还到对象池
        /// 清理对象状态以复用
        /// </summary>
        /// <param name="args">需要归还的对象</param>
        public void Push(SocketAsyncEventArgs args)
        {
            // 清理对象关联的资源
            args.AcceptSocket = null;    // 清除接受的Socket
            args.UserToken = null;       // 清除用户数据
            args.RemoteEndPoint = null;  // 清除远程端点

            // 若使用BufferStack，释放缓冲区
            if (CopyDataUseBufferStack)
                BufferStack.FreeBuffer(args);

            // 清除缓冲区引用
            args.SetBuffer(null, 0, 0);

            // 推回栈中复用
            MyStack.Push(args);
        }

        #endregion
    }
}