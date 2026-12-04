using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Jory.Common;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.Services;

namespace Jory.CommonDemo.ViewModels
{
    /// <summary>
    /// 收发面板公共状态：协议选择、发送输入、计数统计、日志与 UI 线程调度。
    /// 派生类只需实现 Start/Stop 与各自的发送入口。
    /// </summary>
    public abstract class TransportViewModelBase : PropertyChangedModel
    {
        private readonly LogHub _log;
        private readonly ProtocolCodec _codec;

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

            StartCommand = new RelayCommand(Start, () => !IsRunning);
            StopCommand = new RelayCommand(Stop, () => IsRunning);
            ResetStatisticsCommand = new RelayCommand(ResetStatistics);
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

        public ICommand StartCommand { get; }

        public ICommand StopCommand { get; }

        public ICommand ResetStatisticsCommand { get; }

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

        protected void LogFrame(string direction, byte[] payload)
        {
            _log.Info(Title, direction + " " + ProtocolCodec.Describe(payload));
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
