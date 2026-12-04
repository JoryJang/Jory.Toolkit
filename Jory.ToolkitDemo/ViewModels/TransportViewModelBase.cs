using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Jory.Common;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.Services;

namespace Jory.ToolkitDemo.ViewModels
{
    /// <summary>
    /// 收发面板公共状态：协议选择、发送输入、计数统计、收发记录、日志与 UI 线程调度。
    /// 派生类只需实现 Start/Stop 与各自的发送入口。
    /// </summary>
    public abstract class TransportViewModelBase : PropertyChangedModel
    {
        /// <summary>单个面板保留的收发记录条数上限，超出后丢弃最早的记录。</summary>
        public const int MaxMessages = 500;

        /// <summary>相同内容在 RepeatWindowMs 内最多逐条记录这么多条，之后折叠</summary>
        private const int RepeatVisibleLimit = 5;

        /// <summary>相同内容的判定时间窗（毫秒）</summary>
        private const int RepeatWindowMs = 200;

        private readonly LogHub _log;
        private readonly ProtocolCodec _codec;
        private readonly ObservableCollection<MessageEntry> _messages = new ObservableCollection<MessageEntry>();
        private readonly object _frameLock = new object();
        private string _lastActivityText = "无";

        private string _lastFrameKey;
        private DateTime _lastFrameTimeUtc = DateTime.MinValue;
        private int _lastFrameRepeat;
        private int _foldedFrames;

        private bool _isRunning;
        private int _txCount;
        private int _rxCount;
        private long _txBytes;
        private long _rxBytes;
        private string _sendText = "HELLO";
        private bool _sendAsHex;
        private bool _echoEnabled = true;
        private bool _logRawChunks;
        private ProtocolOption _selectedProtocol;

        protected TransportViewModelBase(string title, LogHub log, ProtocolCodec codec)
        {
            if (log == null) throw new ArgumentNullException(nameof(log));
            if (codec == null) throw new ArgumentNullException(nameof(codec));

            Title = title;
            _log = log;
            _codec = codec;

            Protocols = BuildProtocols();
            _selectedProtocol = Protocols[1];
            Messages = new ReadOnlyObservableCollection<MessageEntry>(_messages);

            StartCommand = new RelayCommand(Start, () => !IsRunning);
            StopCommand = new RelayCommand(Stop, () => IsRunning);
            ResetStatisticsCommand = new RelayCommand(ResetStatistics);
            ClearMessagesCommand = new RelayCommand(ClearMessages);
        }

        public string Title { get; }

        public IList<ProtocolOption> Protocols { get; }

        public ProtocolOption SelectedProtocol
        {
            get { return _selectedProtocol; }
            set
            {
                if (!SetProperty(ref _selectedProtocol, value)) return;

                if (IsRunning)
                {
                    _log.Warn(Title, "分包方式已切换，停止后重新启动才会生效。");
                }
            }
        }

        public ProtocolMode CurrentMode
        {
            get { return _selectedProtocol == null ? ProtocolMode.Line : _selectedProtocol.Mode; }
        }

        public bool IsRunning
        {
            get { return _isRunning; }
            protected set
            {
                if (!SetProperty(ref _isRunning, value)) return;
                RelayCommand.Touch();
            }
        }

        public string SendText
        {
            get { return _sendText; }
            set { SetProperty(ref _sendText, value); }
        }

        public bool SendAsHex
        {
            get { return _sendAsHex; }
            set { SetProperty(ref _sendAsHex, value); }
        }

        public bool EchoEnabled
        {
            get { return _echoEnabled; }
            set { SetProperty(ref _echoEnabled, value); }
        }

        public bool LogRawChunks
        {
            get { return _logRawChunks; }
            set { SetProperty(ref _logRawChunks, value); }
        }

        public int TxCount
        {
            get { return _txCount; }
        }

        public int RxCount
        {
            get { return _rxCount; }
        }

        public long TxBytes
        {
            get { return _txBytes; }
        }

        public long RxBytes
        {
            get { return _rxBytes; }
        }

        public string StatisticsText
        {
            get
            {
                return string.Format("发送 {0} 帧 / {1} 字节 · 接收 {2} 帧 / {3} 字节",
                    _txCount, _txBytes, _rxCount, _rxBytes);
            }
        }

        /// <summary>当前面板的收发记录（只读视图，供界面列表绑定）。</summary>
        public ReadOnlyObservableCollection<MessageEntry> Messages { get; }

        /// <summary>收发记录条数，供空状态提示使用。</summary>
        public int MessageCount
        {
            get { return _messages.Count; }
        }

        /// <summary>收发记录概况：条数与最近一次收发时间。</summary>
        public string MessageSummary
        {
            get { return string.Format("共 {0} 条 · 最近 {1}", _messages.Count, _lastActivityText); }
        }

        public ICommand StartCommand { get; }

        public ICommand StopCommand { get; }

        public ICommand ResetStatisticsCommand { get; }

        /// <summary>清空当前面板的收发记录（不影响运行日志与文件日志）。</summary>
        public ICommand ClearMessagesCommand { get; }

        protected LogHub Log
        {
            get { return _log; }
        }

        protected ProtocolCodec Codec
        {
            get { return _codec; }
        }

        public abstract void Start();

        public abstract void Stop();

        /// <summary>按当前协议封装发送内容；空内容返回长度 0 的数组。</summary>
        protected byte[] BuildFrame()
        {
            byte[] payload = ProtocolCodec.ParseInput(SendText, SendAsHex);
            if (payload.Length == 0) return payload;
            return _codec.Encode(CurrentMode, payload);
        }

