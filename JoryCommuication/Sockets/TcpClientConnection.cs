using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP 客户端连接：连接管理、自动重连、收发转发。
    /// 每次连接成功创建新的 TcpSession，旧会话在重连前释放。
    /// </summary>
    public sealed class TcpClientConnection : IDisposable
    {
        /// <summary>保护会话引用、分包器引用与停止标记的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>连接发起器，负责单次连接与失败退避</summary>
        private readonly TcpConnector _connector;

        /// <summary>分包器工厂，每次连接成功调用一次，可为 null</summary>
        private readonly Func<IPacketReader> _readerFactory;

        /// <summary>是否由本类释放分包器；共享实例模式下为 false</summary>
        private readonly bool _ownsReaders;

        /// <summary>会话断开后的重连延迟定时器，单次触发</summary>
        private readonly Timer _reconnectTimer;

        /// <summary>当前会话，未连接或已断开时为 null</summary>
        private TcpSession _session;

        /// <summary>当前会话使用的分包器，随会话一起释放</summary>
        private IPacketReader _currentReader;

        /// <summary>停止标记，为 true 时不再发起连接与重连</summary>
        private bool _stopped = true;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <param name="host">IP 地址或主机名（主机名在此处同步解析为 IPv4 地址）</param>
        /// <param name="port">服务端端口</param>
        /// <param name="readerFactory">分包器工厂；每次连接成功调用一次，为 null 时不分包</param>
        /// <exception cref="ArgumentException"><paramref name="host"/> 为空</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 超出 1 至 65535</exception>
        /// <exception cref="SocketException">主机名解析失败</exception>
        public TcpClientConnection(string host, int port, Func<IPacketReader> readerFactory = null)
            : this(CreateEndPoint(host, port), readerFactory, true)
        {
        }

        /// <param name="endPoint">服务端端点</param>
        /// <param name="packetReader">共享分包器实例；生命周期由调用方持有，重连时自动 Reset</param>
        /// <exception cref="ArgumentNullException"><paramref name="endPoint"/> 为 null</exception>
        public TcpClientConnection(EndPoint endPoint, IPacketReader packetReader)
            : this(endPoint, packetReader == null ? (Func<IPacketReader>)null : () => packetReader, false)
        {
        }

        /// <summary>统一构造入口，绑定连接器事件并创建重连定时器</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="readerFactory">分包器工厂，可为 null</param>
        /// <param name="ownsReaders">为 true 表示本类负责释放工厂产出的分包器</param>
        /// <exception cref="ArgumentNullException"><paramref name="endPoint"/> 为 null</exception>
        private TcpClientConnection(EndPoint endPoint, Func<IPacketReader> readerFactory, bool ownsReaders)
        {
            if (endPoint == null) throw new ArgumentNullException(nameof(endPoint));

            ServerEndPoint = endPoint;
            _readerFactory = readerFactory;
            _ownsReaders = ownsReaders && readerFactory != null;

            _connector = new TcpConnector();
            _connector.Connected += OnConnectorConnected;
            _connector.ConnectFailed += OnConnectorConnectFailed;
            _connector.RetryScheduled += OnConnectorRetryScheduled;
            _connector.ConnectError += OnConnectorConnectError;

            _reconnectTimer = new Timer(OnReconnectTimer, null, Timeout.Infinite, Timeout.Infinite);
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

        /// <summary>断线后是否自动重连</summary>
        public bool AutoReconnect
        {
            get { return _connector.AutoReconnect; }
            set { _connector.AutoReconnect = value; }
        }

        /// <summary>首次重连延迟（毫秒），后续按 2 倍退避</summary>
        public int InitialReconnectDelay
        {
            get { return _connector.InitialRetryDelay; }
            set { _connector.InitialRetryDelay = value; }
        }

        /// <summary>重连延迟上限（毫秒）</summary>
        public int MaxReconnectDelay
        {
            get { return _connector.MaxRetryDelay; }
            set { _connector.MaxRetryDelay = value; }
        }

        /// <summary>单次连接超时（毫秒），小于等于 0 表示不限制</summary>
        public int ConnectTimeout
        {
            get { return _connector.ConnectTimeout; }
            set { _connector.ConnectTimeout = value; }
        }

        /// <summary>已建立的连接断开后，延迟多久发起重连（毫秒），默认 500；避免对端 accept 后立即关闭造成热循环</summary>
        public int ReconnectDelay { get; set; } = 500;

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

        /// <summary>单次连接失败，参数依次为：端点、错误码、尝试次数</summary>
        public event Action<TcpClientConnection, EndPoint, SocketError, int> ConnectFailed;

        /// <summary>已安排重连，参数依次为：端点、尝试次数、延迟毫秒</summary>
        public event Action<TcpClientConnection, EndPoint, int, int> RetryScheduled;

        /// <summary>开始连接（幂等）</summary>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        public void Start()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);

            lock (_sync)
            {
                _stopped = false;
            }

            _connector.Start(ServerEndPoint);
        }

        /// <summary>关闭连接并停止自动重连</summary>
        public void Stop()
        {
            lock (_sync)
            {
                _stopped = true;
            }

            StopReconnectTimer();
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

            lock (_sync)
            {
                _stopped = true;
            }

            StopReconnectTimer();
            _connector.Connected -= OnConnectorConnected;
            _connector.ConnectFailed -= OnConnectorConnectFailed;
            _connector.RetryScheduled -= OnConnectorRetryScheduled;
            _connector.ConnectError -= OnConnectorConnectError;
            _connector.Dispose();

            CloseSession(null);
            _reconnectTimer.Dispose();

            Tag = null;
            Connected = null;
            Closed = null;
            DataReceived = null;
            PacketsReceived = null;
            Error = null;
            ConnectFailed = null;
            RetryScheduled = null;
        }

        /// <summary>
        /// 连接成功回调：创建会话、挂接事件并保存引用，随后启动接收与握手负载发送。
        /// 已释放时直接关闭套接字；构造或启动失败时进入关闭与重连流程。
        /// </summary>
        /// <param name="socket">新建立的套接字，所有权转移给会话</param>
        /// <param name="endPoint">服务端端点</param>
        private void OnConnectorConnected(Socket socket, EndPoint endPoint)
        {
            TcpSession session;
            IPacketReader reader;

            lock (_sync)
            {
                if (_disposed != 0)
                {
                    SafeClose(socket);
                    return;
                }

                reader = _readerFactory == null ? null : _readerFactory();

                try
                {
                    session = new TcpSession(socket, null, reader, ReceiveBufferSize);
                }
                catch (Exception ex)
                {
                    SafeClose(socket);
                    if (reader != null && _ownsReaders) reader.Dispose();
                    RaiseError(ex);
                    return;
                }

                session.DataReceived += OnSessionDataReceived;
                session.PacketsReceived += OnSessionPacketsReceived;
                session.Closed += OnSessionClosed;
                session.Error += OnSessionError;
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
        /// <param name="attempt">尝试次数</param>
        private void OnConnectorConnectFailed(EndPoint endPoint, SocketError error, int attempt)
        {
            var handler = ConnectFailed;
            if (handler == null) return;

            try
            {
                handler(this, endPoint, error, attempt);
            }
            catch (Exception ex)
            {
                Trace.TraceError("连接失败回调异常：{0}", ex);
            }
        }

        /// <summary>转发连接器的重连计划事件</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="attempt">已尝试次数</param>
        /// <param name="delay">下次延迟毫秒</param>
        private void OnConnectorRetryScheduled(EndPoint endPoint, int attempt, int delay)
        {
            var handler = RetryScheduled;
            if (handler == null) return;

            try
            {
                handler(this, endPoint, attempt, delay);
            }
            catch (Exception ex)
            {
                Trace.TraceError("重连计划回调异常：{0}", ex);
            }
        }

        /// <summary>把连接器异常转发到 Error 事件</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="exception">待上报异常</param>
        private void OnConnectorConnectError(EndPoint endPoint, Exception exception)
        {
            RaiseError(exception);
        }

        /// <summary>重连延迟到期回调，已停止或已释放时不发起连接</summary>
        /// <param name="state">未使用</param>
        private void OnReconnectTimer(object state)
        {
            lock (_sync)
            {
                if (_stopped || _disposed != 0) return;
            }

            _connector.Start(ServerEndPoint);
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

        /// <summary>会话关闭回调，进入统一关闭与重连流程</summary>
        /// <param name="session">已关闭会话</param>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            CloseSession(reason);
        }

        /// <summary>
        /// 释放当前会话并触发 Closed，随后在允许自动重连时安排下一次连接。
        /// 重连延迟为 0 时立即发起，否则走定时器。
        /// </summary>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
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
                session.Dispose();
            }

            if (reader != null && _ownsReaders) reader.Dispose();

            if (session != null) RaiseClosed(reason);

            bool shouldReconnect;
            lock (_sync)
            {
                shouldReconnect = !_stopped && AutoReconnect && _disposed == 0;
            }

            if (shouldReconnect)
            {
                int delay = ReconnectDelay;
                if (delay <= 0)
                {
                    _connector.Start(ServerEndPoint);
                }
                else
                {
                    _reconnectTimer.Change(delay, Timeout.Infinite);
                }
            }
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
        /// <param name="reason">关闭原因，正常关闭为 null</param>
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
                Trace.TraceError("连接关闭回调异常：{0}", ex);
            }
        }

        /// <summary>触发错误事件；无订阅者时降级为警告日志</summary>
        /// <param name="exception">待上报异常</param>
        private void RaiseError(Exception exception)
        {
            var handler = Error;
            if (handler == null)
            {
                Trace.TraceWarning("客户端连接异常未被处理：{0}", exception);
                return;
            }

            try
            {
                handler(this, exception);
            }
            catch (Exception ex)
            {
                Trace.TraceError("错误回调异常：{0}", ex);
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

        /// <summary>停止重连定时器，定时器已释放时忽略异常</summary>
        private void StopReconnectTimer()
        {
            try
            {
                _reconnectTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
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
                Trace.TraceWarning("关闭 Socket 异常：{0}", ex.Message);
            }
        }
    }
}
