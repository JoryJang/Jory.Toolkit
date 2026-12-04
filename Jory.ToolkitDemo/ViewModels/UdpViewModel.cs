using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.Services;
using Jory.Communication;

namespace Jory.ToolkitDemo.ViewModels
{
    /// <summary>
    /// UDP 面板基类：Open/Close、收发、广播、组播、固定远端。
    /// 服务端与客户端共用同一份逻辑，仅默认端口与界面差异由 <see cref="IsServer"/> 决定。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 使用统一门面层 <see cref="UdpComm"/>：绑定本地端口即 <see cref="CommState.Open"/>，
    /// 收发走 <see cref="UdpComm.SendToAsync"/> / <see cref="UdpComm.SendAsync"/>，
    /// 收发失败（含数据报被截断）统一经 <see cref="IComm.ErrorOccurred"/> 上报。
    /// </para>
    /// <para>
    /// 门面层把"固定远端"设计为构造期参数（打开即确定对端），所以界面上的"固定/解除固定"通过重建实例实现：
    /// 沿用当前本地端口重新绑定，并自动重放组播成员关系。重建瞬间会丢弃尚未发出的积压数据报。
    /// </para>
    /// </remarks>
    public abstract class UdpViewModelBase : TransportViewModelBase
    {
        /// <summary>单个 UDP 数据报上限（IPv4 65507 字节），门面层未暴露该常量</summary>
        private const int MaxDatagramSize = 65507;

        /// <summary>自身端点告警的最小间隔，避免死循环时把日志刷爆</summary>
        private static readonly TimeSpan SelfEndPointWarnInterval = TimeSpan.FromSeconds(2);