        protected void CountSend(int bytes)
        {
            CountSend(1, bytes);
        }

        /// <summary>批量发送时一次累加多帧，避免逐帧触发属性通知。</summary>
        protected void CountSend(int frames, long bytes)
        {
            _txCount += frames;
            _txBytes += bytes;
            OnPropertyChanged("TxCount");
            OnPropertyChanged("TxBytes");
            OnPropertyChanged("StatisticsText");
        }

        protected void CountReceive(int bytes)
        {
            _rxCount++;
            _rxBytes += bytes;
            OnPropertyChanged("RxCount");
            OnPropertyChanged("RxBytes");
            OnPropertyChanged("StatisticsText");
        }

        /// <summary>
        /// 同时写入运行日志与当前面板的收发记录。
        /// 日志与记录复用同一份格式化结果，避免每帧重复生成 HEX 文本；
        /// 同时对“短时间内反复出现的相同内容”做折叠，防止自激循环把日志刷爆。
        /// </summary>
        /// <param name="direction">方向标记，TX 开头视为发送（如 TX、TX(ECHO)、RX(RAW)）</param>
        /// <param name="payload">负载字节</param>
        /// <param name="peer">对端端点或会话标识，可为 null</param>
        protected void LogFrame(string direction, byte[] payload, string peer)
        {
            bool isSend = direction != null && direction.StartsWith("TX", StringComparison.Ordinal);
            string peerText = string.IsNullOrEmpty(peer) ? "-" : peer;
            string key = BuildFrameKey(peerText, payload);

            int folded = 0;
            bool suppress;
            bool announceFold = false;

            lock (_frameLock)
            {
                DateTime now = DateTime.UtcNow;
                bool repeated = key == _lastFrameKey
                    && (now - _lastFrameTimeUtc).TotalMilliseconds <= RepeatWindowMs;

                if (repeated)
                {
                    _lastFrameRepeat++;
                    suppress = _lastFrameRepeat > RepeatVisibleLimit;
                    if (suppress)
                    {
                        _foldedFrames++;
                        announceFold = _lastFrameRepeat == RepeatVisibleLimit + 1;
                    }
                }
                else
                {
                    folded = _foldedFrames;
                    _foldedFrames = 0;
                    _lastFrameKey = key;
                    _lastFrameRepeat = 1;
                    suppress = false;
                }

                _lastFrameTimeUtc = now;
            }

            if (folded > 0)
            {
                _log.Warn(Title, string.Format("上一段相同内容共折叠 {0} 条记录（收发统计不受影响）。", folded));
            }

            if (announceFold)
            {
                _log.Warn(Title, string.Format(
                    "检测到相同内容连续重复（{0}），后续相同帧只在统计中计数，不再逐条写日志与收发记录。", peerText));
            }

            if (suppress) return;

            var entry = new MessageEntry(DateTime.Now, direction, peerText, payload);
            string detail = entry.Length == 0
                ? "<空>"
                : string.Format("{0} 字节 [{1}] \"{2}\"", entry.Length, entry.Hex, entry.Preview);

            _log.Info(Title, string.Format("{0} {1} {2} {3}", direction, isSend ? "→" : "←", peerText, detail));

            Post(() => PushMessage(entry));
        }

        /// <summary>相同内容判定键：对端 + 长度 + 负载哈希（与方向无关，RX/回显交替也能识别）。</summary>
        private static string BuildFrameKey(string peer, byte[] payload)
        {
            int length = payload == null ? 0 : payload.Length;
            int hash = 0;

            unchecked
            {
                hash = (int)2166136261;
                for (int i = 0; i < length; i++) hash = (hash ^ payload[i]) * 16777619;
            }

            return peer + "|" + length + "|" + hash;
        }

        /// <summary>追加一条收发记录并维护条数上限；必须在 UI 线程调用。</summary>
        private void PushMessage(MessageEntry entry)
        {
            _messages.Add(entry);
            while (_messages.Count > MaxMessages) _messages.RemoveAt(0);

            _lastActivityText = entry.TimeText;
            OnPropertyChanged("MessageCount");
            OnPropertyChanged("MessageSummary");
        }

        private void ClearMessages()
        {
            _messages.Clear();
            _lastActivityText = "无";
            OnPropertyChanged("MessageCount");
            OnPropertyChanged("MessageSummary");
        }

        protected void ResetStatistics()
        {
            _txCount = 0;
            _rxCount = 0;
            _txBytes = 0;
            _rxBytes = 0;
            OnPropertyChanged("TxCount");
            OnPropertyChanged("RxCount");
            OnPropertyChanged("TxBytes");
            OnPropertyChanged("RxBytes");
            OnPropertyChanged("StatisticsText");
        }

        /// <summary>把操作调度到 UI 线程；无 Application（如单元测试）时直接执行。</summary>
        protected static void Post(Action action)
        {
            if (action == null) return;

            if (Application.Current == null)
            {
                action();
                return;
            }

            Functions.InvokeAsyncOnUiThread(action);
        }

        private static IList<ProtocolOption> BuildProtocols()
        {
            var list = new List<ProtocolOption>();
            foreach (ProtocolMode mode in Enum.GetValues(typeof(ProtocolMode)))
            {
                list.Add(new ProtocolOption(mode, mode.GetDescription()));
            }

            return list;
        }
    }
}
