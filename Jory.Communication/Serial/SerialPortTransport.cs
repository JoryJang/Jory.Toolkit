using System;
using System.IO.Ports;
using System.Threading;
using Jory.Communication.Logging;

namespace Jory.Communication.Serial
{
    /// <summary>
    /// 串口收发封装：打开/关闭、原始字节写、按事件推送接收数据。
    /// 接收回调在 SerialPort 的 IO 线程上触发，订阅者应避免长时间阻塞。
    /// </summary>
    public sealed class SerialPortTransport : IDisposable
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(SerialPortTransport));

        /// <summary>底层串口实例，生命周期与当前对象一致，仅用于切换配置不重新创建</summary>
        private readonly SerialPort _port;

        /// <summary>保护 _port 全部状态访问的同步对象，串口 API 与关闭操作不可并发</summary>
        private readonly object _sync = new object();

        /// <summary>释放标记，0 为可用、1 为已释放；置位后所有公开操作直接返回失败</summary>
        private int _disposed;

        /// <summary>创建实例并订阅底层事件；订阅只在构造时进行一次，避免重复打开导致同一数据多次回调</summary>
        public SerialPortTransport()
        {
            _port = new SerialPort();
            // 构造函数内只订阅一次，避免反复打开导致同一数据触发多次
            _port.DataReceived += OnPortDataReceived;
            _port.ErrorReceived += OnPortErrorReceived;
        }

        /// <summary>当前连接参数，Open 时应用</summary>
        public SerialPortSettings Settings { get; private set; } = new SerialPortSettings();

        /// <summary>串口是否已打开</summary>
        public bool IsOpen
        {
            get
            {
                lock (_sync)
                {
                    return _port.IsOpen;
                }
            }
        }

        /// <summary>当前端口名，未设置时为空字符串</summary>
        public string PortName
        {
            get
            {
                lock (_sync)
                {
                    return _port.PortName;
                }
            }
        }

        /// <summary>接收到数据，参数为本次读取的精确字节</summary>
        public event Action<byte[]> DataReceived;

        /// <summary>串口错误或读写异常，串口可能已被系统关闭</summary>
        public event Action<Exception> Error;

        /// <summary>按端口号打开串口，等价于指定 "COM{portNumber}"</summary>
        /// <param name="portNumber">端口号，取值 1 至 256</param>
        /// <param name="settings">连接参数，为 null 时使用默认值</param>
        /// <returns>打开成功为 true；参数非法或底层异常时返回 false</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="portNumber"/> 超出 1 至 256</exception>
        public bool Open(int portNumber, SerialPortSettings settings = null)
        {
            if (portNumber < 1 || portNumber > 256) throw new ArgumentOutOfRangeException(nameof(portNumber));
            return Open("COM" + portNumber, settings);
        }

        /// <summary>按端口名打开串口，已打开时会先关闭再套用新参数</summary>
        /// <param name="portName">端口名，如 COM3</param>
        /// <param name="settings">连接参数，为 null 时使用默认值；成功后保存其副本</param>
        /// <returns>打开成功为 true；实例已释放或底层异常时返回 false</returns>
        /// <exception cref="ArgumentException"><paramref name="portName"/> 为空</exception>
        /// <exception cref="ArgumentOutOfRangeException">参数校验不通过</exception>
        public bool Open(string portName, SerialPortSettings settings = null)
        {
            if (string.IsNullOrWhiteSpace(portName)) throw new ArgumentException("串口名不能为空", nameof(portName));

            SerialPortSettings effective = settings ?? new SerialPortSettings();
            effective.Validate();

            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0) return false;

                try
                {
                    if (_port.IsOpen) CloseCore();

                    _port.PortName = portName;
                    _port.BaudRate = effective.BaudRate;
                    _port.DataBits = effective.DataBits;
                    _port.Parity = effective.Parity;
                    _port.StopBits = effective.StopBits;
                    _port.Handshake = effective.Handshake;
                    _port.ReadBufferSize = effective.ReadBufferSize;
                    _port.WriteBufferSize = effective.WriteBufferSize;
                    _port.ReadTimeout = effective.ReadTimeout;
                    _port.WriteTimeout = effective.WriteTimeout;
                    _port.DtrEnable = effective.DtrEnable;
                    _port.RtsEnable = effective.RtsEnable;

                    _port.Open();
                    Settings = effective.Clone();
                    return true;
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                    return false;
                }
            }
        }

        /// <summary>关闭串口，未打开时不执行操作；异常通过 Error 事件上报</summary>
        public void Close()
        {
            lock (_sync)
            {
                if (!_port.IsOpen) return;

                try
                {
                    CloseCore();
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                }
            }
        }

        /// <summary>写出整段字节</summary>
        /// <param name="data">待发送数据，不可为 null</param>
        /// <returns>发送成功为 true；串口未打开或写异常时返回 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        public bool Write(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Write(data, 0, data.Length);
        }

        /// <summary>写出字节段，写入为同步阻塞，受 WriteTimeout 约束</summary>
        /// <param name="data">源缓冲区</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">写入字节数</param>
        /// <returns>发送成功为 true；count 为 0、串口未打开或写异常时返回 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 或 <paramref name="count"/> 越界</exception>
        public bool Write(byte[] data, int offset, int count)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return false;

            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0 || !_port.IsOpen) return false;

                try
                {
                    _port.Write(data, offset, count);
                    return true;
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                    return false;
                }
            }
        }

        /// <summary>按 Settings.TextEncoding 编码后写出字符串</summary>
        /// <param name="text">待发送文本，不可为 null</param>
        /// <returns>发送成功为 true；文本为空或写异常时返回 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> 为 null</exception>
        public bool Write(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (text.Length == 0) return false;

            SerialPortSettings settings = Settings;
            return Write(settings.TextEncoding.GetBytes(text));
        }

        /// <summary>读取当前已缓存的全部数据，无数据时返回空数组</summary>
        /// <returns>本次读到的字节；无数据、串口未打开或读异常时为空数组</returns>
        public byte[] ReadAvailable()
        {
            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0 || !_port.IsOpen) return new byte[0];

                try
                {
                    int available = _port.BytesToRead;
                    if (available <= 0) return new byte[0];

                    byte[] buffer = new byte[available];
                    int read = _port.Read(buffer, 0, available);
                    if (read == available) return buffer;

                    byte[] result = new byte[read];
                    Buffer.BlockCopy(buffer, 0, result, 0, read);
                    return result;
                }
                catch (TimeoutException)
                {
                    return new byte[0];
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                    return new byte[0];
                }
            }
        }

        /// <summary>清空驱动层收发缓冲区，常用于建立连接后丢弃设备上电残留数据</summary>
        public void DiscardBuffers()
        {
            lock (_sync)
            {
                if (!_port.IsOpen) return;

                try
                {
                    _port.DiscardInBuffer();
                    _port.DiscardOutBuffer();
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                }
            }
        }

        /// <summary>关闭串口并释放底层资源，重复调用无副作用；关闭异常仅记录警告</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            lock (_sync)
            {
                try
                {
                    CloseCore();
                }
                catch (Exception ex)
                {
                    _log.Warn(ex, "关闭串口异常");
                }

                _port.DataReceived -= OnPortDataReceived;
                _port.ErrorReceived -= OnPortErrorReceived;
                _port.Dispose();
            }

            DataReceived = null;
            Error = null;
        }

        /// <summary>在持有 _sync 的前提下关闭串口，已关闭时直接返回</summary>
        private void CloseCore()
        {
            if (!_port.IsOpen) return;
            _port.Close();
        }

        /// <summary>
        /// 底层数据到达回调，在串口 IO 线程上同步读取全部可用字节。
        /// 读取在 _sync 内完成，保证与写入、关闭互斥；无数据或超时静默返回。
        /// </summary>
        /// <param name="sender">底层 SerialPort</param>
        /// <param name="e">事件参数，仅作回调触发信号</param>
        private void OnPortDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            byte[] data;
            lock (_sync)
            {
                if (!_port.IsOpen) return;

                try
                {
                    int available = _port.BytesToRead;
                    if (available <= 0) return;

                    byte[] buffer = new byte[available];
                    int read = _port.Read(buffer, 0, available);
                    if (read <= 0) return;

                    if (read == available)
                    {
                        data = buffer;
                    }
                    else
                    {
                        data = new byte[read];
                        Buffer.BlockCopy(buffer, 0, data, 0, read);
                    }
                }
                catch (TimeoutException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                    return;
                }
            }

            RaiseDataReceived(data);
        }

        /// <summary>底层硬件错误回调，转换为异常后经 Error 事件上报</summary>
        /// <param name="sender">底层 SerialPort</param>
        /// <param name="e">事件参数，其 EventType 写入异常消息</param>
        private void OnPortErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        {
            RaiseError(new InvalidOperationException("串口错误：" + e.EventType));
        }

        /// <summary>在锁外触发 DataReceived，订阅者抛出的异常转投 Error 事件而不影响串口 IO 线程</summary>
        /// <param name="data">本次接收的数据</param>
        private void RaiseDataReceived(byte[] data)
        {
            var handler = DataReceived;
            if (handler == null) return;

            try
            {
                handler(data);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>记录异常并触发 Error 事件，回调自身抛出的异常只写跟踪日志</summary>
        /// <param name="exception">待上报的异常</param>
        private void RaiseError(Exception exception)
        {
            _log.Error(exception, "串口异常");

            var handler = Error;
            if (handler == null) return;

            try
            {
                handler(exception);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "串口错误回调异常");
            }
        }
    }
}
