using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows.Input;
using System.Windows.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.Services;
using Jory.Communication;
using Jory.Communication.Serial;

// System.Diagnostics 也有同名类型，这里明确指向通信库的接收事件参数
using DataReceivedEventArgs = Jory.Communication.DataReceivedEventArgs;

namespace Jory.ToolkitDemo.ViewModels
{
    /// <summary>
    /// 串口面板：端口枚举、连接参数、按协议切帧、回显与批量吞吐。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 门面 <see cref="SerialComm"/> 只做字节流收发、不挂分包器（串口内核无 PacketReaderFactory），
    /// 因此本面板在接收回调里用 <see cref="IPacketReader"/> 自行切帧，规则与 TCP 面板共用
    /// <see cref="ProtocolCodec"/>，保证三种分包方式的收发结果可直接与 TCP 面板互测。
    /// </para>
    /// <para>
    /// 串口写为同步阻塞（受 WriteTimeout 约束），<c>SendAsync</c> 返回即代表已交给驱动，
    /// 因此本面板没有"待发送"计数，统计里的发送字节即实际写出的字节。
    /// </para>
    /// </remarks>
    public sealed class SerialPortViewModel : TransportViewModelBase
    {
        /// <summary>相同内容连续回显的次数上限，超过后判定为自激并停止回显</summary>
        private const int EchoRepeatLimit = 20;

        /// <summary>回显自激告警的最小间隔，避免告警本身刷屏</summary>
        private static readonly TimeSpan EchoWarnInterval = TimeSpan.FromSeconds(2);

        private readonly DispatcherTimer _refreshTimer;

        /// <summary>当前串口门面，未打开时为 null</summary>
        private SerialComm _comm;

        /// <summary>当前分包器；Raw 模式或未打开时为 null</summary>
        private IPacketReader _reader;

        private string _portName = string.Empty;
        private int _baudRate = 115200;
        private int _dataBits = 8;
        private int _readTimeout = 500;
        private int _writeTimeout = 3000;
        private bool _dtrEnable;
        private bool _rtsEnable;
        private int _batchCount = 20;

        private bool _isOpen;
        private string _portStateText = "未打开";
        private string _parameterText = "-";

        private EnumOption<Parity> _selectedParity;
        private EnumOption<StopBits> _selectedStopBits;
        private EnumOption<Handshake> _selectedHandshake;

        private string _lastEchoKey;
        private int _echoRepeat;
        private DateTime _lastEchoWarnUtc = DateTime.MinValue;

        public SerialPortViewModel(LogHub log, ProtocolCodec codec)
            : base("串口", log, codec)
        {
            PortNames = new ObservableCollection<string>();

            ParityOptions = BuildParityOptions();
            StopBitsOptions = BuildStopBitsOptions();
            HandshakeOptions = BuildHandshakeOptions();
            _selectedParity = ParityOptions[0];
            _selectedStopBits = StopBitsOptions[0];
            _selectedHandshake = HandshakeOptions[0];

            RefreshPortsCommand = new RelayCommand(RefreshPorts);
            SendCommand = new RelayCommand(Send, () => IsOpen);
            SendBatchCommand = new RelayCommand(SendBatch, () => IsOpen);
            DiscardBuffersCommand = new RelayCommand(DiscardBuffers, () => IsOpen);

            // 串口短接 TX/RX 时回显会自激，默认关闭，需要时手动勾选
            EchoEnabled = false;

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _refreshTimer.Tick += OnRefreshTick;

            RefreshPorts();
        }

        /// <summary>本机可用串口名（COM1、COM3…），供下拉框绑定</summary>
        public ObservableCollection<string> PortNames { get; }

        public IList<EnumOption<Parity>> ParityOptions { get; }

        public IList<EnumOption<StopBits>> StopBitsOptions { get; }

        public IList<EnumOption<Handshake>> HandshakeOptions { get; }

        public string PortName
        {
            get { return _portName; }
            set { SetProperty(ref _portName, value); }
        }

        public int BaudRate
        {
            get { return _baudRate; }
            set { SetProperty(ref _baudRate, value); }
        }

        public int DataBits
        {
            get { return _dataBits; }
            set { SetProperty(ref _dataBits, value); }
        }

        public int ReadTimeout
        {
            get { return _readTimeout; }
            set { SetProperty(ref _readTimeout, value); }
        }

        public int WriteTimeout
        {
            get { return _writeTimeout; }
            set { SetProperty(ref _writeTimeout, value); }
        }

        public bool DtrEnable
        {
            get { return _dtrEnable; }
            set { SetProperty(ref _dtrEnable, value); }
        }

        public bool RtsEnable
        {
            get { return _rtsEnable; }
            set { SetProperty(ref _rtsEnable, value); }
        }

