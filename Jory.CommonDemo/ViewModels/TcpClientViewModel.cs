using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.Services;
using Jory.Communication;
using Jory.Communication.Sockets;

namespace Jory.CommonDemo.ViewModels
{
    /// <summary>TCP 客户端面板：连接管理、自动重连、握手负载、RTT 与批量吞吐。</summary>
    public sealed class TcpClientViewModel : TransportViewModelBase
    {
        private const string PingPrefix = "PING|";

        private readonly DispatcherTimer _refreshTimer;

        private TcpClientConnection _connection;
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
                TcpSession session = _connection == null ? null : _connection.Session;
                return session == null ? 0 : session.PendingSendCount;
            }
        }

        public ICommand SendCommand { get; }

        public ICommand SendBatchCommand { get; }

        public ICommand PingCommand { get; }

        public override void Start()
        {
            if (IsRunning) return;

            if (Port <= 0 || Port > 65535)
            {
                Log.Warn(Title, "端口超出范围：" + Port);
                return;
            }

            ProtocolMode mode = CurrentMode;
            Func<IPacketReader> readerFactory = mode == ProtocolMode.Raw
                ? (Func<IPacketReader>)null
                : () => Codec.CreatePacketReader(mode);

            TcpClientConnection connection;
            try
            {
                connection = new TcpClientConnection(Host, Port, readerFactory);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "创建连接失败", ex);
                return;
            }

            connection.AutoReconnect = AutoReconnect;
            connection.ConnectTimeout = Math.Max(0, ConnectTimeout);
            connection.ReconnectDelay = Math.Max(0, ReconnectDelay);
            connection.ReceiveBufferSize = Math.Max(1024, ReceiveBufferSize);

            if (SendHelloOnConnect)
            {
                byte[] hello = ProtocolCodec.ParseInput(HelloText, false);
                if (hello.Length > 0) connection.ConnectPayload = Codec.Encode(mode, hello);
            }

            connection.Connected += OnConnected;
            connection.Closed += OnClosed;
            connection.PacketsReceived += OnPacketsReceived;
            connection.DataReceived += OnDataReceived;
            connection.Error += OnClientError;
            connection.ConnectFailed += OnConnectFailed;
            connection.RetryScheduled += OnRetryScheduled;

            _connection = connection;
            IsRunning = true;
            ConnectionState = "连接中…";
            ServerEndPointText = string.Format("{0}:{1}", Host, Port);
            _refreshTimer.Start();

            Log.Info(Title, string.Format("发起连接 {0}:{1}（{2}，自动重连={3}，超时 {4} ms）",
                Host, Port, mode.GetDescription(), AutoReconnect, ConnectTimeout));

            connection.Start();
        }

        public override void Stop()
        {
            TcpClientConnection connection = _connection;
            _connection = null;

            _refreshTimer.Stop();

            if (connection != null)
            {
                connection.Connected -= OnConnected;
                connection.Closed -= OnClosed;
                connection.PacketsReceived -= OnPacketsReceived;
                connection.DataReceived -= OnDataReceived;
                connection.Error -= OnClientError;
                connection.ConnectFailed -= OnConnectFailed;
                connection.RetryScheduled -= OnRetryScheduled;

                connection.Stop();
                connection.Dispose();
            }

            IsRunning = false;
            IsConnected = false;
            ConnectionState = "未连接";
            OnPropertyChanged("PendingSendCount");

            Log.Info(Title, "已断开并停止自动重连。");
        }

        private void OnConnected(TcpClientConnection connection)
        {
            Post(() =>
            {
                IsConnected = true;
                ConnectionState = "已连接";
                ServerEndPointText = connection.ServerEndPoint == null ? "-" : connection.ServerEndPoint.ToString();
            });

            Log.Info(Title, "连接成功：" + connection.ServerEndPoint);
        }

        private void OnClosed(TcpClientConnection connection, Exception reason)
        {
            Post(() =>
            {
                IsConnected = false;
                ConnectionState = reason == null ? "已断开" : "断开：" + reason.Message;

                if (IsRunning && AutoReconnect) ConnectionState += "（等待重连）";
            });

            Log.Info(Title, reason == null ? "连接已关闭。" : "连接已关闭：" + reason.Message);
        }

        private void OnConnectFailed(TcpClientConnection connection, EndPoint endPoint, SocketError error, int attempt)
        {
            Post(() => ConnectionState = string.Format("第 {0} 次连接失败：{1}", attempt, error));
            Log.Warn(Title, string.Format("第 {0} 次连接 {1} 失败：{2}", attempt, endPoint, error));
        }

        private void OnRetryScheduled(TcpClientConnection connection, EndPoint endPoint, int attempt, int delay)
        {
            Post(() => ConnectionState = string.Format("第 {0} 次重连将在 {1} ms 后发起", attempt + 1, delay));
            Log.Info(Title, string.Format("已安排第 {0} 次重连，延迟 {1} ms，目标 {2}", attempt + 1, delay, endPoint));
        }

        private void OnClientError(TcpClientConnection connection, Exception exception)
        {
            Log.Error(Title, "客户端异常", exception);
        }

        private void OnPacketsReceived(TcpClientConnection connection, IList<byte[]> packets)
        {
            for (int i = 0; i < packets.Count; i++)
            {
                byte[] packet = packets[i];
                CountReceive(packet.Length);
                LogFrame("RX", packet);
                HandlePingReply(packet);
            }
        }

        private void OnDataReceived(TcpClientConnection connection, byte[] data)
        {
            if (CurrentMode != ProtocolMode.Raw) return;

            CountReceive(data.Length);
            if (LogRawChunks) LogFrame("RX(RAW)", data);
            HandlePingReply(data);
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
            if (!EnsureConnection()) return;

            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            if (_connection.Send(frame))
            {
                CountSend(frame.Length);
                LogFrame("TX", frame);
            }
            else
            {
                Log.Warn(Title, "连接不可用，发送被丢弃。");
            }
        }

        private void SendPing()
        {
            if (!EnsureConnection()) return;

            long stamp = Stopwatch.GetTimestamp();
            byte[] payload = Encoding.UTF8.GetBytes(PingPrefix + stamp);
            byte[] frame = Codec.Encode(CurrentMode, payload);

            if (_connection.Send(frame))
            {
                CountSend(frame.Length);
                Log.Info(Title, "已发送 Ping，等待服务端回显…");
            }
        }

        private void SendBatch()
        {
            if (!EnsureConnection()) return;

            int count = Math.Max(1, BatchCount);
            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            int accepted = 0;
            double totalMs = StopwatchHelper.Measure(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    if (_connection.Send(frame)) accepted++;
                }
            });

            CountSend(accepted, (long)frame.Length * accepted);

            double perFrame = accepted == 0 ? 0 : totalMs / accepted;
            double throughput = totalMs <= 0 ? 0 : accepted * 1000.0 / totalMs;

            Log.Info(Title, string.Format("批量入队 {0} 帧，耗时 {1:F3} ms，平均 {2:F4} ms/帧，理论吞吐 {3:F0} 帧/秒",
                accepted, totalMs, perFrame, throughput));
        }

        private bool EnsureConnection()
        {
            TcpClientConnection connection = _connection;
            if (connection == null || !connection.IsConnected)
            {
                Log.Warn(Title, "尚未连接，请先点击“连接”。");
                return false;
            }

            return true;
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            OnPropertyChanged("PendingSendCount");

            if (_connection != null)
            {
                bool connected = _connection.IsConnected;
                if (connected != IsConnected) IsConnected = connected;
            }
        }
    }
}
