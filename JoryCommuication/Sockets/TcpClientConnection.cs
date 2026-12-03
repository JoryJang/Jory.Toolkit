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
        private readonly object _sync = new object();
        private readonly TcpConnector _connector;
        private readonly Func<IPacketReader> _readerFactory;
        private readonly bool _ownsReaders;
        private readonly Timer _reconnectTimer;

        private TcpSession _session;
        private IPacketReader _currentReader;
        private bool _stopped = true;
        private int _disposed;

        /// <param name="host">IP 地址或主机名（主机名在此处同步解析为 IPv4 地址）</param>
        /// <param name="port">服务端端口</param>
        /// <param name="readerFactory">分包器工厂；每次连接成功调用一次，为 null 时不分包</param>
        public TcpClientConnection(string host, int port, Func<IPacketReader> readerFactory = null)
            : this(CreateEndPoint(host, port), readerFactory, true)
        {
        }

        /// <param name="endPoint">服务端端点</param>
        /// <param name="packetReader">共享分包器实例；生命周期由调用方持有，重连时自动 Reset</param>
        public TcpClientConnection(EndPoint endPoint, IPacketReader packetReader)
            : this(endPoint, packetReader == null ? (Func<IPacketReader>)null : () => packetReader, false)
        {
        }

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

        public object Tag { get; set; }

        public event Action<TcpClientConnection> Connected;

        /// <summary>连接关闭，参数为关闭原因；正常关闭时为 null</summary>
        public event Action<TcpClientConnection, Exception> Closed;

        public event Action<TcpClientConnection, byte[]> DataReceived;

        public event Action<TcpClientConnection, IList<byte[]>> PacketsReceived;

        public event Action<TcpClientConnection, Exception> Error;

        /// <summary>单次连接失败，参数依次为：端点、错误码、尝试次数</summary>
        public event Action<TcpClientConnection, EndPoint, SocketError, int> ConnectFailed;

        /// <summary>已安排重连，参数依次为：端点、尝试次数、延迟毫秒</summary>
        public event Action<TcpClientConnection, EndPoint, int, int> RetryScheduled;

        /// <summary>开始连接（幂等）</summary>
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

        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        public bool Send(byte[] data, int offset, int count)
        {
            TcpSession session = Volatile.Read(ref _session);
            return session != null && session.Send(data, offset, count);
        }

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

        private void OnConnectorConnectError(EndPoint endPoint, Exception exception)
        {
            RaiseError(exception);
        }

        private void OnReconnectTimer(object state)
        {
            lock (_sync)
            {
                if (_stopped || _disposed != 0) return;
            }

            _connector.Start(ServerEndPoint);
        }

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

        private void OnSessionError(TcpSession session, Exception exception)
        {
            RaiseError(exception);
        }

        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            CloseSession(reason);
        }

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