        public int BatchCount
        {
            get { return _batchCount; }
            set { SetProperty(ref _batchCount, value); }
        }

        public EnumOption<Parity> SelectedParity
        {
            get { return _selectedParity; }
            set { SetProperty(ref _selectedParity, value); }
        }

        public EnumOption<StopBits> SelectedStopBits
        {
            get { return _selectedStopBits; }
            set { SetProperty(ref _selectedStopBits, value); }
        }

        public EnumOption<Handshake> SelectedHandshake
        {
            get { return _selectedHandshake; }
            set { SetProperty(ref _selectedHandshake, value); }
        }

        public bool IsOpen
        {
            get { return _isOpen; }
            private set
            {
                if (!SetProperty(ref _isOpen, value)) return;
                RelayCommand.Touch();
            }
        }

        /// <summary>端口状态文案（未打开 / 已打开 / 打开失败 / 已关闭）</summary>
        public string PortStateText
        {
            get { return _portStateText; }
            private set { SetProperty(ref _portStateText, value); }
        }

        /// <summary>当前生效的串口参数摘要，如 "COM3 115200 8N1 无流控"</summary>
        public string ParameterText
        {
            get { return _parameterText; }
            private set { SetProperty(ref _parameterText, value); }
        }

        public ICommand RefreshPortsCommand { get; }

        public ICommand SendCommand { get; }

        public ICommand SendBatchCommand { get; }

        public ICommand DiscardBuffersCommand { get; }

        public override void Start()
        {
            if (IsRunning) return;

            if (string.IsNullOrWhiteSpace(PortName))
            {
                Log.Warn(Title, "请先选择串口（未检测到端口时点击“刷新”）。");
                return;
            }

            if (BaudRate <= 0)
            {
                Log.Warn(Title, "波特率必须大于 0：" + BaudRate);
                return;
            }

            if (DataBits < 5 || DataBits > 8)
            {
                Log.Warn(Title, "数据位必须在 5 到 8 之间：" + DataBits);
                return;
            }

            SerialPortSettings settings = new SerialPortSettings
            {
                BaudRate = BaudRate,
                DataBits = DataBits,
                Parity = SelectedParity == null ? Parity.None : SelectedParity.Value,
                StopBits = SelectedStopBits == null ? StopBits.One : SelectedStopBits.Value,
                Handshake = SelectedHandshake == null ? Handshake.None : SelectedHandshake.Value,
                DtrEnable = DtrEnable,
                RtsEnable = RtsEnable,
                ReadTimeout = Math.Max(1, ReadTimeout),
                WriteTimeout = Math.Max(1, WriteTimeout)
            };

            var comm = new SerialComm(PortName, settings);
            comm.DataReceived += OnDataReceived;
            comm.StateChanged += OnStateChanged;
            comm.ErrorOccurred += OnCommError;

            try
            {
                comm.OpenAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                comm.DataReceived -= OnDataReceived;
                comm.StateChanged -= OnStateChanged;
                comm.ErrorOccurred -= OnCommError;
                comm.Dispose();

                IsOpen = false;
                PortStateText = "打开失败";
                Log.Error(Title, string.Format("打开 {0} 失败（端口不存在、被占用或参数不支持）", PortName), ex);
                return;
            }

            _comm = comm;
            _reader = CurrentMode == ProtocolMode.Raw ? null : Codec.CreatePacketReader(CurrentMode);

            IsRunning = true;
            IsOpen = true;
            PortStateText = "已打开";
            ParameterText = DescribeSettings(PortName, settings);
            _refreshTimer.Start();

            Log.Info(Title, string.Format("已打开 {0}（{1}，分包={2}）",
                PortName, ParameterText, CurrentMode.GetDescription()));
        }

        public override void Stop()
        {
            SerialComm comm = _comm;
            IPacketReader reader = _reader;
            _comm = null;
            _reader = null;

            _refreshTimer.Stop();

            // 先退订再关闭：避免关闭过程中 StateChanged 回调又改一次界面状态
            if (comm != null)
            {
                comm.DataReceived -= OnDataReceived;
                comm.StateChanged -= OnStateChanged;
                comm.ErrorOccurred -= OnCommError;

                try
                {
                    comm.CloseAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log.Warn(Title, "关闭串口异常：" + ex.Message);
                }

                comm.Dispose();
            }

            if (reader != null) reader.Dispose();

            IsRunning = false;
            IsOpen = false;
            PortStateText = "未打开";

            Log.Info(Title, "串口已关闭。");
        }

