using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP会话管理类，封装TCP连接的建立、数据收发及会话管理功能
    /// 实现IDisposable接口以确保资源正确释放
    /// </summary>
    public class TcpSession : IDisposable
    {
        #region 字段与构造函数

        /// <summary>
        /// 初始化TCP会话
        /// </summary>
        /// <param name="client">已建立连接的Socket客户端</param>
        /// <param name="packetReader">数据包解析器（可选）</param>
        /// <param name="asyncEventArgsStack">SocketAsyncEventArgs对象池（可选，用于资源复用）</param>
        public TcpSession(Socket client, IPacketReader packetReader = null, SocketAsyncEventArgsStack asyncEventArgsStack = null)
        {
            if (client == null)
                throw new ArgumentNullException(nameof(client), "客户端Socket不能为空");

            // 初始化默认配置
            DefaultBufferSize = 9604;
            AsyncEventArgsStack = asyncEventArgsStack;
            Client = client;
            RemoteEndPoint = client.RemoteEndPoint;
            SessionId = Guid.NewGuid();
            LastActiveTime = DateTime.Now;

            // 初始化数据包解析器
            if (packetReader != null)
            {
                PacketReader = packetReader;
                PacketReader.Reset();
            }
        }

        #endregion

        #region 事件定义

        /// <summary>
        /// 会话关闭时触发
        /// </summary>
        public event EventHandler Closed;

        /// <summary>
        /// 接收到原始字节数据时触发
        /// </summary>
        public event Action<byte[], int> DataReceived;

        /// <summary>
        /// 数据包解析完成时触发
        /// </summary>
        public event Action<IEnumerable<byte[]>> PacketRead;

        #endregion

        #region 属性

        /// <summary>
        /// SocketAsyncEventArgs对象池，用于复用异步操作对象，减少GC
        /// </summary>
        public SocketAsyncEventArgsStack AsyncEventArgsStack { get; private set; }

        /// <summary>
        /// 当前会话关联的Socket客户端
        /// </summary>
        public Socket Client { get; private set; }

        /// <summary>
        /// 指示当前会话是否处于连接状态
        /// </summary>
        public bool Connected => Client != null && Client.Connected;

        /// <summary>
        /// 默认缓冲区大小（用于数据收发）
        /// </summary>
        public int DefaultBufferSize { get; set; }

        /// <summary>
        /// 最后一次活动时间（数据收发时更新）
        /// </summary>
        public DateTime LastActiveTime { get; set; }

        /// <summary>
        /// 数据包解析器，用于将字节流解析为完整数据包
        /// </summary>
        public IPacketReader PacketReader { get; private set; }

        /// <summary>
        /// 会话唯一标识
        /// </summary>
        public Guid SessionId { get; private set; }

        /// <summary>
        /// 自定义附加数据
        /// </summary>
        public object Tag { get; set; }

        /// <summary>
        /// 远程端点信息
        /// </summary>
        private EndPoint RemoteEndPoint { get; set; }

        #endregion

        #region 公共方法

        /// <summary>
        /// 关闭TCP会话
        /// </summary>
        public void Close()
        {
            if (Client == null) return;

            lock (this)
            {
                SocketAsyncEventArgs args = null;
                try
                {
                    args = PopAsyncEventArgs();
                    args.DisconnectReuseSocket = false;

                    // 关闭发送和接收通道
                    Client.Shutdown(SocketShutdown.Both);

                    // 异步断开连接
                    if (!Client.DisconnectAsync(args))
                    {
                        SocketAsync_Completed(Client, args);
                    }
                    args = null; // 标记为已处理，避免重复归还
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError($"[{RemoteEndPoint}] 关闭连接出错：{ex}");
                }
                finally
                {
                    if (args != null)
                        PushAsyncEventArgs(args);
                }
            }
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this); // 告知GC无需调用Finalize
        }

        /// <summary>
        /// 异步接收数据
        /// </summary>
        public void ReceiveAsync()
        {
            if (!Connected) return;

            SocketAsyncEventArgs args = null;
            try
            {
                args = PopAsyncEventArgs();

                // 发起异步接收，若同步完成则直接处理
                if (!Client.ReceiveAsync(args))
                {
                    SocketAsync_Completed(Client, args);
                }
                args = null; // 标记为已处理
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceInformation($"[{RemoteEndPoint}] 接收消息异常：{ex}");
                Close();
            }
            finally
            {
                if (args != null)
                    PushAsyncEventArgs(args);
            }
        }

        /// <summary>
        /// 异步发送数据
        /// </summary>
        /// <param name="data">要发送的字节数组</param>
        /// <returns>0：成功；-1：参数错误或未连接；-2：发送异常</returns>
        public int SendAsync(byte[] data)
        {
            if (data == null || data.Length == 0 || !Connected)
                return -1;

            SocketAsyncEventArgs args = null;
            try
            {
                args = PopAsyncEventArgs(data);

                // 发起异步发送，若同步完成则直接处理
                if (!Client.SendAsync(args))
                {
                    SocketAsync_Completed(Client, args);
                }
                args = null; // 标记为已处理
                return 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceInformation($"[{RemoteEndPoint}] 发送消息错误：{ex}");
                return -2;
            }
            finally
            {
                if (args != null)
                    PushAsyncEventArgs(args);
            }
        }

        /// <summary>
        /// 同步发送数据（阻塞当前线程直到发送完成）
        /// </summary>
        /// <param name="data">要发送的字节数组</param>
        /// <returns>发送的字节数；-1：参数错误或未连接；-2：发送异常</returns>
        public int SendSync(byte[] data)
        {
            if (data == null || data.Length == 0 || !Connected)
                return -1;

            try
            {
                // 同步发送数据，返回实际发送的字节数
                int bytesSent = Client.Send(data, 0, data.Length, SocketFlags.None);
                LastActiveTime = DateTime.Now; // 更新活动时间
                return bytesSent;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceInformation($"[{RemoteEndPoint}] 同步发送消息错误：{ex}");
                return -2;
            }
        }

        #endregion

        #region 受保护方法

        /// <summary>
        /// 资源释放核心方法
        /// </summary>
        /// <param name="disposing">是否释放托管资源</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 释放托管资源
                if (Connected)
                    Close();

                // 清理引用，帮助GC回收
                Tag = null;
                RemoteEndPoint = null;
                DataReceived = null;
                Closed = null;
                PacketRead = null;
                AsyncEventArgsStack = null;
            }

            // 此处可释放非托管资源（当前类中无直接持有的非托管资源）
        }

        /// <summary>
        /// 预处理接收到的原始数据并触发事件
        /// </summary>
        /// <param name="buffer">数据缓冲区</param>
        /// <param name="offset">数据起始偏移量</param>
        /// <param name="length">数据长度</param>
        protected virtual void PreDataReceived(byte[] buffer, int offset, int length)
        {
            DataReceived?.Invoke(
                buffer.Skip(offset).Take(length).ToArray(), // 复制有效数据
                length
            );
        }

        /// <summary>
        /// 预处理解析后的数据包并触发事件
        /// </summary>
        /// <param name="packets">解析后的数据包集合</param>
        protected virtual void PrePacketRead(IEnumerable<byte[]> packets)
        {
            PacketRead?.Invoke(packets);
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 执行实际的关闭操作
        /// </summary>
        private void _Close()
        {
            if (Client == null) return;

            Socket closingSocket = Client;
            Client = null; // 标记为已关闭

            try
            {
                // 30秒超时关闭
                closingSocket.Close(30 * 1000);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"[{RemoteEndPoint}] 关闭连接出错：{ex}");
            }

            // 触发关闭事件
            Closed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 从对象池获取SocketAsyncEventArgs（若无则创建）
        /// </summary>
        /// <param name="data">发送数据（仅发送操作时使用）</param>
        /// <returns>SocketAsyncEventArgs实例</returns>
        private SocketAsyncEventArgs PopAsyncEventArgs(byte[] data = null)
        {
            SocketAsyncEventArgs args;

            if (AsyncEventArgsStack != null)
            {
                args = AsyncEventArgsStack.Pop(data);
            }
            else
            {
                // 无对象池时创建新实例
                args = new SocketAsyncEventArgs();
                int bufferSize = data == null ? DefaultBufferSize : data.Length;
                byte[] buffer = new byte[bufferSize];

                // 若有发送数据则复制到缓冲区
                if (data != null && data.Length > 0)
                {
                    Buffer.BlockCopy(data, 0, buffer, 0, Math.Min(data.Length, bufferSize));
                }

                args.SetBuffer(buffer, 0, bufferSize);
            }

            // 绑定完成事件
            args.Completed += SocketAsync_Completed;
            return args;
        }

        /// <summary>
        /// 处理断开连接操作结果
        /// </summary>
        private void ProcessDisconnect(SocketAsyncEventArgs e)
        {
            Closed?.Invoke(this, EventArgs.Empty);
            Client?.Dispose();
            Client = null;
        }

        /// <summary>
        /// 处理接收数据操作结果
        /// </summary>
        private void ProcessReceive(SocketAsyncEventArgs e)
        {
            if (e.SocketError == SocketError.Success && e.BytesTransferred > 0)
            {
                LastActiveTime = DateTime.Now; // 更新活动时间

                try
                {
                    // 触发原始数据接收事件
                    PreDataReceived(e.Buffer, e.Offset, e.BytesTransferred);

                    // 若有解析器则进行数据包解析
                    if (PacketReader != null)
                    {
                        byte[][] packets = PacketReader.TryReadPackets(e.Buffer, e.Offset, e.BytesTransferred);
                        if (packets != null && packets.Length > 0)
                        {
                            PrePacketRead(packets);
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine($"处理接收数据异常：{ex}");
                }

                // 继续接收下一批数据
                ReceiveAsync();
            }
            else
            {
                System.Diagnostics.Trace.TraceInformation(
                    $"[{RemoteEndPoint}] 接收操作异常 - 错误码：{e.SocketError}，传输字节：{e.BytesTransferred}，连接将关闭");
                Close();
            }
        }

        /// <summary>
        /// 处理发送数据操作结果
        /// </summary>
        private void ProcessSend(SocketAsyncEventArgs e)
        {
            if (e.SocketError == SocketError.Success)
            {
                LastActiveTime = DateTime.Now; // 更新活动时间
                //System.Diagnostics.Debug.WriteLine($"发送成功 {e.BytesTransferred} 字节");
            }
            else
            {
                System.Diagnostics.Trace.TraceInformation($"[{RemoteEndPoint}] 发送操作异常 - 错误码：{e.SocketError}");
            }
        }

        /// <summary>
        /// 将SocketAsyncEventArgs归还到对象池（或清理资源）
        /// </summary>
        private void PushAsyncEventArgs(SocketAsyncEventArgs args)
        {
            // 解除事件绑定，避免内存泄漏
            args.Completed -= SocketAsync_Completed;

            if (AsyncEventArgsStack != null)
            {
                AsyncEventArgsStack.Push(args);
            }
            else
            {
                // 无对象池时清理缓冲区
                args.SetBuffer(null, 0, 0);
            }
        }

        /// <summary>
        /// 异步操作完成事件处理
        /// </summary>
        private void SocketAsync_Completed(object sender, SocketAsyncEventArgs e)
        {
            // 根据最后一次操作类型分发处理
            switch (e.LastOperation)
            {
                case SocketAsyncOperation.Disconnect:
                    ProcessDisconnect(e);
                    break;
                case SocketAsyncOperation.Receive:
                    ProcessReceive(e);
                    break;
                case SocketAsyncOperation.Send:
                case SocketAsyncOperation.SendTo:
                    ProcessSend(e);
                    break;
                // 其他操作类型暂不处理
                default:
                    break;
            }

            // 归还资源到对象池
            PushAsyncEventArgs(e);
        }

        #endregion
    }
}