using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Logging;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP 客户端连接：单次连接管理、会话创建与收发转发，不做自动重连。
    /// 每次连接成功创建新的 TcpSession，旧会话在下次连接或关闭时释放。
    /// </summary>
    /// <remarks>重连由上层 <see cref="ReconnectManager"/> 负责，本类只上报连接结果。</remarks>
    public sealed class TcpClientConnection : IDisposable
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(TcpClientConnection));

        /// <summary>保护会话引用、分包器引用与生命周期判断的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>连接发起器，只负责单次连接尝试</summary>
        private readonly TcpConnector _connector;

        /// <summary>当前会话，未连接或已断开时为 null</summary>
        private TcpSession _session;

        /// <summary>当前会话使用的分包器，随会话一起释放</summary>
        private IPacketReader _currentReader;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <param name="host">IP 地址或主机名（主机名在此处同步解析为 IPv4 地址）</param>
        /// <param name="port">服务端端口</param>
        /// <exception cref="ArgumentException"><paramref name="host"/> 为空</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 超出 1 至 65535</exception>
        /// <exception cref="SocketException">主机名解析失败</exception>
        public TcpClientConnection(string host, int port)
            : this(CreateEndPoint(host, port))
        {
        }

        /// <param name="endPoint">服务端端点</param>
        /// <exception cref="ArgumentNullException"><paramref name="endPoint"/> 为 null</exception>
        public TcpClientConnection(EndPoint endPoint)
        {
            if (endPoint == null) throw new ArgumentNullException(nameof(endPoint));

            ServerEndPoint = endPoint;

            _connector = new TcpConnector();
            _connector.Connected += OnConnectorConnected;
            _connector.ConnectFailed += OnConnectorConnectFailed;
            _connector.ConnectError += OnConnectorConnectError;
        }

        /// <summary>服务端端点</summary>
        public EndPoint ServerEndPoint { get; }

        /// <summary>连接成功后立即发送的负载</summary>
        public byte[] ConnectPayload { get; set; }

        /// <summary>当前会话，未连接时为 null</summary>
        public TcpSession Session => Volatile.Read(ref _session);

        /// <summary>当前是否存在可用会话（已创建且未关闭）</summary>
        public bool IsConnected
        {
            get
            {
                TcpSession session = Volatile.Read(ref _session);
                return session != null && !session.IsClosed;
            }
        }

        /// <summary>
        /// 分包器工厂：每次连接成功调用一次，产出的实例由本类随会话释放。
        /// 需在 Start 之前设置；为 null 时不分包。
        /// </summary>
        public Func<IPacketReader> PacketReaderFactory { get; set; }

        /// <summary>单次连接超时（毫秒），小于等于 0 表示不限制</summary>
        public int ConnectTimeout
        {
            get { return _connector.ConnectTimeout; }
            set { _connector.ConnectTimeout = value; }
        }

        /// <summary>单次接收缓冲区字节数，需在 Start 之前设置</summary>
        public int ReceiveBufferSize { get; set; } = TcpSession.DefaultReceiveBufferSize;

        /// <summary>调用方附加的业务数据，建立会话时同步写入 Session.Tag</summary>
        public object Tag { get; set; }

        /// <summary>连接已建立并创建会话后触发</summary>
        public event Action<TcpClientConnection> Connected;

        /// <summary>连接关闭，参数为关闭原因；正常关闭时为 null</summary>
        public event Action<TcpClientConnection, Exception> Closed;

        /// <summary>收到原始数据块时触发</summary>
        public event Action<TcpClientConnection, byte[]> DataReceived;

        /// <summary>分包器解析出完整包时触发</summary>
        public event Action<TcpClientConnection, IList<byte[]>> PacketsReceived;

        /// <summary>未处理异常时触发</summary>
        public event Action<TcpClientConnection, Exception> Error;

        /// <summary>单次连接失败，参数依次为：端点、错误码</summary>
        public event Action<TcpClientConnection, EndPoint, SocketError> ConnectFailed;

        /// <summary>当前会话可写状态变化，参数为当前是否可写</summary>
        public event Action<TcpClientConnection, bool> BackpressureChanged;

        /// <summary>发起一次连接尝试（幂等：已在连接中时忽略）</summary>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        public void Start()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);

            _connector.Start(ServerEndPoint);
        }

        /// <summary>取消连接并关闭当前会话</summary>
        public void Stop()
        {
            _connector.Stop();
            CloseSession(null);
        }

        /// <summary>发送整段字节</summary>
        /// <param name="data">待发送数据，不可为 null</param>
        /// <returns>已入队为 true；无可用会话时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        /// <summary>发送字节段，转发给当前会话</summary>
        /// <param name="data">源缓冲区</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">发送字节数</param>
        /// <returns>已入队为 true；无可用会话或参数为无效空段时为 false</returns>
        public bool Send(byte[] data, int offset, int count)
        {
            TcpSession session = Volatile.Read(ref _session);
            return session != null && session.Send(data, offset, count);
        }

        /// <summary>退订全部事件、释放连接器与当前会话，重复调用无副作用</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _connector.Connected -= OnConnectorConnected;
            _connector.ConnectFailed -= OnConnectorConnectFailed;
            _connector.ConnectError -= OnConnectorConnectError;
            _connector.Dispose();

            CloseSession(null);

            Tag = null;
            Connected = null;
            Closed = null;
            DataReceived = null;
            PacketsReceived = null;
            Error = null;
            ConnectFailed = null;
            BackpressureChanged = null;
        }

        /// <summary>
        /// 连接成功回调：创建会话、挂接事件并保存引用，随后启动接收与握手负载发送。
        /// 已释放时直接关闭套接字；构造或启动失败时进入关闭流程。
        /// </summary>
        /// <param name="socket">新建立的套接字，所有权转移给会话</param>
        /// <param name="endPoint">服务端端点</param>
        private void OnConnectorConnected(Socket socket, EndPoint endPoint)
        {
            TcpSession session;
            IPacketReader reader = null;

            lock (_sync)
            {
                if (_disposed != 0)
                {
                    SafeClose(socket);
                    return;
                }

                try
                {
                    Func<IPacketReader> factory = PacketReaderFactory;
                    reader = factory == null ? null : factory();
                    session = new TcpSession(socket, null, reader, ReceiveBufferSize);
                }
                catch (Exception ex)
                {
                    SafeClose(socket);
                    DisposeReader(reader);
                    RaiseError(ex);
                    return;
                }

                session.DataReceived += OnSessionDataReceived;
                session.PacketsReceived += OnSessionPacketsReceived;
                session.Closed += OnSessionClosed;
                session.Error += OnSessionError;
                session.BackpressureChanged += OnSessionBackpressureChanged;
                session.Tag = Tag;

                _currentReader = reader;
                Volatile.Write(ref _session, session);
            }

            try
            {
                RaiseConnected();
                session.Start();

                byte[] payload = ConnectPayload;
                if (payload != null && payload.Length > 0) session.Send(payload);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
                CloseSession(ex);
            }
        }

        /// <summary>转发连接器的单次连接失败事件</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="error">套接字错误码</param>
        private void OnConnectorConnectFailed(EndPoint endPoint, SocketError error)
        {
            var handler = ConnectFailed;
            if (handler == null) return;

            try
            {
                handler(this, endPoint, error);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "连接失败回调异常");
            }
        }

        /// <summary>把连接器异常转发到 Error 事件</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="exception">待上报异常</param>
        private void OnConnectorConnectError(EndPoint endPoint, Exception exception)
        {
            RaiseError(exception);
        }

        /// <summary>会话数据回调转发</summary>
        /// <param name="session">来源会话</param>
        /// <param name="data">本次接收的数据副本</param>
        private void OnSessionDataReceived(TcpSession session, byte[] data)
        {
            var handler = DataReceived;
            if (handler == null) return;

            try
            {
                handler(this, data);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>会话完整包回调转发</summary>
        /// <param name="session">来源会话</param>
        /// <param name="packets">本次解析出的完整包</param>
        private void OnSessionPacketsReceived(TcpSession session, IList<byte[]> packets)
        {
            var handler = PacketsReceived;
            if (handler == null) return;

            try
            {
                handler(this, packets);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>会话异常转发到 Error 事件</summary>
        /// <param name="session">出错会话</param>
        /// <param name="exception">待上报异常</param>
        private void OnSessionError(TcpSession session, Exception exception)
        {
            RaiseError(exception);
        }

        /// <summary>转发会话可写状态变化</summary>
        /// <param name="session">来源会话</param>
        /// <param name="writable">当前是否可写</param>
        private void OnSessionBackpressureChanged(TcpSession session, bool writable)
        {
            var handler = BackpressureChanged;
            if (handler == null) return;

            try
            {
                handler(this, writable);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>会话关闭回调，进入统一关闭流程</summary>
        /// <param name="session">已关闭会话</param>
        /// <param name="reason">关闭原因，正常关闭时为 null</param>
        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            CloseSession(reason);
        }

        /// <summary>释放当前会话与分包器并触发 Closed；是否重建连接由上层决定</summary>
        /// <param name="reason">关闭原因，正常关闭时为 null</param>
        private void CloseSession(Exception reason)
        {
            TcpSession session;
            IPacketReader reader;

            lock (_sync)
            {
                session = _session;
                reader = _currentReader;
                Volatile.Write(ref _session, null);
                _currentReader = null;
            }

            if (session != null)
            {
                session.DataReceived -= OnSessionDataReceived;
                session.PacketsReceived -= OnSessionPacketsReceived;
                session.Closed -= OnSessionClosed;
                session.Error -= OnSessionError;
                session.BackpressureChanged -= OnSessionBackpressureChanged;
                session.Dispose();
            }

            DisposeReader(reader);

            if (session != null) RaiseClosed(reason);
        }

        /// <summary>触发连接建立事件，订阅者异常转投 Error 事件</summary>
        private void RaiseConnected()
        {
            var handler = Connected;
            if (handler == null) return;

            try
            {
                handler(this);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>触发连接关闭事件，回调自身异常仅写错误日志</summary>
        /// <param name="reason">关闭原因，正常关闭时为 null</param>
        private void RaiseClosed(Exception reason)
        {
            var handler = Closed;
            if (handler == null) return;

            try
            {
                handler(this, reason);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "连接关闭回调异常");
            }
        }

        /// <summary>触发错误事件；无订阅者时降级为警告日志</summary>
        /// <param name="exception">待上报异常</param>
        private void RaiseError(Exception exception)
        {
            var handler = Error;
            if (handler == null)
            {
                _log.Warn(exception, "客户端连接异常未被处理");
                return;
            }

            try
            {
                handler(this, exception);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "错误回调异常");
            }
        }

        /// <summary>释放分包器，异常降级为警告</summary>
        /// <param name="reader">待释放分包器，可为 null</param>
        private static void DisposeReader(IPacketReader reader)
        {
            if (reader == null) return;

            try
            {
                reader.Dispose();
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "释放分包器异常");
            }
        }

        /// <summary>
        /// 把主机名与端口解析为端点。主机名在此处一次解析为 IPv4 地址，
        /// 因为 SocketAsyncEventArgs.RemoteEndPoint 不接受 DnsEndPoint。
        /// </summary>
        /// <param name="host">IP 地址或主机名</param>
        /// <param name="port">端口</param>
        /// <returns>解析得到的端点</returns>
        /// <exception cref="ArgumentException"><paramref name="host"/> 为空</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 超出 1 至 65535</exception>
        /// <exception cref="SocketException">解析结果为空</exception>
        private static EndPoint CreateEndPoint(string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("主机名不能为空", nameof(host));
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            IPAddress address;
            if (IPAddress.TryParse(host, out address)) return new IPEndPoint(address, port);

            // SocketAsyncEventArgs.RemoteEndPoint 不接受 DnsEndPoint，此处一次解析为 IP
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            if (addresses == null || addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            foreach (IPAddress item in addresses)
            {
                if (item.AddressFamily == AddressFamily.InterNetwork) return new IPEndPoint(item, port);
            }

            return new IPEndPoint(addresses[0], port);
        }

        /// <summary>关闭套接字，异常降级为警告</summary>
        /// <param name="socket">待关闭套接字，为 null 时忽略</param>
        private static void SafeClose(Socket socket)
        {
            if (socket == null) return;

            try
            {
                socket.Close();
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "关闭 Socket 异常");
            }
        }
    }
}