        /// <summary>重新枚举本机串口；当前端口仍存在时保持不变。</summary>
        public void RefreshPorts()
        {
            string[] names;
            try
            {
                names = SerialPort.GetPortNames();
            }
            catch (Exception ex)
            {
                Log.Error(Title, "枚举串口失败", ex);
                return;
            }

            Array.Sort(names, ComparePortName);

            string current = PortName;
            PortNames.Clear();
            for (int i = 0; i < names.Length; i++) PortNames.Add(names[i]);

            if (PortNames.Count == 0)
            {
                PortName = string.Empty;
                Log.Warn(Title, "未检测到任何串口，请确认设备已连接并安装驱动。");
                return;
            }

            if (string.IsNullOrEmpty(current) || !PortNames.Contains(current)) PortName = PortNames[0];

            Log.Info(Title, string.Format("检测到 {0} 个串口：{1}", PortNames.Count, string.Join("、", PortNames)));
        }

        /// <summary>清空驱动层收发缓冲与半包缓存，常用于丢弃设备上电残留数据。</summary>
        public void DiscardBuffers()
        {
            SerialComm comm = _comm;
            if (comm == null || !comm.IsOpen)
            {
                Log.Warn(Title, "串口尚未打开，无法清空缓冲。");
                return;
            }

            comm.DiscardBuffers();

            IPacketReader reader = _reader;
            if (reader != null) reader.Reset();

            Log.Info(Title, "已清空串口收发缓冲与半包缓存。");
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
                LogFrame("TX", frame, PortName);
            }
            else
            {
                Log.Warn(Title, "发送失败：" + reason);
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
            if (accepted > 0) LogFrame("TX(批量)", frame, string.Format("{0} 帧 → {1}", accepted, PortName));

            double perFrame = accepted == 0 ? 0 : totalMs / accepted;
            double throughput = totalMs <= 0 ? 0 : accepted * 1000.0 / totalMs;

            Log.Info(Title, string.Format("批量写出 {0}/{1} 帧，耗时 {2:F3} ms，平均 {3:F4} ms/帧，理论吞吐 {4:F0} 帧/秒",
                accepted, count, totalMs, perFrame, throughput));

            if (accepted < count && lastReason != null) Log.Warn(Title, "部分帧未写出：" + lastReason);
        }

