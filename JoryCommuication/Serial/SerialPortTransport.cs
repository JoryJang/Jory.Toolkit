using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;

namespace Jory.Communication.Serial
{
    /// <summary>
    /// 串口收发封装：打开/关闭、原始字节写、按事件推送接收数据。
    /// 接收回调在 SerialPort 的 IO 线程上触发，订阅者应避免长时间阻塞。
    /// </summary>
    public sealed class SerialPortTransport : IDisposable
    {
        private readonly SerialPort _port;
        private readonly object _sync = new object();
        private int _disposed;

        public SerialPortTransport()
        {
            _port = new SerialPort();
            // 构造函数内只订阅一次，避免反复打开导致同一数据触发多次
            _port.DataReceived += OnPortDataReceived;
            _port.ErrorReceived += OnPortErrorReceived;
        }

        /// <summary>当前连接参数，Open 时应用</summary>
        public SerialPortSettings Settings { get; private set; } = new SerialPortSettings();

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

        public bool Open(int portNumber, SerialPortSettings settings = null)
        {
            if (portNumber < 1 || portNumber > 256) throw new ArgumentOutOfRangeException(nameof(portNumber));
            return Open("COM" + portNumber, settings);
        }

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

        public bool Write(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Write(data, 0, data.Length);
        }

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

        public bool Write(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (text.Length == 0) return false;

            SerialPortSettings settings = Settings;
            return Write(settings.TextEncoding.GetBytes(text));
        }

        /// <summary>读取当前已缓存的全部数据，无数据时返回空数组</summary>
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
                    Trace.TraceWarning("关闭串口异常：{0}", ex.Message);
                }

                _port.DataReceived -= OnPortDataReceived;
                _port.ErrorReceived -= OnPortErrorReceived;
                _port.Dispose();
            }

            DataReceived = null;
            Error = null;
        }

        private void CloseCore()
        {
            if (!_port.IsOpen) return;
            _port.Close();
        }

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

        private void OnPortErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        {
            RaiseError(new InvalidOperationException("串口错误：" + e.EventType));
        }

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

        private void RaiseError(Exception exception)
        {
            Trace.TraceError("串口异常：{0}", exception);

            var handler = Error;
            if (handler == null) return;

            try
            {
                handler(exception);
            }
            catch (Exception ex)
            {
                Trace.TraceError("串口错误回调异常：{0}", ex);
            }
        }
    }
}
