using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.Services;
using Jory.Communication;
using Jory.Communication.Sockets;

namespace Jory.CommonDemo.ViewModels
{
    /// <summary>服务端会话列表项：包装 TcpSession，定时刷新活跃时间。</summary>
    public sealed class SessionItem : PropertyChangedModel
    {
        public SessionItem(TcpSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            Session = session;
        }

        public TcpSession Session { get; }

        public string Display
        {
            get
            {
                string id = Session.Id.ToString("N").Substring(0, 8);
                string remote = Session.RemoteEndPoint == null ? "-" : Session.RemoteEndPoint.ToString();
                return string.Format("{0}  [{1}]", remote, id);
            }
        }

        public string LastActiveText
        {
            get { return Session.LastActiveTime.ToLocalTime().ToString("HH:mm:ss.fff"); }
        }

        public int PendingSendCount
        {
            get { return Session.PendingSendCount; }
        }

        public bool IsClosed
        {
            get { return Session.IsClosed; }
        }

        public void Refresh()
        {
            OnPropertyChanged("LastActiveText");
            OnPropertyChanged("PendingSendCount");
            OnPropertyChanged("IsClosed");
            OnPropertyChanged("Display");
        }
    }

    /// <summary>TCP 服务端面板：监听、会话管理、分包接收、单播/广播发送。</summary>
    public sealed class TcpServerViewModel : TransportViewModelBase
    {
        private readonly DispatcherTimer _refreshTimer;

        private TcpServer _server;
        private SessionItem _selectedSession;

        private string _bindAddress = "0.0.0.0";
        private int _port = 9000;
        private int _backlog = 512;
        private int _receiveBufferSize = 8192;
        private bool _noDelay = true;
        private string _listenInfo = "未监听";

        public TcpServerViewModel(LogHub log, ProtocolCodec codec)
            : base("TCP 服务端", log, codec)
        {
            Sessions = new ObservableCollection<SessionItem>();

            DisconnectSelectedCommand = new RelayCommand(DisconnectSelected, () => _selectedSession != null);
            DisconnectAllCommand = new RelayCommand(DisconnectAll, () => Sessions.Count > 0);
            SendToSelectedCommand = new RelayCommand(SendToSelected, () => _selectedSession != null);
            BroadcastCommand = new RelayCommand(Broadcast, () => Sessions.Count > 0);

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _refreshTimer.Tick += OnRefreshTick;
        }

        public string BindAddress
        {
            get { return _bindAddress; }
            set { SetProperty(ref _bindAddress, value); }
        }

        public int Port
        {
            get { return _port; }
            set { SetProperty(ref _port, value); }
        }

        public int Backlog
        {
            get { return _backlog; }
            set { SetProperty(ref _backlog, value); }
        }

        public int ReceiveBufferSize
        {
            get { return _receiveBufferSize; }
            set { SetProperty(ref _receiveBufferSize, value); }
        }

        public bool NoDelay
        {
            get { return _noDelay; }
            set { SetProperty(ref _noDelay, value); }
        }

        public string ListenInfo
        {
            get { return _listenInfo; }
            private set { SetProperty(ref _listenInfo, value); }
        }

        public ObservableCollection<SessionItem> Sessions { get; }

        public SessionItem SelectedSession
        {
            get { return _selectedSession; }
            set
            {
                if (!SetProperty(ref _selectedSession, value)) return;
                RelayCommand.Touch();
            }
        }

        public int SessionCount
        {
            get { return Sessions.Count; }
        }

        public ICommand DisconnectSelectedCommand { get; }

        public ICommand DisconnectAllCommand { get; }

        public ICommand SendToSelectedCommand { get; }

        public ICommand BroadcastCommand { get; }

        public override void Start()
        {
            if (IsRunning) return;

            IPAddress address;
            if (!Functions.IsValidIPAddress(BindAddress) || !IPAddress.TryParse(BindAddress, out address))
            {
                Log.Warn(Title, "监听地址不是合法 IPv4 地址：" + BindAddress);
                return;
            }

            if (Port < 0 || Port > 65535)
            {
                Log.Warn(Title, "端口超出范围：" + Port);
                return;
            }

            var server = new TcpServer(new IPEndPoint(address, Port))
            {
                Backlog = Math.Max(1, Backlog),
                ReceiveBufferSize = Math.Max(1024, ReceiveBufferSize),
                NoDelay = NoDelay
            };

            ProtocolMode mode = CurrentMode;
            if (mode != ProtocolMode.Raw) server.PacketReaderFactory = () => Codec.CreatePacketReader(mode);

            server.SessionAccepted += OnSessionAccepted;
            server.AcceptFailed += OnAcceptFailed;
            server.Error += OnServerError;

            try
            {
                server.Start();
            }
            catch (Exception ex)
            {
                Log.Error(Title, "监听失败", ex);
                server.Dispose();
                return;
            }

            _server = server;
            IsRunning = true;
            ListenInfo = server.LocalEndPoint.ToString();
            _refreshTimer.Start();

            Log.Info(Title, string.Format("开始监听 {0}（{1}，NoDelay={2}，缓冲区 {3} 字节）",
                ListenInfo, mode.GetDescription(), NoDelay, ReceiveBufferSize));
        }

