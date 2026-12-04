using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.Services;
using Jory.Communication;
using Jory.Communication.Sockets;

namespace Jory.ToolkitDemo.ViewModels
{
    /// <summary>服务端会话列表项：包装统一契约视图 <see cref="TcpSessionComm"/>，定时刷新活跃时间。</summary>
    public sealed class SessionItem : PropertyChangedModel
    {
        public SessionItem(TcpSessionComm session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            Comm = session;
        }

        /// <summary>会话的统一契约视图：收发与关闭都走 <see cref="IStreamConnection"/></summary>
        public TcpSessionComm Comm { get; }

        /// <summary>底层内核会话，仅用于展示活跃时间等诊断信息</summary>
        public TcpSession Session
        {
            get { return Comm.Session; }
        }

        public string Display
        {
            get
            {
                string id = Comm.SessionId.ToString("N").Substring(0, 8);
                string remote = Comm.RemoteEndPoint == null ? "-" : Comm.RemoteEndPoint.ToString();
                return string.Format("{0}  [{1}]", remote, id);
            }
        }

        public string LastActiveText
        {
            get { return Session.LastActiveTime.ToLocalTime().ToString("HH:mm:ss.fff"); }
        }

        /// <summary>对端端点文本，用于收发记录的对端列</summary>
        public string PeerText
        {
            get { return Comm.RemoteEndPoint == null ? "-" : Comm.RemoteEndPoint.ToString(); }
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
    /// <remarks>
    /// 重构后监听器不再继承"单一对端发送"语义：<see cref="TcpServerComm"/> 只实现 <see cref="IListener{TSession}"/>，
    /// 单播交给会话视图 <see cref="TcpSessionComm"/>，群发走 <see cref="TcpServerComm.Broadcast"/>。
    /// </remarks>
    public sealed class TcpServerViewModel : TransportViewModelBase
    {
        private readonly DispatcherTimer _refreshTimer;

        private TcpServerComm _server;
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
            if (!Functions.IsIPv4Address(BindAddress) || !IPAddress.TryParse(BindAddress, out address))
            {
                Log.Warn(Title, "监听地址不是合法 IPv4 地址：" + BindAddress);
                return;
            }

            if (Port < 0 || Port > 65535)
            {
                Log.Warn(Title, "端口超出范围：" + Port);
                return;
            }

            var server = new TcpServerComm(new IPEndPoint(address, Port))
            {
                Backlog = Math.Max(1, Backlog),
                ReceiveBufferSize = Math.Max(1024, ReceiveBufferSize),
                NoDelay = NoDelay
            };

            ProtocolMode mode = CurrentMode;
            if (mode != ProtocolMode.Raw) server.PacketReaderFactory = () => Codec.CreatePacketReader(mode);

            server.SessionAccepted += OnSessionAccepted;
            server.AcceptFailed += OnAcceptFailed;
            server.ErrorOccurred += OnServerError;

            try
            {
                server.OpenAsync().GetAwaiter().GetResult();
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
            TcpServerComm server = _server;
            _server = null;

            _refreshTimer.Stop();
            IsRunning = false;

            if (server != null)
            {
                server.SessionAccepted -= OnSessionAccepted;
                server.AcceptFailed -= OnAcceptFailed;
                server.ErrorOccurred -= OnServerError;

                // Dispose 内部会停止监听、关闭并释放全部会话视图
                server.Dispose();
            }

            Sessions.Clear();
            SelectedSession = null;
            ListenInfo = "未监听";
            OnPropertyChanged("SessionCount");

            Log.Info(Title, "已停止监听并关闭全部会话。");
        }

        private void OnSessionAccepted(object sender, TcpSessionComm session)
        {
            session.PacketsReceived += OnSessionPackets;
            session.DataReceived += OnSessionData;
            session.StateChanged += OnSessionStateChanged;
            session.ErrorOccurred += OnSessionError;

            var item = new SessionItem(session);
            Post(() =>
            {
                Sessions.Add(item);
                if (SelectedSession == null) SelectedSession = item;
                OnPropertyChanged("SessionCount");
            });

            Log.Info(Title, "接受连接：" + item.Display);
        }

        private void OnSessionStateChanged(object sender, CommState state)
        {
            if (state != CommState.Closed) return;

            var session = sender as TcpSessionComm;
            if (session == null) return;

            Detach(session);

            if (!IsRunning) return;

            Post(() => RemoveItem(session));
            Log.Info(Title, "会话已关闭：" + (session.RemoteEndPoint == null ? "-" : session.RemoteEndPoint.ToString()));
        }

        private void OnSessionError(object sender, CommErrorEventArgs e)
        {
            var session = sender as TcpSessionComm;
            string remote = session == null || session.RemoteEndPoint == null ? "-" : session.RemoteEndPoint.ToString();
            Log.Error(Title, "会话异常 " + remote, e.Error);
        }

        private void OnSessionPackets(object sender, SessionPacketsEventArgs e)
        {
            var session = sender as TcpSessionComm;
            if (session == null) return;

            string peer = PeerOf(session);

            for (int i = 0; i < e.Packets.Count; i++)
            {
                byte[] packet = e.Packets[i];
                CountReceive(packet.Length);
                LogFrame("RX", packet, peer);

                if (!EchoEnabled) continue;

                byte[] frame = Codec.Encode(CurrentMode, packet);
                string reason;
                if (TrySend(session, frame, out reason))
                {
                    CountSend(frame.Length);
                    LogFrame("TX(ECHO)", packet, peer);
                }
                else
                {
                    Log.Warn(Title, "回显被丢弃：" + reason);
                }
            }
        }

        private void OnSessionData(object sender, DataReceivedEventArgs e)
        {
            var session = sender as TcpSessionComm;
            if (session == null || CurrentMode != ProtocolMode.Raw) return;

            string peer = PeerOf(session);

            CountReceive(e.Data.Length);
            if (LogRawChunks) LogFrame("RX(RAW)", e.Data, peer);

            if (!EchoEnabled) return;

            string reason;
            if (TrySend(session, e.Data, out reason))
            {
                CountSend(e.Data.Length);
                LogFrame("TX(ECHO)", e.Data, peer);
            }
            else
            {
                Log.Warn(Title, "回显被丢弃：" + reason);
            }
        }

        private void OnAcceptFailed(object sender, SocketError error)
        {
            Log.Warn(Title, "接受连接失败：" + error);
        }

        private void OnServerError(object sender, CommErrorEventArgs e)
        {
            Log.Error(Title, "服务端异常", e.Error);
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

            string reason;
            if (TrySend(item.Comm, frame, out reason))
            {
                CountSend(frame.Length);
                LogFrame("TX", frame, item.PeerText);
            }
            else
            {
                Log.Warn(Title, "发送被丢弃：" + reason);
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

            TcpServerComm server = _server;
            if (server == null || !server.IsOpen)
            {
                Log.Warn(Title, "服务端尚未监听，无法广播。");
                return;
            }

            try
            {
                int ok = server.Broadcast(frame);
                CountSend(ok, (long)frame.Length * ok);
                LogFrame("TX(广播)", frame, string.Format("{0}/{1} 会话", ok, Sessions.Count));
            }
            catch (Exception ex)
            {
                Log.Error(Title, "广播失败", ex);
            }
        }

        private void DisconnectSelected()
        {
            SessionItem item = SelectedSession;
            if (item == null) return;

            CloseQuietly(item.Comm);
            Log.Info(Title, "主动关闭会话：" + item.Display);
        }

        private void DisconnectAll()
        {
            var snapshot = new List<SessionItem>(Sessions);
            for (int i = 0; i < snapshot.Count; i++) CloseQuietly(snapshot[i].Comm);
            Log.Info(Title, "已关闭全部会话（" + snapshot.Count + " 个）。");
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            for (int i = 0; i < Sessions.Count; i++) Sessions[i].Refresh();
        }

        /// <summary>取会话对端端点文本，用于收发记录的对端列。</summary>
        private static string PeerOf(TcpSessionComm session)
        {
            if (session == null || session.RemoteEndPoint == null) return "-";
            return session.RemoteEndPoint.ToString();
        }

        /// <summary>向会话视图入队一帧；返回 false 时通过 reason 说明原因。</summary>
        private static bool TrySend(TcpSessionComm session, byte[] frame, out string reason)
        {
            reason = null;

            if (session == null || !session.IsOpen)
            {
                reason = "会话已关闭。";
                return false;
            }

            try
            {
                session.SendAsync(frame).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        private static void CloseQuietly(TcpSessionComm session)
        {
            try
            {
                session.CloseAsync().GetAwaiter().GetResult();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// 退订会话视图事件。
        /// 不在此处释放视图：状态变化可能正发生在 <c>CloseAsync</c> 内部（持有生命周期锁），
        /// 再次进入 Dispose→CloseAsync 会自锁；视图由服务端持有，退订后即可被回收。
        /// </summary>
        private void Detach(TcpSessionComm session)
        {
            session.PacketsReceived -= OnSessionPackets;
            session.DataReceived -= OnSessionData;
            session.StateChanged -= OnSessionStateChanged;
            session.ErrorOccurred -= OnSessionError;
        }

        private void RemoveItem(TcpSessionComm session)
        {
            SessionItem item = Find(session);
            if (item == null) return;

            Sessions.Remove(item);
            if (ReferenceEquals(SelectedSession, item)) SelectedSession = Sessions.Count > 0 ? Sessions[0] : null;
            OnPropertyChanged("SessionCount");
        }

        private SessionItem Find(TcpSessionComm session)
        {
            for (int i = 0; i < Sessions.Count; i++)
            {
                if (ReferenceEquals(Sessions[i].Comm, session)) return Sessions[i];
            }

            return null;
        }
    }
}
