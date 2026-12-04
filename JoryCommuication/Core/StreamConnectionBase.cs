using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jory.Communication
{
    /// <summary>
    /// 流式双工连接的公共实现基类：统一"未打开/已释放"校验与数据、分包事件分发。
    /// </summary>
    /// <remarks>
    /// 发送不再在门面层加锁：底层内核（会话发送队列、串口写锁）以整段字节入队，
    /// 报文之间不会交叉，额外串行化只会降低并发吞吐。
    /// </remarks>
    public abstract class StreamConnectionBase : ConnectionBase, IStreamConnection
    {
        /// <summary>创建流式连接实例</summary>
        /// <param name="name">实例名</param>
        protected StreamConnectionBase(string name)
            : base(name)
        {
        }

        /// <summary>收到原始数据块时触发</summary>
        public event EventHandler<DataReceivedEventArgs> DataReceived;

        /// <summary>分包器解析出一个及以上完整包时触发</summary>
        public event EventHandler<SessionPacketsEventArgs> PacketsReceived;

        /// <summary>
        /// 发送数据。返回"已受理（入队）"而非"已送达"，送达失败经 StateChanged/ErrorOccurred 上报。
        /// </summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="ct">只约束本次发送动作</param>
        /// <returns>发送动作完成的 Task</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        /// <exception cref="InvalidOperationException">实例未打开</exception>
        public async Task SendAsync(byte[] data, CancellationToken ct = default(CancellationToken))
        {
            if (data == null) throw new ArgumentNullException("data");
            ThrowIfDisposed();
            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法发送。");

            try
            {
                await SendCoreAsync(data, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
                throw;
            }
        }

        /// <summary>子类实现：把数据交给底层内核</summary>
        /// <param name="data">待发送负载</param>
        /// <param name="ct">只约束本次发送动作</param>
        /// <returns>发送动作完成的 Task</returns>
        protected abstract Task SendCoreAsync(byte[] data, CancellationToken ct);

        /// <summary>供子类上报接收数据，订阅者异常转投 <see cref="ConnectionBase.ErrorOccurred"/></summary>
        /// <param name="data">本次接收的字节副本</param>
        /// <param name="remote">来源描述，可为 null</param>
        protected void RaiseData(byte[] data, string remote)
        {
            EventHandler<DataReceivedEventArgs> handler = DataReceived;
            if (handler == null) return;

            try
            {
                handler(this, new DataReceivedEventArgs(data, remote));
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>供子类上报分包结果，订阅者异常转投 <see cref="ConnectionBase.ErrorOccurred"/></summary>
        /// <param name="packets">本次解析出的完整包</param>
        /// <param name="remote">来源描述，可为 null</param>
        protected void RaisePackets(IList<byte[]> packets, string remote)
        {
            EventHandler<SessionPacketsEventArgs> handler = PacketsReceived;
            if (handler == null) return;

            try
            {
                handler(this, new SessionPacketsEventArgs(packets, remote));
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>释放实现：在基类关闭并清空公共事件后清空流式事件</summary>
        /// <param name="disposing">为 true 表示由 Dispose 调用</param>
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            DataReceived = null;
            PacketsReceived = null;
        }
    }
}