        public override void Stop()
        {
            TcpServer server = _server;
            _server = null;

            _refreshTimer.Stop();

            if (server != null)
            {
                server.SessionAccepted -= OnSessionAccepted;
                server.AcceptFailed -= OnAcceptFailed;
                server.Error -= OnServerError;
                server.Dispose();
            }

            Sessions.Clear();
            SelectedSession = null;
            IsRunning = false;
            ListenInfo = "未监听";
            OnPropertyChanged("SessionCount");

            Log.Info(Title, "已停止监听并关闭全部会话。");
        }

        private void OnSessionAccepted(TcpServer server, TcpSession session)
        {
            session.PacketsReceived += OnSessionPackets;
            session.DataReceived += OnSessionData;
            session.Closed += OnSessionClosed;
            session.Error += OnSessionError;

            var item = new SessionItem(session);
            Post(() =>
            {
                Sessions.Add(item);
                if (SelectedSession == null) SelectedSession = item;
                OnPropertyChanged("SessionCount");
            });

            Log.Info(Title, "接受连接：" + item.Display);
        }

        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            session.PacketsReceived -= OnSessionPackets;
            session.DataReceived -= OnSessionData;
            session.Closed -= OnSessionClosed;
            session.Error -= OnSessionError;

            Post(() =>
            {
                SessionItem item = Find(session);
                if (item != null)
                {
                    Sessions.Remove(item);
                    if (ReferenceEquals(SelectedSession, item)) SelectedSession = Sessions.Count > 0 ? Sessions[0] : null;
                }

                OnPropertyChanged("SessionCount");
            });

            Log.Info(Title, reason == null
                ? "会话正常关闭：" + session.RemoteEndPoint
                : "会话异常关闭：" + session.RemoteEndPoint + " → " + reason.Message);
        }

        private void OnSessionError(TcpSession session, Exception exception)
        {
            Log.Error(Title, "会话异常 " + session.RemoteEndPoint, exception);
        }

        private void OnSessionPackets(TcpSession session, IList<byte[]> packets)
        {
            for (int i = 0; i < packets.Count; i++)
            {
                byte[] packet = packets[i];
                CountReceive(packet.Length);
                LogFrame("RX", packet);

                if (!EchoEnabled || session.IsClosed) continue;

                byte[] frame = Codec.Encode(CurrentMode, packet);
                if (session.Send(frame))
                {
                    CountSend(frame.Length);
                    LogFrame("TX(ECHO)", packet);
                }
            }
        }

        private void OnSessionData(TcpSession session, byte[] data)
        {
            if (CurrentMode != ProtocolMode.Raw) return;

            CountReceive(data.Length);
            if (LogRawChunks) LogFrame("RX(RAW)", data);

            if (!EchoEnabled || session.IsClosed) return;
            if (session.Send(data))
            {
                CountSend(data.Length);
                LogFrame("TX(ECHO)", data);
            }
        }

        private void OnAcceptFailed(TcpServer server, SocketError error)
        {
            Log.Warn(Title, "接受连接失败：" + error);
        }

        private void OnServerError(TcpServer server, Exception exception)
        {
            Log.Error(Title, "服务端异常", exception);
        }

        private void SendToSelected()
        {
            SessionItem item = SelectedSession;
            if (item == null)
            {
                Log.Warn(Title, "请先在会话列表中选择一个会话。");
                return;
            }

            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            if (item.Session.Send(frame))
            {
                CountSend(frame.Length);
                LogFrame("TX → " + item.Display, frame);
            }
            else
            {
                Log.Warn(Title, "会话已关闭，发送被丢弃。");
            }
        }

        private void Broadcast()
        {
            byte[] frame = BuildFrame();
            if (frame.Length == 0)
            {
                Log.Warn(Title, "发送内容为空。");
                return;
            }

            var snapshot = new List<SessionItem>(Sessions);
            int ok = 0;
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (!snapshot[i].Session.Send(frame)) continue;
                ok++;
                CountSend(frame.Length);
            }

            LogFrame(string.Format("TX 广播 {0}/{1} 会话", ok, snapshot.Count), frame);
        }

        private void DisconnectSelected()
        {
            SessionItem item = SelectedSession;
            if (item == null) return;

            item.Session.Close();
            Log.Info(Title, "主动关闭会话：" + item.Display);
        }

        private void DisconnectAll()
        {
            var snapshot = new List<SessionItem>(Sessions);
            for (int i = 0; i < snapshot.Count; i++) snapshot[i].Session.Close();
            Log.Info(Title, "已关闭全部会话（" + snapshot.Count + " 个）。");
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            for (int i = 0; i < Sessions.Count; i++) Sessions[i].Refresh();
        }

        private SessionItem Find(TcpSession session)
        {
            for (int i = 0; i < Sessions.Count; i++)
            {
                if (ReferenceEquals(Sessions[i].Session, session)) return Sessions[i];
            }

            return null;
        }
    }
}
