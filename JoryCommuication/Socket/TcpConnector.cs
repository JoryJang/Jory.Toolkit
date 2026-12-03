using System;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Linq;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP连接管理器，负责异步建立TCP连接并处理重连逻辑
    /// 实现IDisposable接口以释放资源
    /// </summary>
    public sealed class TcpConnector : IDisposable
    {
        #region 私有字段

        /// <summary>
        /// 异步操作参数对象，复用以减少GC
        /// </summary>
        private SocketAsyncEventArgs AsyncArg = new SocketAsyncEventArgs();

        /// <summary>
        /// 取消连接标志（用于停止重连循环）
        /// </summary>
        private bool cancelFlag = false;

        #endregion

        #region 公共构造函数

        /// <summary>
        /// 初始化TcpConnector实例，注册异步操作完成事件
        /// </summary>
        public TcpConnector()
        {
            AsyncArg.Completed += AsyncArg_Completed;
        }

        #endregion

        #region 公共事件

        /// <summary>
        /// TCP连接建立完成时触发（无论成功或失败）
        /// </summary>
        public event EventHandler TcpConnected;

        #endregion

        #region 公共方法

        /// <summary>
        /// 取消当前正在进行的连接尝试
        /// </summary>
        public void CancelConnectAsync()
        {
            cancelFlag = true;

            // 若存在远程端点，则取消连接操作
            if (AsyncArg.RemoteEndPoint == null)
                return;

            try
            {
                Socket.CancelConnectAsync(this.AsyncArg);
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        /// <summary>
        /// 异步连接到指定端点
        /// </summary>
        /// <param name="endpoint">目标服务器端点</param>
        /// <param name="dataToSend">连接建立后立即发送的数据（可选）</param>
        /// <param name="ConnectedCallback">连接成功后的回调函数（可选）</param>
        /// <param name="protocolType">协议类型（默认TCP）</param>
        public void ConnectAsync(
            EndPoint endpoint,
            byte[] dataToSend = null,
            Action<Socket> ConnectedCallback = null,
            ProtocolType protocolType = ProtocolType.Tcp)
        {
            // 重置取消标志
            cancelFlag = false;

            // 若正在连接中，则不重复调用
            if (AsyncArg.RemoteEndPoint != null)
            {
                Debug.WriteLine($"TcpConnector正在连接{AsyncArg.RemoteEndPoint}中，无法重复调用。");
                return;
            }

            // 配置异步参数
            AsyncArg.RemoteEndPoint = endpoint;          // 目标端点
            AsyncArg.UserToken = ConnectedCallback;      // 回调函数存入UserToken

            // 若有初始数据，则设置发送缓冲区
            if (dataToSend != null && dataToSend.Length > 0)
                AsyncArg.SetBuffer(dataToSend.ToArray(), 0, dataToSend.Length);

            // 发起异步连接
            ConnectAsync(AsyncArg, protocolType);
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            if (AsyncArg != null)
            {
                CancelConnectAsync();
                AsyncArg.Dispose();
            }
            AsyncArg = null;
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 异步操作完成事件处理函数
        /// </summary>
        private void AsyncArg_Completed(object sender, SocketAsyncEventArgs e)
        {
            var remote = e.RemoteEndPoint;

            // 根据操作类型处理（仅关注Connect操作）
            switch (e.LastOperation)
            {
                case SocketAsyncOperation.Connect:
                    // 触发连接完成事件
                    TcpConnected?.Invoke(this, e);

                    if (e.SocketError == SocketError.Success)
                    {
                        // 连接成功：记录日志并执行回调
                        if (e.BytesTransferred > 0)
                            Trace.TraceInformation(
                                "成功连接到：{0},发送成功{1}字节消息{2}",
                                remote,
                                e.BytesTransferred,
                                BitConverter.ToString(e.Buffer, e.Offset, e.BytesTransferred)
                            );
                        else
                            Trace.TraceInformation("成功连接到：{0}", remote);

                        // 执行连接成功回调
                        if (e.UserToken is Action<Socket> callback)
                        {
                            callback(e.ConnectSocket);
                        }

                        // 重置远程端点（允许下次连接）
                        e.RemoteEndPoint = null;
                    }
                    else
                    {
                        // 连接失败：记录日志并尝试重连（若未取消）
                        Trace.TraceInformation("无法连接到：{0},{1}.", remote, e.SocketError);
                        if (!cancelFlag)
                        {
                            // 延迟2秒后重连（使用Task避免阻塞）
                            System.Threading.Tasks.Task.Factory.StartNew(() =>
                            {
                                System.Threading.Thread.Sleep(2000);
                                if (cancelFlag) return;
                                ConnectAsync(e);
                            });
                        }
                    }
                    break;

                // 其他操作类型暂不处理
                default:
                    break;
            }
        }

        /// <summary>
        /// 发起异步连接（内部实现）
        /// </summary>
        private void ConnectAsync(SocketAsyncEventArgs asyncArg, ProtocolType protocolType = ProtocolType.Tcp)
        {
            try
            {
                // 调用Socket.ConnectAsync发起异步连接
                // 若操作同步完成（返回false），则直接调用完成处理
                if (!Socket.ConnectAsync(SocketType.Stream, protocolType, asyncArg))
                {
                    AsyncArg_Completed(null, asyncArg);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError(ex.ToString());
            }
        }

        #endregion
    }
}