        /// <summary>本机 IPv4 地址缓存：判断“对端是否就是自己”时使用</summary>
        private static readonly Lazy<IPAddress[]> LocalAddresses =
            new Lazy<IPAddress[]>(CollectLocalAddresses, LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly DispatcherTimer _refreshTimer;

        /// <summary>上一次“发送目标是自己”的告警时间</summary>
        private DateTime _lastSelfWarnUtc = DateTime.MinValue;

        /// <summary>上一次“跳过自身回显”的告警时间</summary>
        private DateTime _lastSelfEchoWarnUtc = DateTime.MinValue;

        /// <summary>当前 UDP 门面，未运行时为 null</summary>
        private UdpComm _comm;

        /// <summary>当前已加入的组播组，重建端点后用于自动恢复</summary>
        private IPAddress _joinedGroup;

        private string _localInfo = "未打开";
        private string _lastPeer = "-";
        private string _multicastState = "未加入组播组";
        private bool _isConnected;

        private string _bindAddress = "0.0.0.0";
        private int _localPort;
        private int _receiveBufferSize = 8192;
        private bool _enableBroadcast;
        private bool _reuseAddress;
        private string _remoteHost = "127.0.0.1";
        private int _remotePort = 9001;
        private string _multicastGroup = "239.255.0.1";

        protected UdpViewModelBase(string title, LogHub log, ProtocolCodec codec, bool isServer, int defaultLocalPort)
            : base(title, log, codec)
        {
            IsServer = isServer;
            _localPort = defaultLocalPort;

            SendCommand = new RelayCommand(Send, () => IsRunning);
            SendBroadcastCommand = new RelayCommand(SendBroadcast, () => IsRunning);
            ConnectRemoteCommand = new RelayCommand(ConnectRemote, () => IsRunning && !IsConnected);
            DisconnectRemoteCommand = new RelayCommand(DisconnectRemote, () => IsRunning && IsConnected);
            JoinMulticastCommand = new RelayCommand(JoinMulticast, () => IsRunning);
            LeaveMulticastCommand = new RelayCommand(LeaveMulticast, () => IsRunning);

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _refreshTimer.Tick += OnRefreshTick;
        }

        public bool IsServer { get; }

        public string BindAddress
        {
            get { return _bindAddress; }
            set { SetProperty(ref _bindAddress, value); }
        }

        public int LocalPort
        {
            get { return _localPort; }
            set { SetProperty(ref _localPort, value); }
        }

        public int ReceiveBufferSize
        {
            get { return _receiveBufferSize; }
            set { SetProperty(ref _receiveBufferSize, value); }
        }

        public bool EnableBroadcast
        {
            get { return _enableBroadcast; }
            set { SetProperty(ref _enableBroadcast, value); }
        }

        public bool ReuseAddress
        {
            get { return _reuseAddress; }
            set { SetProperty(ref _reuseAddress, value); }
        }

        public string RemoteHost
        {
            get { return _remoteHost; }
            set { SetProperty(ref _remoteHost, value); }
        }

        public int RemotePort
        {
            get { return _remotePort; }
            set { SetProperty(ref _remotePort, value); }
        }

        public string MulticastGroup
        {
            get { return _multicastGroup; }
            set { SetProperty(ref _multicastGroup, value); }
        }

        public string LocalInfo
        {
            get { return _localInfo; }
            private set { SetProperty(ref _localInfo, value); }
        }

        public string LastPeer
        {
            get { return _lastPeer; }
            private set { SetProperty(ref _lastPeer, value); }
        }

        public string MulticastState
        {
            get { return _multicastState; }
            private set { SetProperty(ref _multicastState, value); }
        }

        public bool IsConnected
        {
            get { return _isConnected; }
            private set
            {
                if (!SetProperty(ref _isConnected, value)) return;
                RelayCommand.Touch();
            }
        }

        public int PendingSendCount
        {
            get
            {
                UdpComm comm = _comm;
                return comm == null ? 0 : comm.PendingSendCount;
            }
        }

        public ICommand SendCommand { get; }

        public ICommand SendBroadcastCommand { get; }

        public ICommand ConnectRemoteCommand { get; }

        public ICommand DisconnectRemoteCommand { get; }

        public ICommand JoinMulticastCommand { get; }

        public ICommand LeaveMulticastCommand { get; }

        public override void Start()
        {
            if (IsRunning) return;

            IPAddress address;
            if (!Functions.IsIPv4Address(BindAddress) || !IPAddress.TryParse(BindAddress, out address))
            {
                Log.Warn(Title, "绑定地址不是合法 IPv4 地址：" + BindAddress);
                return;
            }

            if (LocalPort < 0 || LocalPort > 65535)
            {
                Log.Warn(Title, "本地端口超出范围：" + LocalPort);
                return;
            }

            UdpComm comm = CreateComm(new IPEndPoint(address, LocalPort), null);
            try
            {
                comm.OpenAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(Title, "打开 UDP 端点失败", ex);
                comm.Dispose();
                return;
            }

            _comm = comm;
            _joinedGroup = null;
            IsRunning = true;
            IsConnected = false;
            LocalInfo = comm.LocalEndPoint.ToString();
            _refreshTimer.Start();

            Log.Info(Title, string.Format("端点已打开：{0}（广播={1}，端口复用={2}，接收缓冲 {3} 字节）",
                LocalInfo, EnableBroadcast, ReuseAddress, ReceiveBufferSize));
        }

        public override void Stop()
        {
            UdpComm comm = _comm;
            _comm = null;
            _joinedGroup = null;

            _refreshTimer.Stop();

            if (comm != null)
            {
                Detach(comm);
                comm.Dispose();
            }

            IsRunning = false;
            IsConnected = false;
            LocalInfo = "未打开";
            MulticastState = "未加入组播组";
            OnPropertyChanged("PendingSendCount");

            Log.Info(Title, "端点已关闭。");
        }

        public void Send()
        {
            if (!EnsureComm()) return;

            IPEndPoint remote;
            if (!TryResolveRemote(out remote)) return;

            EndPoint fixedRemote = _comm.RemoteEndPoint;
            if (fixedRemote != null && !fixedRemote.Equals(remote))
            {
                Log.Warn(Title, "已固定远端 " + fixedRemote + "，发送目标必须与该端点一致；请先“解除固定”。");
                return;
            }

            byte[] payload = ProtocolCodec.ParseInput(SendText, SendAsHex);
            SendPayload(payload, remote, null);
        }

        public void SendBroadcast()
        {
            if (!EnsureComm()) return;

            if (!EnableBroadcast)
            {
                Log.Warn(Title, "未启用广播（需在打开前勾选“允许广播”并重新打开）。");
                return;
            }

            if (_comm.RemoteEndPoint != null)
            {
                Log.Warn(Title, "已固定远端，无法广播；请先“解除固定”。");
                return;
            }

            var target = new IPEndPoint(IPAddress.Broadcast, RemotePort);
            byte[] payload = ProtocolCodec.ParseInput(SendText, SendAsHex);
            SendPayload(payload, target, "广播");
        }

        public void ConnectRemote()
        {
            if (!EnsureComm()) return;

            IPEndPoint remote;
            if (!TryResolveRemote(out remote)) return;

            if (IsSelfEndPoint(remote))
            {
                Log.Warn(Title, string.Format("远端 {0} 就是本机自身的监听端点，固定后会形成自收自发，已取消。", remote));
                return;
            }

            if (!Reopen(remote)) return;

            IsConnected = true;
            Log.Info(Title, "已固定远端：" + remote + "（此后无参发送只发往该端点，且只接收该端点的数据报）");
        }

        public void DisconnectRemote()
        {
            if (_comm == null) return;

            if (!Reopen(null)) return;

            IsConnected = false;
            Log.Info(Title, "已解除固定远端，可向任意端点发送。");
        }

        public void JoinMulticast()
        {
            if (!EnsureComm()) return;

            IPAddress group;
            if (!IPAddress.TryParse(MulticastGroup, out group))
            {
                Log.Warn(Title, "组播地址非法：" + MulticastGroup);
                return;
            }

            try
            {
                _comm.JoinMulticastGroup(group);
                _joinedGroup = group;
                MulticastState = "已加入 " + group;
                Log.Info(Title, "已加入组播组 " + group + "（同机多实例测试需勾选端口复用）");
            }
            catch (Exception ex)
            {
                Log.Error(Title, "加入组播组失败", ex);
            }
        }

        public void LeaveMulticast()
        {
            if (_comm == null) return;

            IPAddress group;
            if (!IPAddress.TryParse(MulticastGroup, out group))
            {
                Log.Warn(Title, "组播地址非法：" + MulticastGroup);
                return;
            }

            try
            {
                _comm.LeaveMulticastGroup(group);
                if (_joinedGroup != null && _joinedGroup.Equals(group)) _joinedGroup = null;
                MulticastState = "未加入组播组";
                Log.Info(Title, "已退出组播组 " + group);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "退出组播组失败", ex);
            }
        }

