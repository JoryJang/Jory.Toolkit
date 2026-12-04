using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.Services;
using Jory.Communication;
using Jory.Communication.Sockets;

// System.Diagnostics 也有同名类型，这里明确指向通信库的接收事件参数
using DataReceivedEventArgs = Jory.Communication.DataReceivedEventArgs;

namespace Jory.ToolkitDemo.ViewModels
{
    /// <summary>TCP 客户端面板：连接管理、自动重连、握手负载、RTT 与批量吞吐。</summary>
    /// <remarks>
    /// 重构后内核层（<see cref="TcpClientConnection"/>）只负责单次连接，重连策略收敛到
    /// <see cref="ReconnectManager"/> 一处：本面板用 <see cref="TcpClientComm"/> 表达流式双工连接，
    /// 勾选"自动重连"时再用管理器包裹它，避免出现两层各自重试的竞态。
    /// </remarks>
    public sealed class TcpClientViewModel : TransportViewModelBase
    {
        private const string PingPrefix = "PING|";

        private readonly DispatcherTimer _refreshTimer;

        /// <summary>当前连接门面，未运行时为 null</summary>
        private TcpClientComm _comm;

        /// <summary>当前重连管理器，未启用自动重连时为 null</summary>
        private ReconnectManager _manager;

        private bool _isConnected;
        private string _connectionState = "未连接";
        private string _roundTripText = "-";
        private string _serverEndPointText = "-";

        private string _host = "127.0.0.1";
        private int _port = 9000;
        private bool _autoReconnect = true;
        private int _connectTimeout = 5000;
        private int _reconnectDelay = 500;
        private int _receiveBufferSize = 8192;
        private bool _sendHelloOnConnect = true;
        private string _helloText = "HELLO";
        private int _batchCount = 100;

        public TcpClientViewModel(LogHub log, ProtocolCodec codec)
            : base("TCP 客户端", log, codec)
        {
            SendCommand = new RelayCommand(Send, () => IsConnected);
            SendBatchCommand = new RelayCommand(SendBatch, () => IsConnected);
            PingCommand = new RelayCommand(SendPing, () => IsConnected);

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _refreshTimer.Tick += OnRefreshTick;
        }

        public string Host
        {
            get { return _host; }
            set { SetProperty(ref _host, value); }
        }

        public int Port
        {
            get { return _port; }
            set { SetProperty(ref _port, value); }
        }

        public bool AutoReconnect
        {
            get { return _autoReconnect; }
            set { SetProperty(ref _autoReconnect, value); }
        }

        public int ConnectTimeout
        {
            get { return _connectTimeout; }
            set { SetProperty(ref _connectTimeout, value); }
        }

        public int ReconnectDelay
        {
            get { return _reconnectDelay; }
            set { SetProperty(ref _reconnectDelay, value); }
        }

        public int ReceiveBufferSize
        {
            get { return _receiveBufferSize; }
            set { SetProperty(ref _receiveBufferSize, value); }
        }

        public bool SendHelloOnConnect
        {
            get { return _sendHelloOnConnect; }
            set { SetProperty(ref _sendHelloOnConnect, value); }
        }

        public string HelloText
        {
            get { return _helloText; }
            set { SetProperty(ref _helloText, value); }
        }

