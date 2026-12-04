using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Sockets;

namespace Jory.Communication
{
    /// <summary>
    /// UDP 通信：绑定本地端口收发数据报，一个类型覆盖服务端、客户端、广播/组播三种用法。
    /// </summary>
    /// <remarks>
    /// <para>UDP 无连接，<see cref="CommState.Open"/> 表示"本地端口已绑定、可收发"，不代表对端可达。</para>
    /// <para>
    /// 配置了固定远端（构造参数 defaultRemote）时用 <see cref="SendAsync"/> 即可；
    /// 多对端场景请用 <see cref="SendToAsync"/>。
    /// </para>
    /// </remarks>
    public sealed class UdpComm : ConnectionBase, IDatagramChannel
    {
        /// <summary>委托的 UDP 内核</summary>
        private readonly UdpEndpoint _inner;

        /// <summary>固定远端，为 null 时只支持显式 SendToAsync</summary>
        private readonly IPEndPoint _defaultRemote;

        /// <summary>以本地端口创建 UDP 通信</summary>
        /// <param name="localPort">本地绑定端口，0 表示由系统分配</param>
        /// <param name="defaultRemote">固定远端，为 null 时只支持 SendToAsync</param>
        /// <param name="name">实例名，为空时取 "UDP :端口"</param>
        public UdpComm(int localPort, IPEndPoint defaultRemote = null, string name = null)
            : this(new IPEndPoint(IPAddress.Any, localPort), defaultRemote, name)
        {
        }

        /// <summary>以本地端点创建 UDP 通信</summary>
        /// <param name="localEndPoint">本地绑定端点，端口传 0 由系统分配</param>
        /// <param name="defaultRemote">固定远端，为 null 时只支持 SendToAsync</param>
        /// <param name="name">实例名，为空时取 "UDP 端点"</param>
        /// <exception cref="ArgumentNullException"><paramref name="localEndPoint"/> 为 null</exception>
        public UdpComm(IPEndPoint localEndPoint, IPEndPoint defaultRemote = null, string name = null)
            : base(name ?? ("UDP " + localEndPoint))
        {
            if (localEndPoint == null) throw new ArgumentNullException("localEndPoint");

            _inner = new UdpEndpoint(localEndPoint);
            _defaultRemote = defaultRemote;

            _inner.DatagramReceived += OnInnerDatagramReceived;
            _inner.Closed += OnInnerClosed;
            _inner.SendFailed += OnInnerSendFailed;
            _inner.ReceiveFailed += OnInnerReceiveFailed;
            _inner.Error += OnInnerError;
        }

        /// <summary>数据报到达时触发，一次回调即一个完整数据报</summary>
        public event EventHandler<DatagramReceivedEventArgs> DatagramReceived;

        /// <summary>实际绑定端点，端口传 0 时在打开后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint
        {
            get { return _inner.LocalEndPoint; }
        }

        /// <summary>当前固定远端，未配置时为 null</summary>
        public EndPoint RemoteEndPoint
        {
            get { return _inner.RemoteEndPoint; }
        }

        /// <summary>单次接收缓冲区字节数，小于数据报长度会导致截断，需在打开之前设置</summary>
        public int ReceiveBufferSize
        {
            get { return _inner.ReceiveBufferSize; }
            set { _inner.ReceiveBufferSize = value; }
        }

        /// <summary>是否允许发送广播，需在打开之前设置</summary>
        public bool EnableBroadcast
        {
            get { return _inner.EnableBroadcast; }
            set { _inner.EnableBroadcast = value; }
        }

        /// <summary>是否允许端口复用（多实例监听同一组播端口时需要），需在打开之前设置</summary>
        public bool ReuseAddress
        {
            get { return _inner.ReuseAddress; }
            set { _inner.ReuseAddress = value; }
        }

        /// <summary>发送队列积压上限，超出后丢弃新数据报并上报错误</summary>
        public int MaxPendingSendCount
        {
            get { return _inner.MaxPendingSendCount; }
            set { _inner.MaxPendingSendCount = value; }
        }

        /// <summary>待发送队列中的数据报数量（不含正在发送的一个），用于观测积压</summary>
        public int PendingSendCount
        {
            get { return _inner.PendingSendCount; }
        }

        /// <summary>调用方附加的业务数据</summary>
        public object Tag
        {
            get { return _inner.Tag; }
            set { _inner.Tag = value; }
        }

        /// <summary>绑定本地端口；配置了固定远端时一并 Connect</summary>
        /// <param name="ct">未使用，绑定为同步动作</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="SocketException">绑定失败（端口占用、无权限等）</exception>
        protected override Task OpenCoreAsync(CancellationToken ct)
        {
            _inner.Open();
            if (_defaultRemote != null) _inner.Connect(_defaultRemote);
            return Task.FromResult(true);
        }

        /// <summary>关闭端点</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            _inner.Close();
            return Task.FromResult(true);
        }

        /// <summary>把数据报发给固定远端（本类独有，不属于 <see cref="IDatagramChannel"/> 契约）</summary>
        /// <param name="data">待发送负载</param>
        /// <param name="ct">未使用，发送为入队模型</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">未配置固定远端、未打开，或队列积压已满</exception>
        public Task SendAsync(byte[] data, CancellationToken ct = default(CancellationToken))
        {
            if (data == null) throw new ArgumentNullException("data");
            ThrowIfDisposed();

            if (_inner.RemoteEndPoint == null)
            {
                throw new InvalidOperationException(Name + " 未配置固定远端，请改用 SendToAsync。");
            }

            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法发送。");
            if (!_inner.Send(data)) throw new InvalidOperationException(Name + " 发送队列已满或端点未打开。");

            return Task.FromResult(true);
        }