        /// <summary>
        /// 以新的固定远端重建端点：门面层把对端作为构造参数，运行期只能靠重建切换。
        /// 本地端口沿用当前实际端口，组播成员关系在重建后自动恢复。
        /// </summary>
        /// <param name="defaultRemote">新的固定远端，为 null 表示解除固定</param>
        /// <returns>重建并成功打开时为 true</returns>
        private bool Reopen(IPEndPoint defaultRemote)
        {
            UdpComm old = _comm;
            if (old == null) return false;

            IPEndPoint local = old.LocalEndPoint;

            IPAddress address;
            if (!IPAddress.TryParse(BindAddress, out address)) address = local.Address;

            Detach(old);
            old.Dispose();

            UdpComm comm = CreateComm(new IPEndPoint(address, local.Port), defaultRemote);
            try
            {
                comm.OpenAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(Title, "重建 UDP 端点失败（本地端口 " + local.Port + " 可能已被占用）", ex);
                comm.Dispose();

                _comm = null;
                IsRunning = false;
                IsConnected = false;
                LocalInfo = "未打开";
                return false;
            }

            _comm = comm;
            LocalInfo = comm.LocalEndPoint.ToString();
            RestoreMulticast();

            Log.Info(Title, string.Format("端点已重建：{0}，固定远端={1}",
                LocalInfo, defaultRemote == null ? "无" : defaultRemote.ToString()));
            return true;
        }

        /// <summary>重建端点后按需重新加入原组播组，避免切换固定远端时静默失去组播接收。</summary>
        private void RestoreMulticast()
        {
            if (_joinedGroup == null || _comm == null) return;

            try
            {
                _comm.JoinMulticastGroup(_joinedGroup);
                Log.Info(Title, "重建后已自动重新加入组播组 " + _joinedGroup);
            }
            catch (Exception ex)
            {
                MulticastState = "未加入组播组";
                Log.Error(Title, "重建后重新加入组播组失败", ex);
            }
        }

