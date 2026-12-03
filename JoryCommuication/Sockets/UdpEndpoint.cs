using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Buffers;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// UDP 端点：绑定本地端口收发数据报，一个类型覆盖三种用法——
    /// 服务端（被动接收任意来源）、客户端（Connect 固定远端后无参发送）、广播/组播。
    /// 接收与发送各自串行：接收循环同一时刻只有一个在途 ReceiveFromAsync，发送队列同一时刻只有一个在途发送。
    /// 数据报边界由协议栈保证，不需要分包器，接收一次即一个完整数据报（可能因缓冲不足被截断）。
    /// </summary>
    public sealed class UdpEndpoint : IDisposable
    {
        public const int DefaultReceiveBufferSize = 8192;
        public const int DefaultMaxPendingSendCount = 1024;

        /// <summary>单次 UDP 负载上限（IPv4 65507 字节）</summary>
        public const int MaxDatagramSize = 65507;

        /// <summary>连续接收失败达到该次数后关闭端点，避免错误风暴下空转</summary>
        private const int MaxConsecutiveReceiveFailures = 16;

        private readonly object _sync = new object();
        private readonly Queue<SendItem> _sendQueue = new Queue<SendItem>();
        private readonly SocketAsyncEventArgs _sendArgs;

        private SocketAsyncEventArgsPool _pool;
        private Socket _socket;
        private EndPoint _remoteEndPoint;
        private ReceiveOwner _receiveOwner;
        private SendItem _currentSend;

        private int _receiveActive;
        private int _sendActive;
        private int _sendInFlight;
        private int _receiveFailureCount;
        private long _lastActiveTicks;
        private int _closed = 1;
        private int _disposed;

        private int _receiveBufferSize = DefaultReceiveBufferSize;
        private int _sendBufferSize;
        private int _ttl;
        private int _maxPendingSendCount = DefaultMaxPendingSendCount;

        /// <param name="localEndPoint">本地绑定端点，端口传 0 由系统分配，Open 后从 <see cref="LocalEndPoint"/> 读取</param>
        public UdpEndpoint(IPEndPoint localEndPoint)
        {
            if (localEndPoint == null) throw new ArgumentNullException(nameof(localEndPoint));

            LocalEndPoint = localEndPoint;
            _sendArgs = new SocketAsyncEventArgs();
            _sendArgs.Completed += OnSendCompleted;
        }

        /// <param name="port">本地端口</param>
        public UdpEndpoint(int port)
            : this(new IPEndPoint(IPAddress.Any, port))
        {
        }

        public UdpEndpoint(IPAddress address, int port)
            : this(new IPEndPoint(address ?? throw new ArgumentNullException(nameof(address)), port))
        {
        }

        /// <summary>实际绑定端点，端口传 0 时在 Open 后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint { get; private set; }

        /// <summary>已连接的固定远端，未连接时为 null</summary>
        public EndPoint RemoteEndPoint => Volatile.Read(ref _remoteEndPoint);

        public bool IsOpen => Volatile.Read(ref _closed) == 0;

        public bool IsConnected => RemoteEndPoint != null;

        /// <summary>单次接收缓冲区字节数；小于数据报长度会导致截断，需在 Open 之前设置</summary>
        public int ReceiveBufferSize
        {
            get { return _receiveBufferSize; }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
                _receiveBufferSize = value;
            }
        }

        /// <summary>发送缓冲区字节数，0 表示保持系统默认</summary>
        public int SendBufferSize
        {
            get { return _sendBufferSize; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
                _sendBufferSize = value;
            }
        }

        /// <summary>是否允许发送广播，需在 Open 之前设置</summary>
        public bool EnableBroadcast { get; set; }

        /// <summary>是否允许端口复用（多实例监听同一组播端口时需要），需在 Open 之前设置</summary>
        public bool ReuseAddress { get; set; }

        /// <summary>是否独占端口，需在 Open 之前设置</summary>
        public bool ExclusiveAddressUse { get; set; }

        /// <summary>IP 生存时间，0 表示保持系统默认</summary>
        public int Ttl
        {
            get { return _ttl; }
            set
            {
                if (value < 0 || value > 255) throw new ArgumentOutOfRangeException(nameof(value));
                _ttl = value;
            }
        }

        /// <summary>组播数据报是否回送给本机，默认 true（同机自测需要）</summary>
        public bool EnableMulticastLoopback { get; set; } = true;

        /// <summary>发送队列积压上限，超出后丢弃新数据报并触发 <see cref="SendFailed"/></summary>
        public int MaxPendingSendCount
        {
            get { return _maxPendingSendCount; }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
                _maxPendingSendCount = value;
            }
        }

        /// <summary>最后一次收发成功的 UTC 时间</summary>
        public DateTime LastActiveTime => new DateTime(Interlocked.Read(ref _lastActiveTicks), DateTimeKind.Utc);

        /// <summary>待发送队列中的数据报数量，不含正在发送的一个</summary>
        public int PendingSendCount
        {
            get { lock (_sync) { return _sendQueue.Count; } }
        }

        public object Tag { get; set; }

        /// <summary>收到一个数据报时触发；空数据报同样触发</summary>
        public event Action<UdpEndpoint, UdpPacket> DatagramReceived;

        /// <summary>单个数据报发送失败（队列积压、不可达、缓冲区不足等），端点保持可用</summary>
        public event Action<UdpEndpoint, EndPoint, SocketError> SendFailed;

        /// <summary>接收失败或被截断；单次失败不影响后续接收</summary>
        public event Action<UdpEndpoint, EndPoint, SocketError> ReceiveFailed;

        /// <summary>收发或用户回调异常，端点可能仍然可用</summary>
        public event Action<UdpEndpoint, Exception> Error;

        /// <summary>端点关闭时触发，参数为关闭原因；主动关闭时为 null</summary>
        public event Action<UdpEndpoint, Exception> Closed;

        /// <summary>
        /// 绑定本地端口并启动接收循环。重复调用无副作用；绑定失败抛出异常（端口占用、无权限等）。
        /// </summary>
        public void Open()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);

            lock (_sync)
            {
                if (_socket != null) return;

                var socket = new Socket(LocalEndPoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    if (ExclusiveAddressUse) socket.ExclusiveAddressUse = true;
                    if (ReuseAddress) socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    if (EnableBroadcast) socket.EnableBroadcast = true;
                    if (_ttl > 0) socket.Ttl = (short)_ttl;
                    if (!EnableMulticastLoopback) socket.MulticastLoopback = false;
                    socket.SetBufferSizes(_receiveBufferSize, _sendBufferSize);
                    socket.Bind(LocalEndPoint);
                }
                catch (Exception)
                {
                    SafeClose(socket);
                    throw;
                }

                if (_pool == null)
                {
                    _pool = new SocketAsyncEventArgsPool(Math.Max(_receiveBufferSize, SegmentBufferPool.DefaultBlockSize), 64);
                }

                _socket = socket;

                var bound = socket.LocalEndPoint as IPEndPoint;
                if (bound != null) LocalEndPoint = bound;

                Volatile.Write(ref _receiveOwner, new ReceiveOwner(this));
                Interlocked.Exchange(ref _receiveFailureCount, 0);
                Interlocked.Exchange(ref _lastActiveTicks, DateTime.UtcNow.Ticks);
                Volatile.Write(ref _closed, 0);
            }

            Trace.TraceInformation("UDP 端点已打开：{0}", LocalEndPoint);
            StartReceive();
        }

        /// <summary>关闭端点；幂等，重复调用不重复触发 <see cref="Closed"/></summary>
        public void Close()
        {
            CloseInternal(null);
        }

        /// <summary>
        /// 连接固定远端：此后 <see cref="Send(byte[])"/> 无需指定端点，且只接收该远端的数据报。
        /// 连接后不可发送到其他端点（Windows 返回 WSAEISCONN），需先 <see cref="Disconnect"/>。
        /// </summary>
        public void Connect(EndPoint remoteEndPoint)
        {
            if (remoteEndPoint == null) throw new ArgumentNullException(nameof(remoteEndPoint));
            if (!(remoteEndPoint is IPEndPoint)) throw new ArgumentException("远端端点必须是 IPEndPoint。", nameof(remoteEndPoint));

            Socket socket = RequireSocket();
            socket.Connect(remoteEndPoint);
            Volatile.Write(ref _remoteEndPoint, CloneEndPoint(remoteEndPoint));
        }

        /// <summary>解除固定远端，恢复可向任意端点发送</summary>
        public void Disconnect()
        {
            Socket socket = Volatile.Read(ref _socket);
            if (socket == null) return;

            try
            {
                socket.Disconnect(false);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("解除 UDP 固定远端异常：{0}", ex.Message);
            }
            finally
            {
                Volatile.Write(ref _remoteEndPoint, null);
            }
        }

        /// <summary>加入组播组，使用系统默认网卡</summary>
        public void JoinMulticastGroup(IPAddress groupAddress)
        {
            JoinMulticastGroup(groupAddress, null);
        }

        /// <param name="groupAddress">组播地址（IPv4 224.0.0.0/4，IPv6 ff00::/8）</param>
        /// <param name="localInterface">本地网卡地址，为 null 时用系统默认</param>
        public void JoinMulticastGroup(IPAddress groupAddress, IPAddress localInterface)
        {
            if (groupAddress == null) throw new ArgumentNullException(nameof(groupAddress));

            Socket socket = RequireSocket();

            if (groupAddress.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var option = localInterface == null
                    ? new IPv6MulticastOption(groupAddress)
                    : new IPv6MulticastOption(groupAddress, localInterface.ScopeId);
                socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.AddMembership, option);
                return;
            }

            var ipv4Option = localInterface == null
                ? new MulticastOption(groupAddress)
                : new MulticastOption(groupAddress, localInterface);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, ipv4Option);
        }

        /// <summary>退出组播组，参数须与加入时一致</summary>
        public void LeaveMulticastGroup(IPAddress groupAddress)
        {
            LeaveMulticastGroup(groupAddress, null);
        }

        public void LeaveMulticastGroup(IPAddress groupAddress, IPAddress localInterface)
        {
            if (groupAddress == null) throw new ArgumentNullException(nameof(groupAddress));

            Socket socket = RequireSocket();

            if (groupAddress.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var option = localInterface == null
                    ? new IPv6MulticastOption(groupAddress)
                    : new IPv6MulticastOption(groupAddress, localInterface.ScopeId);
                socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.DropMembership, option);
                return;
            }

            var ipv4Option = localInterface == null
                ? new MulticastOption(groupAddress)
                : new MulticastOption(groupAddress, localInterface);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, ipv4Option);
        }

        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        /// <summary>发送到已连接的固定远端</summary>
        public bool Send(byte[] data, int offset, int count)
        {
            EndPoint remote = RemoteEndPoint;
            if (remote == null) throw new InvalidOperationException("端点未连接固定远端，请使用 Send(data, remote)。");

            return EnqueueSend(data, offset, count, remote);
        }

        /// <summary>发送到指定远端；数据被拷贝，调用方可立即复用缓冲区</summary>
        public bool Send(byte[] data, EndPoint remoteEndPoint)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length, remoteEndPoint);
        }

        public bool Send(byte[] data, int offset, int count, EndPoint remoteEndPoint)
        {
            if (remoteEndPoint == null) throw new ArgumentNullException(nameof(remoteEndPoint));
            if (!(remoteEndPoint is IPEndPoint)) throw new ArgumentException("远端端点必须是 IPEndPoint。", nameof(remoteEndPoint));

            EndPoint connected = RemoteEndPoint;
            if (connected != null && !connected.Equals(remoteEndPoint))
            {
                throw new InvalidOperationException("端点已连接固定远端，不能发送到其他端点。");
            }

            return EnqueueSend(data, offset, count, remoteEndPoint);
        }

        /// <summary>回发一个已接收的数据报（常用于应答场景）</summary>
        public bool Send(UdpPacket packet)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));

            byte[] payload = packet.Payload;
            return Send(payload, 0, payload.Length, packet.RemoteEndPoint);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            CloseInternal(null);

            _sendArgs.Completed -= OnSendCompleted;
            if (Volatile.Read(ref _sendInFlight) == 0)
            {
                try
                {
                    _sendArgs.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("释放发送参数异常：{0}", ex.Message);
                }
            }

            // 不置空池：Dispose 后仍可能有在途接收完成回调需要归还对象
            if (_pool != null) _pool.Dispose();

            Tag = null;
            DatagramReceived = null;
            SendFailed = null;
            ReceiveFailed = null;
            Error = null;
            Closed = null;
        }

        private bool EnqueueSend(byte[] data, int offset, int count, EndPoint remoteEndPoint)
        {
            if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count > MaxDatagramSize) throw new ArgumentOutOfRangeException(nameof(count), "单个 UDP 数据报不能超过 " + MaxDatagramSize + " 字节。");
            if (!IsOpen) return false;

            byte[] payload = new byte[count];
            if (count > 0) Buffer.BlockCopy(data, offset, payload, 0, count);

            bool overloaded;
            lock (_sync)
            {
                if (!IsOpen) return false;

                overloaded = _sendQueue.Count >= _maxPendingSendCount;
                if (!overloaded)
                {
                    _sendQueue.Enqueue(new SendItem(payload, remoteEndPoint));
                    if (_sendActive != 0) return true;
                    _sendActive = 1;
                }
            }

            if (overloaded)
            {
                RaiseSendFailed(remoteEndPoint, SocketError.NoBufferSpaceAvailable);
                return false;
            }

            SendLoop();
            return true;
        }

        private void SendLoop()
        {
            while (true)
            {
                SendItem item;
                Socket socket;
                bool connected;

                lock (_sync)
                {
                    if (_sendActive == 0) return;

                    if (_currentSend == null)
                    {
                        if (_sendQueue.Count == 0 || _socket == null)
                        {
                            ResetSendState();
                            return;
                        }

                        _currentSend = _sendQueue.Dequeue();
                    }

                    item = _currentSend;
                    socket = _socket;
                    connected = _remoteEndPoint != null;
                }

                if (socket == null)
                {
                    StopSending();
                    return;
                }

                _sendArgs.SetBuffer(item.Payload, 0, item.Payload.Length);
                _sendArgs.RemoteEndPoint = connected ? null : item.RemoteEndPoint;

                bool pending;
                try
                {
                    Volatile.Write(ref _sendInFlight, 1);
                    pending = connected ? socket.SendAsync(_sendArgs) : socket.SendToAsync(_sendArgs);
                }
                catch (ObjectDisposedException)
                {
                    Volatile.Write(ref _sendInFlight, 0);
                    StopSending();
                    return;
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref _sendInFlight, 0);
                    StopSending();
                    RaiseError(ex);
                    return;
                }

                if (pending) return;

                Volatile.Write(ref _sendInFlight, 0);
                if (!CompleteSend()) return;
            }
        }

        private void OnSendCompleted(object sender, SocketAsyncEventArgs args)
        {
            Volatile.Write(ref _sendInFlight, 0);

            if (!CompleteSend()) return;
            SendLoop();
        }

        /// <summary>收尾当前数据报；发送失败只上报不关闭端点</summary>
        private bool CompleteSend()
        {
            SendItem item;
            lock (_sync)
            {
                item = _currentSend;
                _currentSend = null;
            }

            if (item == null) return false;

            SocketError error = _sendArgs.SocketError;
            if (error != SocketError.Success)
            {
                RaiseSendFailed(item.RemoteEndPoint, error);
                return true;
            }

            Interlocked.Exchange(ref _lastActiveTicks, DateTime.UtcNow.Ticks);
            return true;
        }

        private void StopSending()
        {
            lock (_sync)
            {
                ResetSendState();
            }
        }

        private void ResetSendState()
        {
            _sendActive = 0;
            _sendQueue.Clear();
            _currentSend = null;
        }

        private void StartReceive()
        {
            Interlocked.Exchange(ref _receiveActive, 1);
            ReceiveLoop();
        }

        private void ReceiveLoop()
        {
            while (true)
            {
                Socket socket = Volatile.Read(ref _socket);
                ReceiveOwner owner = Volatile.Read(ref _receiveOwner);

                if (socket == null || owner == null || !IsOpen)
                {
                    Interlocked.Exchange(ref _receiveActive, 0);
                    return;
                }

                SocketAsyncEventArgs args;
                try
                {
                    args = _pool.Rent(owner, _receiveBufferSize);
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                    Interlocked.Exchange(ref _receiveActive, 0);
                    return;
                }

                args.RemoteEndPoint = CreatePlaceholderEndPoint(socket.AddressFamily);

                bool pending;
                try
                {
                    pending = socket.ReceiveFromAsync(args);
                }
                catch (ObjectDisposedException)
                {
                    _pool.Return(args);
                    Interlocked.Exchange(ref _receiveActive, 0);
                    return;
                }
                catch (Exception ex)
                {
                    _pool.Return(args);
                    RaiseError(ex);
                    Interlocked.Exchange(ref _receiveActive, 0);
                    return;
                }

                if (pending) return;

                bool keepRunning = ProcessReceive(args, owner);
                _pool.Return(args);

                if (!keepRunning)
                {
                    Interlocked.Exchange(ref _receiveActive, 0);
                    return;
                }
            }
        }

        private void OnReceiveCompleted(ReceiveOwner owner, SocketAsyncEventArgs args)
        {
            if (!ReferenceEquals(owner, Volatile.Read(ref _receiveOwner)) || args.LastOperation != SocketAsyncOperation.ReceiveFrom)
            {
                _pool.Return(args);
                return;
            }

            bool keepRunning = ProcessReceive(args, owner);
            _pool.Return(args);

            if (!keepRunning || !IsOpen)
            {
                Interlocked.Exchange(ref _receiveActive, 0);
                return;
            }

            ReceiveLoop();
        }

        private bool ProcessReceive(SocketAsyncEventArgs args, ReceiveOwner owner)
        {
            if (!ReferenceEquals(owner, Volatile.Read(ref _receiveOwner)) || !IsOpen) return false;

            SocketError error = args.SocketError;
            EndPoint remote = CloneEndPoint(args.RemoteEndPoint);
            int count = args.BytesTransferred;
            bool truncated = false;

            if (error == SocketError.MessageSize)
            {
                // 数据报超过接收缓冲区：BytesTransferred 为已装入长度，剩余部分被协议栈丢弃
                truncated = true;
            }
            else if (error != SocketError.Success)
            {
                if (error == SocketError.OperationAborted ||
                    error == SocketError.Interrupted ||
                    error == SocketError.Shutdown)
                {
                    return false;
                }

                // 无连接协议的单次错误（典型为 Windows 上 ICMP 端口不可达映射的 ConnectionReset）
                // 不终止端点，仅上报并继续接收
                int failures = Interlocked.Increment(ref _receiveFailureCount);
                RaiseReceiveFailed(remote, error);

                if (failures >= MaxConsecutiveReceiveFailures)
                {
                    RaiseError(new SocketException((int)error));
                    CloseInternal(new SocketException((int)error));
                    return false;
                }

                return true;
            }

            Interlocked.Exchange(ref _receiveFailureCount, 0);

            if (count < 0) count = 0;

            byte[] payload = new byte[count];
            if (count > 0) Buffer.BlockCopy(args.Buffer, args.Offset, payload, 0, count);

            Interlocked.Exchange(ref _lastActiveTicks, DateTime.UtcNow.Ticks);

            if (truncated) RaiseReceiveFailed(remote, SocketError.MessageSize);

            var packet = new UdpPacket(remote, payload, truncated);

            var handler = DatagramReceived;
            if (handler == null) return true;

            try
            {
                handler(this, packet);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }

            return true;
        }

        private void CloseInternal(Exception reason)
        {
            Socket socket;
            bool wasOpen;

            lock (_sync)
            {
                wasOpen = _socket != null;
                Volatile.Write(ref _closed, 1);
                socket = _socket;
                _socket = null;
                Volatile.Write(ref _remoteEndPoint, null);
                Volatile.Write(ref _receiveOwner, null);
                ResetSendState();
            }

            if (!wasOpen) return;

            SafeClose(socket);
            RaiseClosed(reason);
        }

        private Socket RequireSocket()
        {
            Socket socket = Volatile.Read(ref _socket);
            if (socket == null) throw new InvalidOperationException("端点尚未打开，请先调用 Open。");
            return socket;
        }

        private void RaiseSendFailed(EndPoint remoteEndPoint, SocketError error)
        {
            Trace.TraceWarning("UDP 数据报发送失败：{0} → {1}", remoteEndPoint, error);

            var handler = SendFailed;
            if (handler == null) return;

            try
            {
                handler(this, remoteEndPoint, error);
            }
            catch (Exception ex)
            {
                Trace.TraceError("发送失败回调异常：{0}", ex);
            }
        }

        private void RaiseReceiveFailed(EndPoint remoteEndPoint, SocketError error)
        {
            Trace.TraceWarning("UDP 数据报接收失败：{0} → {1}", remoteEndPoint, error);

            var handler = ReceiveFailed;
            if (handler == null) return;

            try
            {
                handler(this, remoteEndPoint, error);
            }
            catch (Exception ex)
            {
                Trace.TraceError("接收失败回调异常：{0}", ex);
            }
        }

        private void RaiseError(Exception exception)
        {
            var handler = Error;
            if (handler == null)
            {
                Trace.TraceWarning("UDP 端点异常未被处理：{0}", exception);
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
                Trace.TraceError("端点关闭回调异常：{0}", ex);
            }
        }

        private static EndPoint CreatePlaceholderEndPoint(AddressFamily addressFamily)
        {
            return addressFamily == AddressFamily.InterNetworkV6
                ? (EndPoint)new IPEndPoint(IPAddress.IPv6Any, 0)
                : new IPEndPoint(IPAddress.Any, 0);
        }

        private static EndPoint CloneEndPoint(EndPoint endPoint)
        {
            if (endPoint == null) return null;

            var ip = endPoint as IPEndPoint;
            return ip == null ? endPoint : new IPEndPoint(ip.Address, ip.Port);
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
                Trace.TraceWarning("关闭 UDP Socket 异常：{0}", ex.Message);
            }
        }

        private sealed class SendItem
        {
            internal SendItem(byte[] payload, EndPoint remoteEndPoint)
            {
                Payload = payload;
                RemoteEndPoint = remoteEndPoint;
            }

            internal byte[] Payload { get; }

            internal EndPoint RemoteEndPoint { get; }
        }

        /// <summary>每次 Open 新建，用于识别上一次打开产生的残留完成回调</summary>
        private sealed class ReceiveOwner : ISocketOperationOwner
        {
            private readonly UdpEndpoint _endpoint;

            internal ReceiveOwner(UdpEndpoint endpoint)
            {
                _endpoint = endpoint;
            }

            void ISocketOperationOwner.OnSocketOperationCompleted(SocketAsyncEventArgs args)
            {
                _endpoint.OnReceiveCompleted(this, args);
            }
        }
    }
}