        public int BatchCount
        {
            get { return _batchCount; }
            set { SetProperty(ref _batchCount, value); }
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

        public string ConnectionState
        {
            get { return _connectionState; }
            private set { SetProperty(ref _connectionState, value); }
        }

        public string ServerEndPointText
        {
            get { return _serverEndPointText; }
            private set { SetProperty(ref _serverEndPointText, value); }
        }

        public string RoundTripText
        {
            get { return _roundTripText; }
            private set { SetProperty(ref _roundTripText, value); }
        }

        public int PendingSendCount
        {
            get
            {
                TcpClientComm comm = _comm;
                if (comm == null) return 0;

                TcpSession session = comm.Session;
                return session == null ? 0 : session.PendingSendCount;
            }
        }

        public ICommand SendCommand { get; }

        public ICommand SendBatchCommand { get; }

        public ICommand PingCommand { get; }

        /// <summary>当前服务端端点文本，未连接时回退为界面填写的地址。</summary>
        private string PeerText
        {
            get
            {
                TcpClientComm comm = _comm;
                if (comm != null && comm.ServerEndPoint != null) return comm.ServerEndPoint.ToString();
                return string.Format("{0}:{1}", Host, Port);
            }
        }

        public override void Start()
        {
            if (IsRunning) return;

            if (Port <= 0 || Port > 65535)
            {
                Log.Warn(Title, "端口超出范围：" + Port);
                return;
            }

            ProtocolMode mode = CurrentMode;

            TcpClientComm comm;
            try
            {
                comm = new TcpClientComm(Host, Port);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "创建连接失败", ex);
                return;
            }

            comm.ConnectTimeout = Math.Max(0, ConnectTimeout);
            comm.ReceiveBufferSize = Math.Max(1024, ReceiveBufferSize);

            // 客户端与服务端现在对称：都通过 PacketReaderFactory 挂分包器
            if (mode != ProtocolMode.Raw) comm.PacketReaderFactory = () => Codec.CreatePacketReader(mode);

            if (SendHelloOnConnect)
            {
                byte[] hello = ProtocolCodec.ParseInput(HelloText, false);
                if (hello.Length > 0) comm.ConnectPayload = Codec.Encode(mode, hello);
            }

            comm.DataReceived += OnDataReceived;
            comm.PacketsReceived += OnPacketsReceived;
            comm.StateChanged += OnStateChanged;
            comm.ErrorOccurred += OnCommError;

            _comm = comm;
            IsRunning = true;
            ConnectionState = "连接中…";
            ServerEndPointText = string.Format("{0}:{1}", Host, Port);
            _refreshTimer.Start();

            if (AutoReconnect)
            {
                int initialDelay = Math.Max(100, ReconnectDelay);
                var manager = new ReconnectManager(comm)
                {
                    InitialDelay = initialDelay,
                    MaxDelay = Math.Max(1000, initialDelay * 8),
                    ReconnectDelay = Math.Max(0, ReconnectDelay)
                };

                manager.Connected += OnManagerConnected;
                manager.ConnectFailed += OnManagerConnectFailed;
                _manager = manager;

                Log.Info(Title, string.Format("发起连接 {0}:{1}（{2}，自动重连=开，初始退避 {3} ms）",
                    Host, Port, mode.GetDescription(), initialDelay));

                ObserveOpen(manager.StartAsync(), true);
            }
            else
            {
                Log.Info(Title, string.Format("发起连接 {0}:{1}（{2}，自动重连=关，超时 {3} ms）",
                    Host, Port, mode.GetDescription(), ConnectTimeout));

                ObserveOpen(comm.OpenAsync(), false);
            }
        }

        public override void Stop()
        {
            ReconnectManager manager = _manager;
            TcpClientComm comm = _comm;
            _manager = null;
            _comm = null;

            _refreshTimer.Stop();

            if (comm != null)
            {
                comm.DataReceived -= OnDataReceived;
                comm.PacketsReceived -= OnPacketsReceived;
                comm.StateChanged -= OnStateChanged;
                comm.ErrorOccurred -= OnCommError;
            }

            if (manager != null)
            {
                manager.Connected -= OnManagerConnected;
                manager.ConnectFailed -= OnManagerConnectFailed;

                // 管理器拥有连接的所有权：Dispose 会停止重连并释放被管理的 TcpClientComm
                manager.Dispose();
            }
            else if (comm != null)
            {
                try
                {
                    comm.CloseAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log.Warn(Title, "关闭连接异常：" + ex.Message);
                }

                comm.Dispose();
            }

            IsRunning = false;
            IsConnected = false;
            ConnectionState = "未连接";
            OnPropertyChanged("PendingSendCount");

            Log.Info(Title, "已断开并停止自动重连。");
        }

        /// <summary>连接动作在后台完成，避免首次连接/重试等待阻塞 UI 线程。</summary>
        private void ObserveOpen(Task openTask, bool managedByReconnect)
        {
            openTask.ContinueWith(t =>
            {
                if (!t.IsFaulted || !IsRunning) return;

                Exception error = t.Exception == null ? null : t.Exception.GetBaseException();
                Post(() =>
                {
                    if (!IsRunning) return;
                    ConnectionState = "连接失败：" + (error == null ? "未知错误" : error.Message);
                });

                Log.Error(Title, managedByReconnect ? "自动重连尚未成功，管理器会继续尝试" : "打开连接失败", error);
            }, TaskScheduler.Default);
        }

        private void OnStateChanged(object sender, CommState state)
        {
            var comm = sender as TcpClientComm;
            if (comm == null) return;

            string endPoint = comm.ServerEndPoint == null ? "-" : comm.ServerEndPoint.ToString();
            bool waitingReconnect = IsRunning && AutoReconnect;

            switch (state)
            {
                case CommState.Opening:
                    Post(() =>
                    {
                        IsConnected = false;
                        ConnectionState = "连接中…";
                    });
                    break;

                case CommState.Open:
                    Post(() =>
                    {
                        IsConnected = true;
                        ConnectionState = "已连接";
                        ServerEndPointText = endPoint;
                    });
                    Log.Info(Title, "连接成功：" + endPoint);
                    break;

                case CommState.Faulted:
                    Post(() =>
                    {
                        IsConnected = false;
                        ConnectionState = "连接失败";
                    });
                    break;

                default:
                    Post(() =>
                    {
                        IsConnected = false;
                        ConnectionState = waitingReconnect ? "已断开（等待重连）" : "已断开";
                    });
                    Log.Info(Title, "连接已关闭。");
                    break;
            }
        }