        /// <summary>创建并挂接事件的门面实例；打开之前设置缓冲区与套接字选项。</summary>
        private UdpComm CreateComm(IPEndPoint localEndPoint, IPEndPoint defaultRemote)
        {
            var comm = new UdpComm(localEndPoint, defaultRemote)
            {
                ReceiveBufferSize = Math.Max(512, ReceiveBufferSize),
                EnableBroadcast = EnableBroadcast,
                ReuseAddress = ReuseAddress
            };

            comm.DatagramReceived += OnDatagramReceived;
            comm.StateChanged += OnCommStateChanged;
            comm.ErrorOccurred += OnCommError;

            return comm;
        }

        private void Detach(UdpComm comm)
        {
            comm.DatagramReceived -= OnDatagramReceived;
            comm.StateChanged -= OnCommStateChanged;
            comm.ErrorOccurred -= OnCommError;
        }

        private void SendPayload(byte[] payload, IPEndPoint remote, string tag)
        {
            if (payload.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            if (payload.Length > MaxDatagramSize)
            {
                Log.Warn(Title, string.Format("负载 {0} 字节超过单个数据报上限 {1} 字节。",
                    payload.Length, MaxDatagramSize));
                return;
            }

            if (IsSelfEndPoint(remote))
            {
                WarnSelfTarget(remote);
                return;
            }

            UdpComm comm = _comm;
            if (comm == null || !comm.IsOpen)
            {
                Log.Warn(Title, "端点尚未打开。");
                return;
            }

            try
            {
                // 已固定远端且目标一致时走无参发送，否则显式指定目标端点
                if (comm.RemoteEndPoint != null && comm.RemoteEndPoint.Equals(remote))
                {
                    comm.SendAsync(payload).GetAwaiter().GetResult();
                }
                else
                {
                    comm.SendToAsync(payload, remote).GetAwaiter().GetResult();
                }

                CountSend(payload.Length);
                LogFrame(tag == null ? "TX" : "TX(" + tag + ")", payload, remote.ToString());
            }
            catch (Exception ex)
            {
                Log.Error(Title, "发送数据报失败", ex);
            }
        }

        private void OnDatagramReceived(object sender, DatagramReceivedEventArgs e)
        {
            byte[] payload = e.Payload;
            var remote = e.RemoteEndPoint as IPEndPoint;

            CountReceive(payload.Length);
            Post(() => LastPeer = remote == null ? "-" : remote.ToString());
            LogFrame("RX", payload, remote == null ? "-" : remote.ToString());

            if (!EchoEnabled || remote == null) return;

            // 自己发出的数据报会回环到本机端点（发给自己的端口 / 广播副本）：
            // 再回显给同一个端点就变成“收到即回、回完又收到”的自激循环，必须跳过
            if (IsSelfEndPoint(remote))
            {
                WarnSelfEcho(remote);
                return;
            }

            SendPayload(payload, remote, "ECHO");
        }

        private void OnCommStateChanged(object sender, CommState state)
        {
            if (state != CommState.Closed) return;
            if (!ReferenceEquals(sender, _comm)) return;

            Post(() =>
            {
                IsRunning = false;
                IsConnected = false;
                LocalInfo = "未打开";
            });

            Log.Info(Title, "端点已被关闭。");
        }

        private void OnCommError(object sender, CommErrorEventArgs e)
        {
            // 发送失败、接收失败与被截断的数据报都会走到这里
            Log.Error(Title, "端点异常", e.Error);
        }

        private bool EnsureComm()
        {
            if (_comm != null && IsRunning) return true;
            Log.Warn(Title, "端点尚未打开。");
            return false;
        }

        /// <summary>
        /// 判断目标端点是否就是自己当前的监听端点（同端口 + 本机地址）。
        /// 向这种端点发送会立刻被自己收到，配合“立即回显”即形成自激循环。
        /// </summary>
        private bool IsSelfEndPoint(IPEndPoint remote)
        {
            if (remote == null) return false;

            UdpComm comm = _comm;
            IPEndPoint local = comm == null ? null : comm.LocalEndPoint;
            if (local == null) return false;

            if (remote.Port != local.Port) return false;

            return IsLocalAddress(remote.Address);
        }

        private static bool IsLocalAddress(IPAddress address)
        {
            if (address == null) return false;
            if (IPAddress.IsLoopback(address)) return true;
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;

            IPAddress[] locals = LocalAddresses.Value;
            for (int i = 0; i < locals.Length; i++)
            {
                if (locals[i].Equals(address)) return true;
            }

            return false;
        }

        /// <summary>枚举本机所有 IPv4 地址（含回环），用于识别“发给自己”的数据报。</summary>
        private static IPAddress[] CollectLocalAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Loopback, IPAddress.Any };

