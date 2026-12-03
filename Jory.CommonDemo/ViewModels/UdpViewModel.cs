using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.Services;
using Jory.Communication.Sockets;

namespace Jory.CommonDemo.ViewModels
{
    /// <summary>
    /// UDP 面板基类：Open/Close、收发、广播、组播、固定远端。
    /// 服务端与客户端共用同一份逻辑，仅默认端口与界面差异由 <see cref="IsServer"/> 决定。
    /// </summary>
    public abstract class UdpViewModelBase : TransportViewModelBase
    {
        private readonly DispatcherTimer _refreshTimer;

        private UdpEndpoint _endpoint;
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
            get { return _endpoint == null ? 0 : _endpoint.PendingSendCount; }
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
            if (!Functions.IsValidIPAddress(BindAddress) || !IPAddress.TryParse(BindAddress, out address))
            {
                Log.Warn(Title, "绑定地址不是合法 IPv4 地址：" + BindAddress);
                return;
            }

            if (LocalPort < 0 || LocalPort > 65535)
            {
                Log.Warn(Title, "本地端口超出范围：" + LocalPort);
                return;
            }

            var endpoint = new UdpEndpoint(new IPEndPoint(address, LocalPort))
            {
                ReceiveBufferSize = Math.Max(512, ReceiveBufferSize),
                EnableBroadcast = EnableBroadcast,
                ReuseAddress = ReuseAddress,
                EnableMulticastLoopback = true
            };

            endpoint.DatagramReceived += OnDatagramReceived;
            endpoint.SendFailed += OnSendFailed;
            endpoint.ReceiveFailed += OnReceiveFailed;
            endpoint.Error += OnEndpointError;
            endpoint.Closed += OnEndpointClosed;

            try
            {
                endpoint.Open();
            }
            catch (Exception ex)
            {
                Log.Error(Title, "打开 UDP 端点失败", ex);
                endpoint.Dispose();
                return;
            }

            _endpoint = endpoint;
            IsRunning = true;
            IsConnected = false;
            LocalInfo = endpoint.LocalEndPoint.ToString();
            _refreshTimer.Start();

            Log.Info(Title, string.Format("端点已打开：{0}（广播={1}，端口复用={2}，接收缓冲 {3} 字节）",
                LocalInfo, EnableBroadcast, ReuseAddress, ReceiveBufferSize));
        }