        private void OnManagerConnected(object sender, ReconnectManager manager)
        {
            Log.Info(Title, "重连管理器已建立连接，开始正常收发。");
        }

        private void OnManagerConnectFailed(object sender, CommErrorEventArgs e)
        {
            var manager = sender as ReconnectManager;
            int attempts = manager == null ? 0 : manager.AttemptCount;

            Post(() => ConnectionState = string.Format("第 {0} 次连接失败，等待退避", attempts));
            Log.Warn(Title, string.Format("第 {0} 次连接失败：{1}", attempts, e.Error.Message));
        }

        private void OnCommError(object sender, CommErrorEventArgs e)
        {
            Log.Error(Title, "客户端异常", e.Error);
        }

        private void OnPacketsReceived(object sender, SessionPacketsEventArgs e)
        {
            string peer = PeerText;

            for (int i = 0; i < e.Packets.Count; i++)
            {
                byte[] packet = e.Packets[i];
                CountReceive(packet.Length);
                LogFrame("RX", packet, peer);
                HandlePingReply(packet);
            }
        }

        private void OnDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (CurrentMode != ProtocolMode.Raw) return;

            CountReceive(e.Data.Length);
            if (LogRawChunks) LogFrame("RX(RAW)", e.Data, PeerText);
            HandlePingReply(e.Data);
        }

        private void HandlePingReply(byte[] payload)
        {
            string text;
            try
            {
                text = Encoding.UTF8.GetString(payload);
            }
            catch (Exception)
            {
                return;
            }

            if (!text.StartsWith(PingPrefix, StringComparison.Ordinal)) return;

            long stamp;
            if (!long.TryParse(text.Substring(PingPrefix.Length), out stamp)) return;

            double elapsedMs = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
            RoundTripText = elapsedMs.ToString("F3") + " ms";
            Log.Info(Title, string.Format("Ping 往返 {0:F3} ms", elapsedMs));
        }

        private void Send()
        {
            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            string reason;
            if (TrySend(frame, out reason))
            {
                CountSend(frame.Length);
                LogFrame("TX", frame, PeerText);
            }
            else
            {
                Log.Warn(Title, "发送被丢弃：" + reason);
            }
        }

        private void SendPing()
        {
            long stamp = Stopwatch.GetTimestamp();
            byte[] payload = Encoding.UTF8.GetBytes(PingPrefix + stamp);
            byte[] frame = Codec.Encode(CurrentMode, payload);

            string reason;
            if (TrySend(frame, out reason))
            {
                CountSend(frame.Length);
                LogFrame("TX(PING)", payload, PeerText);
                Log.Info(Title, "已发送 Ping，等待服务端回显…");
            }
            else
            {
                Log.Warn(Title, "Ping 发送被丢弃：" + reason);
            }
        }

        private void SendBatch()
        {
            int count = Math.Max(1, BatchCount);
            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            int accepted = 0;
            string lastReason = null;
            double totalMs = StopwatchHelper.Measure(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    string reason;
                    if (TrySend(frame, out reason)) accepted++;
                    else lastReason = reason;
                }
            });

            CountSend(accepted, (long)frame.Length * accepted);
            if (accepted > 0) LogFrame("TX(批量)", frame, string.Format("{0} 帧 → {1}", accepted, PeerText));

            double perFrame = accepted == 0 ? 0 : totalMs / accepted;
            double throughput = totalMs <= 0 ? 0 : accepted * 1000.0 / totalMs;

            Log.Info(Title, string.Format("批量入队 {0}/{1} 帧，耗时 {2:F3} ms，平均 {3:F4} ms/帧，理论吞吐 {4:F0} 帧/秒",
                accepted, count, totalMs, perFrame, throughput));

            if (accepted < count && lastReason != null) Log.Warn(Title, "部分帧未入队：" + lastReason);
        }

        /// <summary>把整帧交给门面入队；返回 false 时通过 reason 说明原因。</summary>
        private bool TrySend(byte[] frame, out string reason)
        {
            reason = null;

            TcpClientComm comm = _comm;
            if (comm == null || !comm.IsOpen)
            {
                reason = "尚未连接，请先点击“连接”。";
                return false;
            }

            try
            {
                // 门面的 SendAsync 语义是"已入队"，内核同步完成，这里不会长时间阻塞
                comm.SendAsync(frame).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            OnPropertyChanged("PendingSendCount");

            TcpClientComm comm = _comm;
            if (comm == null) return;

            bool connected = comm.IsConnected;
            if (connected != IsConnected) IsConnected = connected;
        }
    }
}
