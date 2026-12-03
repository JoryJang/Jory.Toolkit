using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// TCP 连接发起器：单次连接尝试 + 失败后退避重连。
    /// 连接成功后 Socket 所有权转交订阅者，连接器回到空闲状态，可再次 Start 发起新连接。
    /// </summary>
    public sealed class TcpConnector : IDisposable
    {
        private const int StateIdle = 0;
        private const int StateConnecting = 1;

        private readonly object _sync = new object();
        private readonly SocketAsyncEventArgs _connectArgs;
        private readonly Timer _retryTimer;
        private readonly Timer _timeoutTimer;

        private EndPoint _endPoint;
        private int _attempt;
        private int _currentDelay;
        private int _state;
        private bool _stopped = true;
        private int _disposed;
        private volatile bool _socketHandedOff;

        public TcpConnector()
        {
            _connectArgs = new SocketAsyncEventArgs();
            _connectArgs.Completed += OnConnectCompleted;
            _retryTimer = new Timer(OnRetryTimer, null, Timeout.Infinite, Timeout.Infinite);
            _timeoutTimer = new Timer(OnTimeoutTimer, null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>首次重连延迟，默认 1000 ms</summary>
        public int InitialRetryDelay { get; set; } = 1000;

        /// <summary>重连延迟上限，默认 30000 ms</summary>
        public int MaxRetryDelay { get; set; } = 30000;

        /// <summary>单次连接超时，默认 10000 ms；小于等于 0 表示不限制</summary>
        public int ConnectTimeout { get; set; } = 10000;

        /// <summary>是否在连接失败后自动重试</summary>
        public bool AutoReconnect { get; set; } = true;

        public bool IsConnecting => Volatile.Read(ref _state) == StateConnecting;

        /// <summary>连接成功，参数为新建立连接的 Socket（所有权转交订阅者）</summary>
        public event Action<Socket, EndPoint> Connected;

        /// <summary>单次连接尝试失败</summary>
        public event Action<EndPoint, SocketError, int> ConnectFailed;

        /// <summary>已安排重连，参数依次为：端点、尝试次数、延迟毫秒</summary>
        public event Action<EndPoint, int, int> RetryScheduled;

        /// <summary>连接过程中的异常（DNS 解析失败、Socket 创建失败等）</summary>
        public event Action<EndPoint, Exception> ConnectError;

        /// <summary>
        /// 开始连接。已在连接中时忽略；连接成功后需再次调用才能发起新连接。
        /// </summary>
        public void Start(EndPoint endPoint)
        {
            if (endPoint == null) throw new ArgumentNullException(nameof(endPoint));
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);

            lock (_sync)
            {
                _endPoint = endPoint;
                _stopped = false;
                _attempt = 0;
                _currentDelay = InitialRetryDelay;
            }

            BeginConnect();
        }

        /// <summary>取消当前连接与已安排的重连</summary>
        public void Stop()
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            lock (_sync)
            {
                _stopped = true;
            }

            TryStopTimer(_retryTimer);
            TryStopTimer(_timeoutTimer);
            CancelPendingConnect();
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _stopped = true;
            }

            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            TryStopTimer(_retryTimer);
            TryStopTimer(_timeoutTimer);
            CancelPendingConnect();

            // ConnectSocket 为只读属性，连接结果一旦处理即视为所有权已转移，Dispose 不再关闭
            if (!_socketHandedOff) CloseSocket(_connectArgs.ConnectSocket);

            _connectArgs.Completed -= OnConnectCompleted;
            try
            {
                _connectArgs.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放连接参数异常：{0}", ex.Message);
            }

            _retryTimer.Dispose();
            _timeoutTimer.Dispose();
        }

        private void BeginConnect()
        {
            EndPoint endPoint;
            int attempt;

            lock (_sync)
            {
                if (_disposed != 0 || _stopped) return;
                if (Interlocked.CompareExchange(ref _state, StateConnecting, StateIdle) != StateIdle) return;

                endPoint = _endPoint;
                _attempt++;
                attempt = _attempt;
            }

            _connectArgs.RemoteEndPoint = endPoint;
            _connectArgs.SocketError = SocketError.Success;
            _socketHandedOff = false;

            try
            {
                if (ConnectTimeout > 0) _timeoutTimer.Change(ConnectTimeout, Timeout.Infinite);

                // 静态重载每次新建 Socket，避免复用已失败的连接对象
                if (!Socket.ConnectAsync(SocketType.Stream, ProtocolType.Tcp, _connectArgs))
                {
                    TryStopTimer(_timeoutTimer);
                    HandleCompleted(attempt);
                }
            }
            catch (Exception ex)
            {
                TryStopTimer(_timeoutTimer);
                HandleFailure(endPoint, SocketError.SocketError, ex, attempt);
            }
        }

        private void OnConnectCompleted(object sender, SocketAsyncEventArgs args)
        {
            TryStopTimer(_timeoutTimer);

            int attempt;
            lock (_sync)
            {
                attempt = _attempt;
            }

            HandleCompleted(attempt);
        }

        private void HandleCompleted(int attempt)
        {
            Socket socket = _connectArgs.ConnectSocket;
            SocketError error = _connectArgs.SocketError;
            EndPoint endPoint = _connectArgs.RemoteEndPoint;

            _socketHandedOff = true;
            _connectArgs.RemoteEndPoint = null;

            if (error == SocketError.Success && socket != null)
            {
                Interlocked.Exchange(ref _state, StateIdle);

                bool stopped;
                lock (_sync)
                {
                    stopped = _stopped;
                    _attempt = 0;
                    _currentDelay = InitialRetryDelay;
                }

                // 连接成功与 Stop 并发时不上交所有权，避免调用方已停止却收到连接
                if (stopped)
                {
                    CloseSocket(socket);
                    return;
                }

                RaiseConnected(socket, endPoint);
                return;
            }

            CloseSocket(socket);
            HandleFailure(endPoint, error, null, attempt);
        }

        private void HandleFailure(EndPoint endPoint, SocketError error, Exception exception, int attempt)
        {
            Interlocked.Exchange(ref _state, StateIdle);
            TryStopTimer(_timeoutTimer);

            RaiseConnectFailed(endPoint, error, attempt);
            if (exception != null) RaiseConnectError(endPoint, exception);

            int delay;
            lock (_sync)
            {
                if (_disposed != 0 || _stopped || !AutoReconnect) return;

                delay = _currentDelay;
                long next = (long)_currentDelay * 2;
                _currentDelay = next > MaxRetryDelay ? MaxRetryDelay : (int)next;
            }

            if (delay <= 0)
            {
                BeginConnect();
                return;
            }

            _retryTimer.Change(delay, Timeout.Infinite);
            RaiseRetryScheduled(endPoint, attempt, delay);
        }

        private void OnRetryTimer(object state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            BeginConnect();
        }

        private void OnTimeoutTimer(object state)
        {
            try
            {
                Socket.CancelConnectAsync(_connectArgs);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("取消连接超时失败：{0}", ex.Message);
            }
        }

        private void CancelPendingConnect()
        {
            try
            {
                if (_connectArgs.RemoteEndPoint == null) return;
                Socket.CancelConnectAsync(_connectArgs);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("取消连接失败：{0}", ex.Message);
            }
        }

        private static void TryStopTimer(Timer timer)
        {
            try
            {
                timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static void CloseSocket(Socket socket)
        {
            if (socket == null) return;

            try
            {
                socket.Close();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("关闭连接 Socket 异常：{0}", ex.Message);
            }
        }

        private void RaiseConnected(Socket socket, EndPoint endPoint)
        {
            var handler = Connected;
            if (handler == null)
            {
                CloseSocket(socket);
                return;
            }

            try
            {
                handler(socket, endPoint);
            }
            catch (Exception ex)
            {
                RaiseConnectError(endPoint, ex);
                CloseSocket(socket);
            }
        }

        private void RaiseConnectFailed(EndPoint endPoint, SocketError error, int attempt)
        {
            var handler = ConnectFailed;
            if (handler == null)
            {
                Trace.TraceWarning("连接 {0} 失败：{1}，第 {2} 次尝试。", endPoint, error, attempt);
                return;
            }

            try
            {
                handler(endPoint, error, attempt);
            }
            catch (Exception ex)
            {
                Trace.TraceError("连接失败回调异常：{0}", ex);
            }
        }

        private void RaiseRetryScheduled(EndPoint endPoint, int attempt, int delay)
        {
            var handler = RetryScheduled;
            if (handler == null) return;

            try
            {
                handler(endPoint, attempt, delay);
            }
            catch (Exception ex)
            {
                Trace.TraceError("重连计划回调异常：{0}", ex);
            }
        }

        private void RaiseConnectError(EndPoint endPoint, Exception exception)
        {
            var handler = ConnectError;
            if (handler == null)
            {
                Trace.TraceWarning("连接 {0} 异常：{1}", endPoint, exception.Message);
                return;
            }

            try
            {
                handler(endPoint, exception);
            }
            catch (Exception ex)
            {
                Trace.TraceError("连接异常回调异常：{0}", ex);
            }
        }
    }
}