        public override void Stop()
        {
            UdpEndpoint endpoint = _endpoint;
            _endpoint = null;

            _refreshTimer.Stop();

            if (endpoint != null)
            {
                endpoint.DatagramReceived -= OnDatagramReceived;
                endpoint.SendFailed -= OnSendFailed;
                endpoint.ReceiveFailed -= OnReceiveFailed;
                endpoint.Error -= OnEndpointError;
                endpoint.Closed -= OnEndpointClosed;

                endpoint.Close();
                endpoint.Dispose();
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
            if (!EnsureEndpoint()) return;

            IPEndPoint remote;
            if (!TryResolveRemote(out remote)) return;

            byte[] payload = ProtocolCodec.ParseInput(SendText, SendAsHex);
            SendPayload(payload, remote, null);
        }

        public void SendBroadcast()
        {
            if (!EnsureEndpoint()) return;

            if (!EnableBroadcast)
            {
                Log.Warn(Title, "未启用广播（需在打开前勾选“允许广播”并重新打开）。");
                return;
            }

            var target = new IPEndPoint(IPAddress.Broadcast, RemotePort);
            byte[] payload = ProtocolCodec.ParseInput(SendText, SendAsHex);
            SendPayload(payload, target, "广播");
        }

        public void ConnectRemote()
        {
            if (!EnsureEndpoint()) return;

            IPEndPoint remote;
            if (!TryResolveRemote(out remote)) return;

            try
            {
                _endpoint.Connect(remote);
                IsConnected = true;
                Log.Info(Title, "已固定远端：" + remote + "（此后无参发送只发往该端点）");
            }
            catch (Exception ex)
            {
                Log.Error(Title, "连接固定远端失败", ex);
            }
        }

        public void DisconnectRemote()
        {
            if (_endpoint == null) return;

            _endpoint.Disconnect();
            IsConnected = false;
            Log.Info(Title, "已解除固定远端，可向任意端点发送。");
        }

        public void JoinMulticast()
        {
            if (!EnsureEndpoint()) return;

            IPAddress group;
            if (!IPAddress.TryParse(MulticastGroup, out group))
            {
                Log.Warn(Title, "组播地址非法：" + MulticastGroup);
                return;
            }

            try
            {
                _endpoint.JoinMulticastGroup(group);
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
            if (_endpoint == null) return;

            IPAddress group;
            if (!IPAddress.TryParse(MulticastGroup, out group))
            {
                Log.Warn(Title, "组播地址非法：" + MulticastGroup);
                return;
            }

            try
            {
                _endpoint.LeaveMulticastGroup(group);
                MulticastState = "未加入组播组";
                Log.Info(Title, "已退出组播组 " + group);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "退出组播组失败", ex);
            }
        }

        private void SendPayload(byte[] payload, IPEndPoint remote, string tag)
        {
            if (payload.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            if (payload.Length > UdpEndpoint.MaxDatagramSize)
            {
                Log.Warn(Title, string.Format("负载 {0} 字节超过单个数据报上限 {1} 字节。",
                    payload.Length, UdpEndpoint.MaxDatagramSize));
                return;
            }

            try
            {
                bool sent = _endpoint.IsConnected && _endpoint.RemoteEndPoint != null
                    ? _endpoint.Send(payload)
                    : _endpoint.Send(payload, remote);

                if (!sent)
                {
                    Log.Warn(Title, "发送队列已满或端点已关闭，数据报被丢弃。");
                    return;
                }

                CountSend(payload.Length);
                LogFrame((tag == null ? "TX → " : "TX(" + tag + ") → ") + remote, payload);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "发送数据报失败", ex);
            }
        }

        private void OnDatagramReceived(UdpEndpoint endpoint, UdpPacket packet)
        {
            CountReceive(packet.Length);

            Post(() => LastPeer = packet.RemoteEndPoint == null ? "-" : packet.RemoteEndPoint.ToString());

            LogFrame("RX ← " + packet.RemoteEndPoint + (packet.Truncated ? "（已截断）" : string.Empty), packet.Payload);

            if (!EchoEnabled) return;

            try
            {
                if (endpoint.Send(packet))
                {
                    CountSend(packet.Length);
                    LogFrame("TX(ECHO) → " + packet.RemoteEndPoint, packet.Payload);
                }
            }
            catch (Exception ex)
            {
                Log.Error(Title, "回发数据报失败", ex);
            }
        }

        private void OnSendFailed(UdpEndpoint endpoint, EndPoint remote, SocketError error)
        {
            Log.Warn(Title, string.Format("数据报发送失败 → {0}：{1}", remote, error));
        }

        private void OnReceiveFailed(UdpEndpoint endpoint, EndPoint remote, SocketError error)
        {
            Log.Warn(Title, string.Format("数据报接收失败 ← {0}：{1}", remote, error));
        }

        private void OnEndpointError(UdpEndpoint endpoint, Exception exception)
        {
            Log.Error(Title, "端点异常", exception);
        }

        private void OnEndpointClosed(UdpEndpoint endpoint, Exception reason)
        {
            Post(() =>
            {
                IsRunning = false;
                IsConnected = false;
            });

            Log.Info(Title, reason == null ? "端点已关闭。" : "端点被关闭：" + reason.Message);
        }

        private bool EnsureEndpoint()
        {
            if (_endpoint != null && IsRunning) return true;
            Log.Warn(Title, "端点尚未打开。");
            return false;
        }

        private bool TryResolveRemote(out IPEndPoint remote)
        {
            remote = null;

            if (RemotePort <= 0 || RemotePort > 65535)
            {
                Log.Warn(Title, "远端端口超出范围：" + RemotePort);
                return false;
            }

            if (Functions.IsValidIPAddress(RemoteHost))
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

            if (_endpoint == null) return;

            bool connected = _endpoint.IsConnected;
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