        /// <summary>把数据报发给指定远端（多对端场景）</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="remote">目标端点</param>
        /// <param name="ct">未使用，发送为入队模型</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 或 <paramref name="remote"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">未打开、队列积压已满，或已连接其他远端</exception>
        public Task SendToAsync(byte[] data, IPEndPoint remote, CancellationToken ct = default(CancellationToken))
        {
            if (data == null) throw new ArgumentNullException("data");
            if (remote == null) throw new ArgumentNullException("remote");
            ThrowIfDisposed();

            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法发送。");
            if (!_inner.Send(data, remote)) throw new InvalidOperationException(Name + " 发送队列已满或端点未打开。");

            return Task.FromResult(true);
        }

        /// <summary>回发一个已接收的数据报（应答场景）</summary>
        /// <param name="packet">已接收的数据报，其来源端点作为目标端点</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="ArgumentNullException"><paramref name="packet"/> 为 null</exception>
        public Task ReplyAsync(UdpPacket packet)
        {
            if (packet == null) throw new ArgumentNullException("packet");
            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法发送。");

            if (!_inner.Send(packet)) throw new InvalidOperationException(Name + " 发送队列已满或端点未打开。");

            return Task.FromResult(true);
        }

        /// <summary>加入组播组，使用系统默认网卡</summary>
        /// <param name="groupAddress">组播地址</param>
        /// <exception cref="InvalidOperationException">端点尚未打开</exception>
        public void JoinMulticastGroup(IPAddress groupAddress)
        {
            _inner.JoinMulticastGroup(groupAddress);
        }

        /// <summary>加入组播组</summary>
        /// <param name="groupAddress">组播地址</param>
        /// <param name="localInterface">本地网卡地址，为 null 时用系统默认</param>
        public void JoinMulticastGroup(IPAddress groupAddress, IPAddress localInterface)
        {
            _inner.JoinMulticastGroup(groupAddress, localInterface);
        }

        /// <summary>退出组播组</summary>
        /// <param name="groupAddress">组播地址</param>
        public void LeaveMulticastGroup(IPAddress groupAddress)
        {
            _inner.LeaveMulticastGroup(groupAddress);
        }

        /// <summary>退出组播组</summary>
        /// <param name="groupAddress">组播地址</param>
        /// <param name="localInterface">本地网卡地址，为 null 时用系统默认</param>
        public void LeaveMulticastGroup(IPAddress groupAddress, IPAddress localInterface)
        {
            _inner.LeaveMulticastGroup(groupAddress, localInterface);
        }

        /// <summary>退订内核事件并释放 UDP 端点</summary>
        protected override void DisposeCore()
        {
            _inner.DatagramReceived -= OnInnerDatagramReceived;
            _inner.Closed -= OnInnerClosed;
            _inner.SendFailed -= OnInnerSendFailed;
            _inner.ReceiveFailed -= OnInnerReceiveFailed;
            _inner.Error -= OnInnerError;
            _inner.Dispose();

            DatagramReceived = null;
        }

        /// <summary>数据报到达：负载与来源端点映射到统一接收事件</summary>
        /// <param name="endpoint">来源端点</param>
        /// <param name="packet">已接收的数据报</param>
        private void OnInnerDatagramReceived(UdpEndpoint endpoint, UdpPacket packet)
        {
            EventHandler<DatagramReceivedEventArgs> handler = DatagramReceived;
            if (handler == null) return;

            try
            {
                handler(this, new DatagramReceivedEventArgs(packet.Payload, packet.RemoteEndPoint));
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>端点关闭：把状态打回 Closed</summary>
        /// <param name="endpoint">已关闭端点</param>
        /// <param name="reason">关闭原因，主动关闭为 null</param>
        private void OnInnerClosed(UdpEndpoint endpoint, Exception reason)
        {
            OnConnectionLost();
        }

        /// <summary>单个数据报发送失败：统一上报为 SocketException，端点保持可用</summary>
        /// <param name="endpoint">来源端点</param>
        /// <param name="remote">目标端点</param>
        /// <param name="error">套接字错误码</param>
        private void OnInnerSendFailed(UdpEndpoint endpoint, EndPoint remote, SocketError error)
        {
            RaiseError(new System.Net.Sockets.SocketException((int)error));
        }

        /// <summary>接收失败或被截断：统一上报为 SocketException，单次失败不影响后续接收</summary>
        /// <param name="endpoint">来源端点</param>
        /// <param name="remote">来源端点</param>
        /// <param name="error">套接字错误码</param>
        private void OnInnerReceiveFailed(UdpEndpoint endpoint, EndPoint remote, SocketError error)
        {
            RaiseError(new System.Net.Sockets.SocketException((int)error));
        }

        /// <summary>端点异常转发到 ErrorOccurred</summary>
        /// <param name="endpoint">来源端点</param>
        /// <param name="exception">待上报异常</param>
        private void OnInnerError(UdpEndpoint endpoint, Exception exception)
        {
            RaiseError(exception);
        }
    }
}
