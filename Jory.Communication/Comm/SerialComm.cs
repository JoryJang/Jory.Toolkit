using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Serial;

namespace Jory.Communication
{
    /// <summary>
    /// 串口通信：流式字节收发，需在上层配帧协议处理粘包/半包。
    /// </summary>
    /// <remarks>
    /// <para>内部委托现有 <see cref="SerialPortTransport"/>，接收回调在串口 IO 线程触发。</para>
    /// <para>串口内核以 bool 返回失败原因，本类把它转成异常，让状态机能够识别打开/写出失败。</para>
    /// </remarks>
    public sealed class SerialComm : StreamConnectionBase
    {
        /// <summary>委托的现有串口内核</summary>
        private readonly SerialPortTransport _inner;

        /// <summary>端口名，如 COM3</summary>
        private readonly string _portName;

        /// <summary>连接参数，打开时应用到内核</summary>
        private readonly SerialPortSettings _settings;

        /// <summary>打开动作进行标记，用于把内核在打开期间上报的错误归入打开结果</summary>
        private volatile bool _opening;

        /// <summary>打开期间捕获的内核错误，供 OpenCoreAsync 转成异常抛出</summary>
        private Exception _openError;

        /// <summary>写出动作进行标记，用于把内核在写出期间上报的错误归入写出结果</summary>
        private volatile bool _writing;

        /// <summary>写出期间捕获的内核错误，供 SendCoreAsync 转成异常抛出</summary>
        private Exception _writeError;

        /// <summary>以端口名与连接参数创建串口通信</summary>
        /// <param name="portName">端口名，如 COM3</param>
        /// <param name="settings">连接参数，为 null 时使用默认值</param>
        /// <param name="name">实例名，为空时取 "Serial 端口名"</param>
        /// <exception cref="ArgumentException"><paramref name="portName"/> 为空</exception>
        public SerialComm(string portName, SerialPortSettings settings = null, string name = null)
            : base(name ?? ("Serial " + portName))
        {
            if (string.IsNullOrWhiteSpace(portName)) throw new ArgumentException("串口名不能为空", "portName");

            _portName = portName;
            _settings = settings ?? new SerialPortSettings();
            _inner = new SerialPortTransport();

            _inner.DataReceived += OnInnerDataReceived;
            _inner.Error += OnInnerError;
        }

        /// <summary>当前端口名</summary>
        public string PortName
        {
            get { return _portName; }
        }

        /// <summary>打开时应用的连接参数快照</summary>
        public SerialPortSettings Settings
        {
            get { return _settings; }
        }

        /// <summary>打开串口</summary>
        /// <param name="ct">未使用，打开为同步动作</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="IOException">串口打开失败（被占用、不存在等）</exception>
        protected override Task OpenCoreAsync(CancellationToken ct)
        {
            _opening = true;
            _openError = null;

            try
            {
                if (!_inner.Open(_portName, _settings))
                {
                    throw _openError ?? new IOException("打开串口 " + _portName + " 失败。");
                }

                return Task.FromResult(true);
            }
            finally
            {
                _opening = false;
            }
        }

        /// <summary>关闭串口</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            _inner.Close();
            return Task.FromResult(true);
        }

        /// <summary>同步写出字节，受 WriteTimeout 约束</summary>
        /// <param name="data">待发送负载</param>
        /// <param name="ct">未使用，串口写为同步阻塞</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="IOException">串口未打开或写异常</exception>
        protected override Task SendCoreAsync(byte[] data, CancellationToken ct)
        {
            _writing = true;
            _writeError = null;

            try
            {
                if (!_inner.Write(data))
                {
                    throw _writeError ?? new IOException(Name + " 写出失败。");
                }

                return Task.FromResult(true);
            }
            finally
            {
                _writing = false;
            }
        }

        /// <summary>清空驱动层收发缓冲区，常用于建立连接后丢弃设备上电残留数据</summary>
        public void DiscardBuffers()
        {
            _inner.DiscardBuffers();
        }

        /// <summary>读取当前已缓存的全部数据，无数据时返回空数组</summary>
        /// <returns>本次读到的字节</returns>
        public byte[] ReadAvailable()
        {
            return _inner.ReadAvailable();
        }

        /// <summary>退订内核事件并释放串口</summary>
        protected override void DisposeCore()
        {
            _inner.DataReceived -= OnInnerDataReceived;
            _inner.Error -= OnInnerError;
            _inner.Dispose();
        }

        /// <summary>串口数据到达：来源固定为端口名</summary>
        /// <param name="data">本次读取的精确字节</param>
        private void OnInnerDataReceived(byte[] data)
        {
            RaiseData(data, _portName);
        }

        /// <summary>
        /// 串口错误：打开/写出期间只捕获不外抛，由对应方法转成异常；
        /// 其余情况上报，并在内核已不可用时把状态打回 Closed。
        /// </summary>
        /// <param name="exception">待上报异常</param>
        private void OnInnerError(Exception exception)
        {
            if (_opening)
            {
                _openError = exception;
                return;
            }

            if (_writing)
            {
                _writeError = exception;
                return;
            }

            RaiseError(exception);

            if (!_inner.IsOpen) OnConnectionLost();
        }
    }
}
