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
        /// <summary>单次接收缓冲区默认字节数</summary>
        public const int DefaultReceiveBufferSize = 8192;

        /// <summary>发送队列默认积压上限</summary>
        public const int DefaultMaxPendingSendCount = 1024;

        /// <summary>单次 UDP 负载上限（IPv4 65507 字节）</summary>
        public const int MaxDatagramSize = 65507;

        /// <summary>连续接收失败达到该次数后关闭端点，避免错误风暴下空转</summary>
        private const int MaxConsecutiveReceiveFailures = 16;

        /// <summary>保护发送队列、当前发送项与套接字引用的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>待发送数据报队列，入队时负载已拷贝</summary>
        private readonly Queue<SendItem> _sendQueue = new Queue<SendItem>();

        /// <summary>发送专用参数对象，全程复用；连接与未连接模式分别用于 SendAsync 与 SendToAsync</summary>
        private readonly SocketAsyncEventArgs _sendArgs;

        /// <summary>接收缓冲区对象池，首次 Open 时按接收缓冲区大小创建，Close 后保留复用</summary>
        private SocketAsyncEventArgsPool _pool;

        /// <summary>已绑定的 UDP 套接字，Close 后置空</summary>
        private Socket _socket;

        /// <summary>Connect 设置的固定远端，未连接时为 null</summary>
        private EndPoint _remoteEndPoint;

        /// <summary>本次 Open 的接收 owner，用于识别上一次打开产生的残留完成回调</summary>
        private ReceiveOwner _receiveOwner;

        /// <summary>正在发送的数据报，null 表示需要从队列取下一项</summary>
        private SendItem _currentSend;

        /// <summary>接收循环运行标记，1 表示已在接收循环内</summary>
        private int _receiveActive;

        /// <summary>发送循环运行标记，1 表示已有线程在驱动 SendLoop</summary>
        private int _sendActive;

        /// <summary>发送在途标记，1 表示已提交发送尚未回调完成</summary>
        private int _sendInFlight;

        /// <summary>连续接收失败次数，成功接收一次即归零</summary>
        private int _receiveFailureCount;

        /// <summary>最后收发成功时刻的 UTC Ticks，经 Interlocked 访问</summary>
        private long _lastActiveTicks;

        /// <summary>关闭标记，1 为已关闭（构造即为关闭态）、0 为已打开</summary>
        private int _closed = 1;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>单次接收缓冲区字节数，取值由属性校验为正数</summary>
        private int _receiveBufferSize = DefaultReceiveBufferSize;

        /// <summary>发送缓冲区字节数，0 表示保持系统默认</summary>
        private int _sendBufferSize;

        /// <summary>IP 生存时间，0 表示保持系统默认</summary>
        private int _ttl;

        /// <summary>发送队列积压上限，取值由属性校验为正数</summary>
        private int _maxPendingSendCount = DefaultMaxPendingSendCount;

        /// <param name="localEndPoint">本地绑定端点，端口传 0 由系统分配，Open 后从 <see cref="LocalEndPoint"/> 读取</param>
        /// <exception cref="ArgumentNullException"><paramref name="localEndPoint"/> 为 null</exception>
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

        /// <summary>以指定地址与端口创建端点</summary>
        /// <param name="address">本地绑定地址</param>
        /// <param name="port">本地端口，0 由系统分配</param>
        /// <exception cref="ArgumentNullException"><paramref name="address"/> 为 null</exception>
        public UdpEndpoint(IPAddress address, int port)
            : this(new IPEndPoint(address ?? throw new ArgumentNullException(nameof(address)), port))
        {
        }

        /// <summary>实际绑定端点，端口传 0 时在 Open 后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint { get; private set; }

        /// <summary>已连接的固定远端，未连接时为 null</summary>
        public EndPoint RemoteEndPoint => Volatile.Read(ref _remoteEndPoint);

        /// <summary>端点是否已打开（套接字已绑定）</summary>
        public bool IsOpen => Volatile.Read(ref _closed) == 0;

        /// <summary>是否已通过 Connect 固定远端</summary>
        public bool IsConnected => RemoteEndPoint != null;

        /// <summary>单次接收缓冲区字节数；小于数据报长度会导致截断，需在 Open 之前设置</summary>
        /// <exception cref="ArgumentOutOfRangeException">赋值小于 1</exception>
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
        /// <exception cref="ArgumentOutOfRangeException">赋值为负数</exception>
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
        /// <exception cref="ArgumentOutOfRangeException">赋值超出 0 至 255</exception>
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
        /// <exception cref="ArgumentOutOfRangeException">赋值小于 1</exception>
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

        /// <summary>调用方附加的业务数据</summary>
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
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        /// <exception cref="SocketException">绑定失败</exception>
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
        /// <param name="remoteEndPoint">远端端点，须为 <see cref="IPEndPoint"/></param>
        /// <exception cref="ArgumentNullException"><paramref name="remoteEndPoint"/> 为 null</exception>
        /// <exception cref="ArgumentException"><paramref name="remoteEndPoint"/> 非 IPEndPoint</exception>
        /// <exception cref="InvalidOperationException">端点尚未打开</exception>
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
        /// <param name="groupAddress">组播地址</param>
        public void JoinMulticastGroup(IPAddress groupAddress)
        {
            JoinMulticastGroup(groupAddress, null);
        }

        /// <param name="groupAddress">组播地址（IPv4 224.0.0.0/4，IPv6 ff00::/8）</param>
        /// <param name="localInterface">本地网卡地址，为 null 时用系统默认</param>
        /// <exception cref="ArgumentNullException"><paramref name="groupAddress"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">端点尚未打开</exception>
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
        /// <param name="groupAddress">组播地址</param>
        public void LeaveMulticastGroup(IPAddress groupAddress)
        {
            LeaveMulticastGroup(groupAddress, null);
        }

        /// <summary>退出组播组，组播地址族决定使用 IP 还是 IPv6 组选项</summary>
        /// <param name="groupAddress">组播地址</param>
        /// <param name="localInterface">本地网卡地址，为 null 时用系统默认</param>
        /// <exception cref="ArgumentNullException"><paramref name="groupAddress"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">端点尚未打开</exception>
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

        /// <summary>发送整段字节到已连接的固定远端</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">端点未连接固定远端</exception>
        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        /// <summary>发送到已连接的固定远端</summary>
        /// <param name="data">源缓冲区</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">负载字节数</param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="InvalidOperationException">端点未连接固定远端</exception>
        /// <exception cref="ArgumentOutOfRangeException">偏移或长度越界，或超过 <see cref="MaxDatagramSize"/></exception>
        public bool Send(byte[] data, int offset, int count)
        {
            EndPoint remote = RemoteEndPoint;
            if (remote == null) throw new InvalidOperationException("端点未连接固定远端，请使用 Send(data, remote)。");

            return EnqueueSend(data, offset, count, remote);
        }

        /// <summary>发送到指定远端；数据被拷贝，调用方可立即复用缓冲区</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="remoteEndPoint">目标端点</param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 或 <paramref name="remoteEndPoint"/> 为 null</exception>
        public bool Send(byte[] data, EndPoint remoteEndPoint)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length, remoteEndPoint);
        }

        /// <summary>发送字节段到指定远端</summary>
        /// <param name="data">源缓冲区</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">负载字节数</param>
        /// <param name="remoteEndPoint">目标端点，须为 <see cref="IPEndPoint"/></param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="remoteEndPoint"/> 为 null</exception>
        /// <exception cref="ArgumentException"><paramref name="remoteEndPoint"/> 非 IPEndPoint</exception>
        /// <exception cref="InvalidOperationException">端点已连接其他远端</exception>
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
        /// <param name="packet">已接收的数据报，其来源端点作为目标端点</param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="packet"/> 为 null</exception>
        public bool Send(UdpPacket packet)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));

            byte[] payload = packet.Payload;
            return Send(payload, 0, payload.Length, packet.RemoteEndPoint);
        }

        /// <summary>关闭端点并释放发送参数对象与缓冲区池，重复调用无副作用</summary>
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

        /// <summary>
        /// 校验参数后把负载拷贝入队，必要时驱动发送循环。
        /// 队列积压达到上限时不上报入队并丢弃本次数据报。
        /// </summary>
        /// <param name="data">源缓冲区，不可为 null</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">负载字节数，允许 0（空数据报）</param>
        /// <param name="remoteEndPoint">目标端点</param>
        /// <returns>已入队为 true；端点未打开或队列满载时为 false</returns>
        /// <exception cref="ArgumentOutOfRangeException">偏移或长度越界，或超过 <see cref="MaxDatagramSize"/></exception>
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

        /// <summary>
        /// 发送驱动循环：取队首数据报，按是否已连接固定远端选择 SendAsync 或 SendToAsync。
        /// 异步挂起时退出，由完成回调续接；同一时刻只有一个在途发送。
        /// </summary>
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

        /// <summary>发送完成回调，清除在途标记后续接发送循环</summary>
        /// <param name="sender">发送参数对象</param>
        /// <param name="args">已完成的发送参数对象</param>
        private void OnSendCompleted(object sender, SocketAsyncEventArgs args)
        {
            Volatile.Write(ref _sendInFlight, 0);

            if (!CompleteSend()) return;
            SendLoop();
        }

        /// <summary>收尾当前数据报；发送失败只上报不关闭端点</summary>
        /// <returns>无正在发送的数据报时为 false，其余情况为 true</returns>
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

        /// <summary>停止发送并清空队列，调用方不得持有 _sync</summary>
        private void StopSending()
        {
            lock (_sync)
            {
                ResetSendState();
            }
        }

        /// <summary>复位发送状态并清空队列，调用方需持有 _sync</summary>
        private void ResetSendState()
        {
            _sendActive = 0;
            _sendQueue.Clear();
            _currentSend = null;
        }

        /// <summary>置位接收运行标记并进入接收循环</summary>
        private void StartReceive()
        {
            Interlocked.Exchange(ref _receiveActive, 1);
            ReceiveLoop();
        }

        /// <summary>
        /// 接收驱动循环：每次迭代重新读取套接字与 owner，以便 Close 后立即退出。
        /// 同步完成则就地处理并继续，异步挂起时由完成回调续接。
        /// </summary>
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

        /// <summary>
        /// 接收完成回调。owner 与当前 _receiveOwner 不一致时说明来自上一次 Open，
        /// 参数直接归还而不处理后事，避免关闭重开时的回调串扰。
        /// </summary>
        /// <param name="owner">产生该次接收的 owner</param>
        /// <param name="args">已完成的接收参数对象</param>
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

        /// <summary>
        /// 处理一次接收结果：区分超长截断、单次失败与致命失败，成功时拷贝负载并触发事件。
        /// 单次失败只上报并继续接收，连续失败达到阈值才关闭端点。
        /// </summary>
        /// <param name="args">已完成的接收参数对象</param>
        /// <param name="owner">产生该次接收的 owner</param>
        /// <returns>可继续接收时为 true</returns>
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

        /// <summary>
        /// 关闭端点：置关闭标记、清空套接字与远端引用、终止发送。
        /// 仅在确实由打开态转入关闭态时才关闭套接字并触发 <see cref="Closed"/>。
        /// </summary>
        /// <param name="reason">关闭原因，主动关闭为 null</param>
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

        /// <summary>获取已打开的套接字</summary>
        /// <returns>当前套接字</returns>
        /// <exception cref="InvalidOperationException">端点尚未打开</exception>
        private Socket RequireSocket()
        {
            Socket socket = Volatile.Read(ref _socket);
            if (socket == null) throw new InvalidOperationException("端点尚未打开，请先调用 Open。");
            return socket;
        }

        /// <summary>触发发送失败事件；无订阅者时仅记录警告</summary>
        /// <param name="remoteEndPoint">目标端点</param>
        /// <param name="error">套接字错误码</param>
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

        /// <summary>触发接收失败事件；无订阅者时仅记录警告</summary>
        /// <param name="remoteEndPoint">来源端点</param>
        /// <param name="error">套接字错误码</param>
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

        /// <summary>触发错误事件；无订阅者时降级为警告日志</summary>
        /// <param name="exception">待上报异常</param>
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

        /// <summary>触发关闭事件，回调自身异常仅写错误日志</summary>
        /// <param name="reason">关闭原因，主动关闭为 null</param>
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

        /// <summary>
        /// 生成 ReceiveFromAsync 所需的占位远端端点，协议栈会在完成后回填真实来源。
        /// </summary>
        /// <param name="addressFamily">套接字地址族，决定占位端点为 IPv4 还是 IPv6</param>
        /// <returns>地址为 Any、端口为 0 的端点</returns>
        private static EndPoint CreatePlaceholderEndPoint(AddressFamily addressFamily)
        {
            return addressFamily == AddressFamily.InterNetworkV6
                ? (EndPoint)new IPEndPoint(IPAddress.IPv6Any, 0)
                : new IPEndPoint(IPAddress.Any, 0);
        }

        /// <summary>复制 IPEndPoint，使事件参数中的端点实例可安全跨回调持有</summary>
        /// <param name="endPoint">源端点</param>
        /// <returns>新的 IPEndPoint；非 IPEndPoint 原样返回，null 保持 null</returns>
        private static EndPoint CloneEndPoint(EndPoint endPoint)
        {
            if (endPoint == null) return null;

            var ip = endPoint as IPEndPoint;
            return ip == null ? endPoint : new IPEndPoint(ip.Address, ip.Port);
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
                Trace.TraceWarning("关闭 UDP Socket 异常：{0}", ex.Message);
            }
        }

        /// <summary>待发送数据报：负载与目标端点</summary>
        private sealed class SendItem
        {
            /// <summary>创建待发送项，负载由调用方保证已拷贝且不超过单包上限</summary>
            /// <param name="payload">已拷贝的负载</param>
            /// <param name="remoteEndPoint">目标端点</param>
            internal SendItem(byte[] payload, EndPoint remoteEndPoint)
            {
                Payload = payload;
                RemoteEndPoint = remoteEndPoint;
            }

            /// <summary>负载字节，长度可为 0 表示空数据报</summary>
            internal byte[] Payload { get; }

            /// <summary>目标端点</summary>
            internal EndPoint RemoteEndPoint { get; }
        }

        /// <summary>每次 Open 新建，用于识别上一次打开产生的残留完成回调</summary>
        private sealed class ReceiveOwner : ISocketOperationOwner
        {
            /// <summary>所属端点，接收完成时回调到该实例</summary>
            private readonly UdpEndpoint _endpoint;

            /// <summary>创建 owner 并绑定所属端点</summary>
            /// <param name="endpoint">所属端点</param>
            internal ReceiveOwner(UdpEndpoint endpoint)
            {
                _endpoint = endpoint;
            }

            /// <summary>接收完成回调，转交所属端点处理</summary>
            /// <param name="args">已完成的接收参数对象</param>
            void ISocketOperationOwner.OnSocketOperationCompleted(SocketAsyncEventArgs args)
            {
                _endpoint.OnReceiveCompleted(this, args);
            }
        }
    }
}
