using System;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Collections.Generic;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP客户端    /// 封装了TCP客户端的连接管理、数据收发及重连机制
    /// 实现IDisposable接口以确保资源正确释放
    /// </summary>
    public partial class SocketClient : IDisposable
    {
        #region 私有字段

        /// <summary>
        /// TCP连接管理器，负责处理连接建立和重连逻辑
        /// </summary>
        private TcpConnector _connector = new TcpConnector();

        /// <summary>
        /// 协议类型（当前固定为TCP）
        /// </summary>
        private readonly ProtocolType _protocolType = ProtocolType.Tcp;

        /// <summary>
        /// 停止标志，用于控制重连逻辑（true表示主动停止，不重连）
        /// </summary>
        private bool _stopFlag = false;

        #endregion 私有字段

        #region 公共构造函数

        /// <summary>
        /// 初始化SocketClient实例（通过IP地址和端口）
        /// </summary>
        /// <param name="ip">服务器IP地址字符串</param>
        /// <param name="port">服务器端口号</param>
        /// <param name="reader">数据包解析器（可选）</param>
        public SocketClient(string ip, int port, IPacketReader reader = null)
        {
            if (!IPAddress.TryParse(ip, out IPAddress address))
            {
                Trace.TraceError($"输入的IP地址格式不正确: {ip}");
                return;
            }

            ServerEndPoint = new IPEndPoint(address, port);
            PacketReader = reader;
        }

        /// <summary>
        /// 初始化SocketClient实例（通过EndPoint）
        /// </summary>
        /// <param name="endpoint">服务器网络端点</param>
        /// <param name="reader">数据包解析器（可选）</param>
        public SocketClient(EndPoint endpoint, IPacketReader reader = null)
        {
            ServerEndPoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint), "服务器端点不能为空");
            PacketReader = reader;
        }

        #endregion 公共构造函数

        #region 公共事件

        /// <summary>
        /// 连接关闭时触发
        /// </summary>
        public event EventHandler Closed;

        /// <summary>
        /// 连接成功建立时触发
        /// </summary>
        public event EventHandler Connected;

        /// <summary>
        /// 数据包解析完成时触发（当设置了IPacketReader时）
        /// </summary>
        public event Action<IEnumerable<byte[]>> PacketRead;

        /// <summary>
        /// 接收到原始字节数据时触发
        /// </summary>
        public event Action<byte[]> DataReceived;

        #endregion 公共事件

        #region 公共属性

        /// <summary>
        /// 当前TCP会话对象（null表示未连接）
        /// </summary>
        public TcpSession Client { get; private set; }

        /// <summary>
        /// 指示PacketRead事件是否未被订阅
        /// </summary>
        public bool IsPacketReadNull => PacketRead == null;

        /// <summary>
        /// 数据包解析器，用于将字节流解析为完整数据包
        /// </summary>
        public IPacketReader PacketReader { get; private set; }

        /// <summary>
        /// 连接建立后立即发送的数据
        /// </summary>
        public byte[] SendDataWhileConnected { get; set; }

        /// <summary>
        /// 服务器网络端点
        /// </summary>
        public EndPoint ServerEndPoint { get; set; }

        /// <summary>
        /// 自定义附加数据
        /// </summary>
        public object Tag { get; set; }

        #endregion 公共属性

        #region 公共方法

        /// <summary>
        /// 释放当前对象占用的资源
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 重启客户端连接（先停止再重新连接）
        /// </summary>
        public void Restart()
        {
            Stop();
            _stopFlag = false;
            _connector = new TcpConnector(); // 重置连接管理器
            _connector.TcpConnected += Connector_TcpConnected; // 重新订阅连接事件
            _connector.ConnectAsync(ServerEndPoint, SendDataWhileConnected, Reconnected, _protocolType);
        }

        /// <summary>
        /// 启动客户端连接（若已连接则忽略）
        /// </summary>
        public void Start()
        {
            if (Client?.Connected ?? false) return;

            _stopFlag = false;
            _connector.TcpConnected += Connector_TcpConnected;
            _connector.ConnectAsync(ServerEndPoint, SendDataWhileConnected, Reconnected, _protocolType);
        }

        /// <summary>
        /// 停止客户端连接（会触发关闭事件，且不自动重连）
        /// </summary>
        public void Stop()
        {
            _stopFlag = true;
            _connector.CancelConnectAsync(); // 取消正在进行的连接尝试
            Client?.Close(); // 关闭当前会话
        }

        #endregion 公共方法

        #region 保护方法

        /// <summary>
        /// 资源释放核心方法
        /// </summary>
        /// <param name="disposing">是否释放托管资源</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                Stop();
                Client?.Dispose();
                _connector?.Dispose();
                PacketReader?.Dispose();
                Tag = null;

                // 清理事件订阅，避免内存泄漏
                Closed = null;
                Connected = null;
                PacketRead = null;
                DataReceived = null;
            }
        }

        #endregion 保护方法

        #region 私有方法

        /// <summary>
        /// 连接成功事件处理
        /// </summary>
        private void Connector_TcpConnected(object sender, EventArgs e)
        {
            Connected?.Invoke(this, e);
        }

        /// <summary>
        /// TCP会话关闭事件处理
        /// </summary>
        private void Client_Closed(object sender, EventArgs e)
        {
            // 解除事件订阅，避免内存泄漏
            if (sender is TcpSession session)
            {
                session.Closed -= Client_Closed;
                session.PacketRead -= Client_PacketRead;
                session.DataReceived -= Client_DataReceived;
            }

            Closed?.Invoke(this, EventArgs.Empty);

            // 若不是主动停止，则尝试重连
            if (!_stopFlag)
            {
                _connector.ConnectAsync(ServerEndPoint, SendDataWhileConnected, Reconnected, _protocolType);
            }
        }

        /// <summary>
        /// 数据包解析完成事件转发
        /// </summary>
        private void Client_PacketRead(IEnumerable<byte[]> packets)
        {
            PacketRead?.Invoke(packets);
        }

        /// <summary>
        /// 原始数据接收事件转发
        /// </summary>
        private void Client_DataReceived(byte[] data, int length)
        {
            DataReceived?.Invoke(data);
        }

        /// <summary>
        /// 重连成功回调 - 初始化新的TCP会话
        /// </summary>
        private void Reconnected(Socket socket)
        {
            // 释放旧会话资源
            Client?.Dispose();

            // 创建新会话并订阅事件
            Client = new TcpSession(socket, PacketReader);
            Client.Closed += Client_Closed;
            Client.PacketRead += Client_PacketRead;
            Client.DataReceived += Client_DataReceived;

            // 开始异步接收数据
            Client.ReceiveAsync();
        }

        #endregion 私有方法
    }
}