        /// <summary>把整帧交给门面写出；串口写为同步阻塞，返回 false 时通过 reason 说明原因。</summary>
        private bool TrySend(byte[] frame, out string reason)
        {
            reason = null;

            SerialComm comm = _comm;
            if (comm == null || !comm.IsOpen)
            {
                reason = "串口未打开，请先点击“打开”。";
                return false;
            }

            try
            {
                comm.SendAsync(frame).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 接收回调（串口 IO 线程）：按当前分包方式切帧，逐包写记录；
        /// 分包器缓存半包时只累加字节统计，不产生记录。
        /// </summary>
        private void OnDataReceived(object sender, DataReceivedEventArgs e)
        {
            byte[] data = e.Data;
            if (data == null || data.Length == 0) return;

            IPacketReader reader = _reader;
            if (reader == null)
            {
                // Raw：一次回调即一块，记录与否由“记录原始块”决定
                CountReceive(data.Length);
                if (LogRawChunks) LogFrame("RX(RAW)", data, PortName);
                EchoIfNeeded(data);
                return;
            }

            IList<byte[]> packets;
            try
            {
                packets = reader.TryReadPackets(data, 0, data.Length);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "分包失败", ex);
                return;
            }

            if (packets == null || packets.Count == 0)
            {
                CountReceive(data.Length);
                if (LogRawChunks) LogFrame("RX(RAW)", data, PortName);
                return;
            }

            for (int i = 0; i < packets.Count; i++)
            {
                byte[] packet = packets[i];
                CountReceive(packet.Length);
                LogFrame("RX", packet, PortName);

                // 回显按"重新封帧"写出，保证对端按同一协议能解出完整包
                EchoIfNeeded(Codec.Encode(CurrentMode, packet));
            }
        }

        /// <summary>
        /// 立即回显：把收到的内容原样写回串口。
        /// 串口短接 TX/RX 时回显会形成自激，这里对"连续相同内容"计数，超限后停止回显并告警。
        /// </summary>
        private void EchoIfNeeded(byte[] frame)
        {
            if (!EchoEnabled || frame == null || frame.Length == 0) return;

            SerialComm comm = _comm;
            if (comm == null || !comm.IsOpen) return;

            string key = BuildKey(frame);
            if (key == _lastEchoKey)
            {
                _echoRepeat++;
            }
            else
            {
                _lastEchoKey = key;
                _echoRepeat = 1;
            }

            if (_echoRepeat > EchoRepeatLimit)
            {
                DateTime now = DateTime.UtcNow;
                if (now - _lastEchoWarnUtc >= EchoWarnInterval)
                {
                    _lastEchoWarnUtc = now;
                    Log.Warn(Title, string.Format(
                        "相同内容已连续回显超过 {0} 次，疑似 TX/RX 短接形成自激循环，已暂停回显；请取消勾选“立即回显”。",
                        EchoRepeatLimit));
                }

                return;
            }

            try
            {
                comm.SendAsync(frame).GetAwaiter().GetResult();
                CountSend(frame.Length);
                LogFrame("TX(ECHO)", frame, PortName);
            }
            catch (Exception ex)
            {
                Log.Error(Title, "回显失败", ex);
            }
        }

        private void OnStateChanged(object sender, CommState state)
        {
            if (!ReferenceEquals(sender, _comm)) return;
            if (state != CommState.Closed && state != CommState.Faulted) return;

            bool faulted = state == CommState.Faulted;
            Post(() =>
            {
                IsRunning = false;
                IsOpen = false;
                PortStateText = faulted ? "已故障" : "已关闭";
            });

            Log.Warn(Title, faulted
                ? "串口进入故障状态（设备可能被拔出或驱动异常）。"
                : "串口已被关闭（设备可能被拔出）。");
        }

        private void OnCommError(object sender, CommErrorEventArgs e)
        {
            Log.Error(Title, "串口异常", e.Error);
        }

        private void OnRefreshTick(object sender, EventArgs e)
        {
            SerialComm comm = _comm;
            if (comm == null) return;

            bool open = comm.IsOpen;
            if (open == IsOpen) return;

            IsOpen = open;
            PortStateText = open ? "已打开" : "已关闭";
        }

        /// <summary>串口参数摘要，如 "COM3 115200 8N1 无流控"。</summary>
        private static string DescribeSettings(string portName, SerialPortSettings settings)
        {
            string parity;
            switch (settings.Parity)
            {
                case Parity.Odd: parity = "O"; break;
                case Parity.Even: parity = "E"; break;
                case Parity.Mark: parity = "M"; break;
                case Parity.Space: parity = "S"; break;
                default: parity = "N"; break;
            }

            string stop;
            switch (settings.StopBits)
            {
                case StopBits.OnePointFive: stop = "1.5"; break;
                case StopBits.Two: stop = "2"; break;
                default: stop = "1"; break;
            }

            string flow;
            switch (settings.Handshake)
            {
                case Handshake.XOnXOff: flow = "软件流控"; break;
                case Handshake.RequestToSend: flow = "硬件流控"; break;
                case Handshake.RequestToSendXOnXOff: flow = "混合流控"; break;
                default: flow = "无流控"; break;
            }

            return string.Format("{0} {1} {2}{3}{4} {5}",
                portName, settings.BaudRate, settings.DataBits, parity, stop, flow);
        }

        /// <summary>相同内容判定键：长度 + 负载哈希（与方向无关，回显交替也能识别）。</summary>
        private static string BuildKey(byte[] payload)
        {
            int hash = 0;
            unchecked
            {
                hash = (int)2166136261;
                for (int i = 0; i < payload.Length; i++) hash = (hash ^ payload[i]) * 16777619;
            }

            return payload.Length + "|" + hash;
        }

        /// <summary>按端口号排序，让 COM10 排在 COM9 之后。</summary>
        private static int ComparePortName(string left, string right)
        {
            int leftNumber = ParsePortNumber(left);
            int rightNumber = ParsePortNumber(right);

            if (leftNumber >= 0 && rightNumber >= 0) return leftNumber.CompareTo(rightNumber);
            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        }

        private static int ParsePortNumber(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            if (!name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)) return -1;

            int number;
            return int.TryParse(name.Substring(3), out number) ? number : -1;
        }

        private static IList<EnumOption<Parity>> BuildParityOptions()
        {
            return new List<EnumOption<Parity>>
            {
                new EnumOption<Parity>(Parity.None, "无校验"),
                new EnumOption<Parity>(Parity.Odd, "奇校验"),
                new EnumOption<Parity>(Parity.Even, "偶校验"),
                new EnumOption<Parity>(Parity.Mark, "标记"),
                new EnumOption<Parity>(Parity.Space, "空格")
            };
        }

        private static IList<EnumOption<StopBits>> BuildStopBitsOptions()
        {
            return new List<EnumOption<StopBits>>
            {
                new EnumOption<StopBits>(StopBits.One, "1 位"),
                new EnumOption<StopBits>(StopBits.OnePointFive, "1.5 位"),
                new EnumOption<StopBits>(StopBits.Two, "2 位")
            };
        }

        private static IList<EnumOption<Handshake>> BuildHandshakeOptions()
        {
            return new List<EnumOption<Handshake>>
            {
                new EnumOption<Handshake>(Handshake.None, "无流控"),
                new EnumOption<Handshake>(Handshake.XOnXOff, "软件（XON/XOFF）"),
                new EnumOption<Handshake>(Handshake.RequestToSend, "硬件（RTS/CTS）"),
                new EnumOption<Handshake>(Handshake.RequestToSendXOnXOff, "混合")
            };
        }
    }
}
