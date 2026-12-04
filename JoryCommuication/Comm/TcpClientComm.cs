using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Logging;
using Jory.Communication.Sockets;

namespace Jory.Communication
{
    /// <summary>
    /// TCP 客户端通信：只负责单次连接的打开/收发/关闭，不做重连。
    /// </summary>
    /// <remarks>
    /// <para>内部委托 <see cref="TcpClientConnection"/>，保留零拷贝与单在途发送循环。</para>
    /// <para>重连职责归位到上层：需要自动重连时用 <see cref="ReconnectManager"/> 包裹本类。</para>
    /// </remarks>
    public sealed class TcpClientComm : StreamConnectionBase
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(TcpClientComm));

        /// <summary>委托的内核连接，生命周期由本类负责</summary>
        private readonly TcpClientConnection _inner;

        /// <summary>保护 _openTcs 的同步对象</summary>
        private readonly object _openSync = new object();

        /// <summary>当前打开动作的完成源，无在途打开时为 null</summary>
        private TaskCompletionSource<bool> _openTcs;

        /// <summary>以主机名与端口创建客户端通信</summary>
        /// <param name="host">IP 地址或主机名</param>
        /// <param name="port">服务端端口</param>
        /// <param name="name">实例名，为空时取 "TCP host:port"</param>
        public TcpClientComm(string host, int port, string name = null)
            : this(new TcpClientConnection(host, port), name ?? ("TCP " + host + ":" + port))
        {
        }

        /// <summary>以端点创建客户端通信</summary>
        /// <param name="endPoint">服务端端点</param>
        /// <param name="name">实例名，为空时取 "TCP 端点"</param>
        public TcpClientComm(EndPoint endPoint, string name = null)
            : this(new TcpClientConnection(endPoint), name ?? ("TCP " + endPoint))
        {
        }

        /// <summary>统一构造入口：挂接内核事件转发</summary>
        /// <param name="connection">内核连接对象</param>
        /// <param name="name">实例名</param>
        private TcpClientComm(TcpClientConnection connection, string name)
            : base(name)
        {
            _inner = connection;

            _inner.Connected += OnInnerConnected;
            _inner.ConnectFailed += OnInnerConnectFailed;
            _inner.Closed += OnInnerClosed;
            _inner.DataReceived += OnInnerDataReceived;
            _inner.PacketsReceived += OnInnerPacketsReceived;
            _inner.Error += OnInnerError;
            _inner.BackpressureChanged += OnInnerBackpressureChanged;
        }

        /// <summary>服务端端点</summary>
        public EndPoint ServerEndPoint
        {
            get { return _inner.ServerEndPoint; }
        }

        /// <summary>当前会话，未连接时为 null</summary>
        public TcpSession Session
        {
            get { return _inner.Session; }
        }

        /// <summary>当前是否存在可用会话</summary>
        public bool IsConnected
        {
            get { return _inner.IsConnected; }
        }

        /// <summary>当前会话是否可接受新数据；未连接或背压期间为 false</summary>
        public bool IsWritable
        {
            get
            {
                TcpSession session = _inner.Session;
                return session != null && !session.IsClosed && session.IsWritable;
            }
        }

        /// <summary>当前会话发送积压字节数；未连接时为 0</summary>
        public long PendingSendBytes
        {
            get
            {
                TcpSession session = _inner.Session;
                return session == null ? 0 : session.PendingSendBytes;
            }
        }

        /// <summary>当前会话可写状态变化时触发</summary>
        public event EventHandler<bool> BackpressureChanged;

        /// <summary>连接成功后立即发送的负载</summary>
        public byte[] ConnectPayload
        {
            get { return _inner.ConnectPayload; }
            set { _inner.ConnectPayload = value; }
        }

        /// <summary>单次接收缓冲区字节数，需在打开之前设置</summary>
        public int ReceiveBufferSize
        {
            get { return _inner.ReceiveBufferSize; }
            set { _inner.ReceiveBufferSize = value; }
        }

        /// <summary>单次连接超时（毫秒），小于等于 0 表示不限制</summary>
        public int ConnectTimeout
        {
            get { return _inner.ConnectTimeout; }
            set { _inner.ConnectTimeout = value; }
        }

        /// <summary>
        /// 分包器工厂：每次连接成功调用一次，产出的实例由本类随会话释放。
        /// 需在打开之前设置；为 null 时只触发 DataReceived，不分包。
        /// </summary>
        public Func<IPacketReader> PacketReaderFactory
        {
            get { return _inner.PacketReaderFactory; }
            set { _inner.PacketReaderFactory = value; }
        }

        /// <summary>调用方附加的业务数据，建立会话时同步写入会话 Tag</summary>
        public object Tag
        {
            get { return _inner.Tag; }
            set { _inner.Tag = value; }
        }

        /// <summary>
        /// 发起单次连接：把内核的 Connected/ConnectFailed/Closed 桥接成 Task。
        /// </summary>
        /// <param name="ct">取消时停止连接并把状态打回 Closed</param>
        /// <returns>连接动作完成的 Task</returns>
        protected override async Task OpenCoreAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var tcs = new TaskCompletionSource<bool>();
            lock (_openSync) { _openTcs = tcs; }

            CancellationTokenRegistration registration = default(CancellationTokenRegistration);
            if (ct.CanBeCanceled)
            {
                registration = ct.Register(delegate
                {
                    TakeOpenTcs(tcs);
                    try
                    {
                        _inner.Stop();
                    }
                    catch (Exception ex)
                    {
                        _log.Warn(ex, "{0} 取消连接时停止内核异常", Name);
                    }

                    tcs.TrySetCanceled();
                });
            }

            try
            {
                _inner.Start();
                await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                TakeOpenTcs(tcs);
                registration.Dispose();
            }
        }

        /// <summary>停止连接并关闭当前会话</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            _inner.Stop();
            return Task.FromResult(true);
        }

        /// <summary>把数据交给内核入队；入队失败即视为不可发送</summary>
        /// <param name="data">待发送负载</param>
        /// <param name="ct">未使用，内核发送为入队模型</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="InvalidOperationException">内核无可用会话</exception>
        protected override Task SendCoreAsync(byte[] data, CancellationToken ct)
        {
            if (!_inner.Send(data))
            {
                throw new InvalidOperationException(
                    Name + (_inner.IsConnected ? " 发送积压已达上限，请稍后重试。" : " 无可用会话，无法发送。"));
            }

            return Task.FromResult(true);
        }

        /// <summary>退订事件并释放内核连接对象</summary>
        protected override void DisposeCore()
        {
            _inner.Connected -= OnInnerConnected;
            _inner.ConnectFailed -= OnInnerConnectFailed;
            _inner.Closed -= OnInnerClosed;
            _inner.DataReceived -= OnInnerDataReceived;
            _inner.PacketsReceived -= OnInnerPacketsReceived;
            _inner.Error -= OnInnerError;
            _inner.BackpressureChanged -= OnInnerBackpressureChanged;
            _inner.Dispose();

            BackpressureChanged = null;
        }

        /// <summary>连接建立：完成在途的打开动作</summary>
        /// <param name="connection">来源连接</param>
        private void OnInnerConnected(TcpClientConnection connection)
        {
            TaskCompletionSource<bool> tcs = TakeOpenTcs(null);
            if (tcs != null) tcs.TrySetResult(true);
        }

        /// <summary>单次连接失败：有在途打开动作时让它失败，否则作为错误上报</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="endPoint">目标端点</param>
        /// <param name="error">套接字错误码</param>
        private void OnInnerConnectFailed(TcpClientConnection connection, EndPoint endPoint, SocketError error)
        {
            var exception = new SocketException((int)error);
            TaskCompletionSource<bool> tcs = TakeOpenTcs(null);
            if (tcs != null) tcs.TrySetException(exception);
            else RaiseError(exception);
        }

        /// <summary>连接关闭：完成在途打开动作并把状态打回 Closed</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
        private void OnInnerClosed(TcpClientConnection connection, Exception reason)
        {
            TaskCompletionSource<bool> tcs = TakeOpenTcs(null);
            if (tcs != null)
            {
                tcs.TrySetException(reason ?? new SocketException((int)SocketError.ConnectionAborted));
            }

            OnConnectionLost();
        }

        /// <summary>转发原始数据块</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="data">本次接收的数据副本</param>
        private void OnInnerDataReceived(TcpClientConnection connection, byte[] data)
        {
            RaiseData(data, RemoteDescription(connection));
        }

        /// <summary>转发分包结果</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="packets">本次解析出的完整包</param>
        private void OnInnerPacketsReceived(TcpClientConnection connection, IList<byte[]> packets)
        {
            RaisePackets(packets, RemoteDescription(connection));
        }

        /// <summary>转发可写状态变化</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="writable">当前是否可写</param>
        private void OnInnerBackpressureChanged(TcpClientConnection connection, bool writable)
        {
            var handler = BackpressureChanged;
            if (handler == null) return;

            try
            {
                handler(this, writable);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>错误转发：有在途打开动作时交给它失败，否则上报到 ErrorOccurred</summary>
        /// <param name="connection">来源连接</param>
        /// <param name="exception">待上报异常</param>
        private void OnInnerError(TcpClientConnection connection, Exception exception)
        {
            TaskCompletionSource<bool> tcs = TakeOpenTcs(null);
            if (tcs != null) tcs.TrySetException(exception);
            else RaiseError(exception);
        }

        /// <summary>取对端描述：优先当前会话端点，断开后回退到目标端点</summary>
        /// <param name="connection">来源连接</param>
        /// <returns>端点字符串，均不可用时为 null</returns>
        private static string RemoteDescription(TcpClientConnection connection)
        {
            TcpSession session = connection.Session;
            EndPoint remote = session != null ? session.RemoteEndPoint : connection.ServerEndPoint;
            return remote != null ? remote.ToString() : null;
        }

        /// <summary>取出并清空在途打开完成源</summary>
        /// <param name="expected">为 null 时无条件取出；非 null 时仅当与当前一致才取出</param>
        /// <returns>被取出的完成源，无在途打开时为 null</returns>
        private TaskCompletionSource<bool> TakeOpenTcs(TaskCompletionSource<bool> expected)
        {
            lock (_openSync)
            {
                if (_openTcs == null) return null;
                if (expected != null && !ReferenceEquals(_openTcs, expected)) return null;

                TaskCompletionSource<bool> tcs = _openTcs;
                _openTcs = null;
                return tcs;
            }
        }
    }
}