            try
            {
                NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < interfaces.Length; i++)
                {
                    NetworkInterface adapter = interfaces[i];
                    if (adapter.OperationalStatus != OperationalStatus.Up) continue;

                    UnicastIPAddressInformationCollection addresses = adapter.GetIPProperties().UnicastAddresses;
                    for (int j = 0; j < addresses.Count; j++)
                    {
                        IPAddress address = addresses[j].Address;
                        if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (!list.Contains(address)) list.Add(address);
                    }
                }
            }
            catch (Exception)
            {
                // 枚举网卡失败时退化为“只认回环地址”，不影响正常收发
            }

            return list.ToArray();
        }

        /// <summary>发送目标是自身端点：拦截并按 2 秒间隔提示，避免循环时刷屏。</summary>
        private void WarnSelfTarget(IPEndPoint remote)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastSelfWarnUtc < SelfEndPointWarnInterval) return;
            _lastSelfWarnUtc = now;

            Log.Warn(Title, string.Format(
                "目标 {0} 就是本机自身的监听端点，发出去会立刻被自己收到并回显，形成自激循环，已拦截；请改成其他端口/主机，或先关闭“立即回显”。",
                remote));
        }

        /// <summary>收到来自自身端点的数据报：跳过回显，并按 2 秒间隔提示。</summary>
        private void WarnSelfEcho(IPEndPoint remote)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastSelfEchoWarnUtc < SelfEndPointWarnInterval) return;
            _lastSelfEchoWarnUtc = now;

            Log.Warn(Title, string.Format(
                "数据报来自本机自身端点 {0}（自己发给自己的），已跳过回显以避免自激循环；如需测试收发请用对端端口或另一台主机。",
                remote));
        }

        private bool TryResolveRemote(out IPEndPoint remote)
        {
            remote = null;

            if (RemotePort <= 0 || RemotePort > 65535)
            {
                Log.Warn(Title, "远端端口超出范围：" + RemotePort);
                return false;
            }

            if (Functions.IsIPv4Address(RemoteHost))
            {
                remote = new IPEndPoint(IPAddress.Parse(RemoteHost), RemotePort);
                return true;
            }

            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(RemoteHost);
                for (int i = 0; i < addresses.Length; i++)
                {
                    if (addresses[i].AddressFamily != AddressFamily.InterNetwork) continue;
                    remote = new IPEndPoint(addresses[i], RemotePort);
                    return true;
                }

                Log.Warn(Title, "主机名未解析到 IPv4 地址：" + RemoteHost);
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(Title, "解析远端主机失败", ex);
                return false;
            }
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            OnPropertyChanged("PendingSendCount");

            UdpComm comm = _comm;
            if (comm == null) return;

            bool connected = comm.RemoteEndPoint != null;
            if (connected != IsConnected) IsConnected = connected;
        }
    }

    /// <summary>UDP 服务端：被动接收任意来源，默认回显。</summary>
    public sealed class UdpServerViewModel : UdpViewModelBase
    {
        public UdpServerViewModel(LogHub log, ProtocolCodec codec)
            : base("UDP 服务端", log, codec, true, 9001)
        {
        }
    }

    /// <summary>UDP 客户端：默认本地随机端口，可固定远端后无参发送。</summary>
    public sealed class UdpClientViewModel : UdpViewModelBase
    {
        public UdpClientViewModel(LogHub log, ProtocolCodec codec)
            : base("UDP 客户端", log, codec, false, 0)
        {
            // 与服务端同时回显会形成数据报乒乓，客户端默认关闭
            EchoEnabled = false;
        }
    }
}
