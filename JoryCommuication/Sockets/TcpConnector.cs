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
        /// <summary>空闲状态，可接受新的 BeginConnect</summary>
        private const int StateIdle = 0;

        /// <summary>连接中状态，此时 BeginConnect 直接返回</summary>
        private const int StateConnecting = 1;

        /// <summary>保护端点、尝试次数、退避延迟与停止标记的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>复用的连接参数对象，一次只承载一个在途连接尝试</summary>
        private readonly SocketAsyncEventArgs _connectArgs;

        /// <summary>重连退避定时器，单次触发，回调为 OnRetryTimer</summary>
        private readonly Timer _retryTimer;

        /// <summary>连接超时定时器，单次触发，回调为 OnTimeoutTimer</summary>
        private readonly Timer _timeoutTimer;

        /// <summary>目标端点，Start 时写入，退避重连沿用同一值</summary>
        private EndPoint _endPoint;

        /// <summary>当前连接轮次的尝试序号，从 1 开始，成功后归零</summary>
        private int _attempt;

        /// <summary>下次重连延迟毫秒，每失败一次翻倍并封顶于 MaxRetryDelay</summary>
        private int _currentDelay;

        /// <summary>连接状态，取值 StateIdle 或 StateConnecting</summary>
        private int _state;

        /// <summary>停止标记，为 true 时不再发起连接与重连</summary>
        private bool _stopped = true;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>当前连接结果的所有权是否已转移，为 true 时 Dispose 不关闭该 Socket</summary>
        private volatile bool _socketHandedOff;

        /// <summary>创建连接器并初始化两个定时器</summary>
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

        /// <summary>是否有连接尝试正在进行</summary>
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
        /// <param name="endPoint">目标端点</param>
        /// <exception cref="ArgumentNullException"><paramref name="endPoint"/> 为 null</exception>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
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

        /// <summary>停止连接、取消在途操作并释放参数对象，重复调用无副作用</summary>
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

        /// <summary>
        /// 发起一次连接尝试。已在连接中或已停止时直接返回；启动超时定时器后提交异步连接。
        /// </summary>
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

        /// <summary>连接完成回调，停止超时计时后进入统一结果处理</summary>
        /// <param name="sender">连接参数对象</param>
        /// <param name="args">已完成的连接参数对象</param>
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

        /// <summary>
        /// 统一处理连接结果：成功则交出 Socket 所有权，失败则关闭 Socket 并进入退避。
        /// 处理时先置所有权标记，避免 Dispose 与回调并发时重复关闭。
        /// </summary>
        /// <param name="attempt">本次尝试序号</param>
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

        /// <summary>
        /// 失败处理：状态复位、上报失败与异常，按指数退避安排下一次尝试。
        /// 退避延迟为 0 时立即重试；已停止或关闭自动重连时不再安排。
        /// </summary>
        /// <param name="endPoint">目标端点</param>
        /// <param name="error">套接字错误码</param>
        /// <param name="exception">非套接字类异常，无则为 null</param>
        /// <param name="attempt">本次尝试序号</param>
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

        /// <summary>退避定时器回调，到达时间后发起下一次尝试</summary>
        /// <param name="state">未使用</param>
        private void OnRetryTimer(object state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            BeginConnect();
        }

        /// <summary>超时定时器回调，取消挂起的连接操作，使完成回调以失败状态返回</summary>
        /// <param name="state">未使用</param>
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

        /// <summary>取消在途连接；以 RemoteEndPoint 非空判定确实存在挂起操作</summary>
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

        /// <summary>尝试停止定时器，定时器已释放时忽略异常</summary>
        /// <param name="timer">目标定时器</param>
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

        /// <summary>关闭套接字，异常降级为警告</summary>
        /// <param name="socket">待关闭套接字，为 null 时忽略</param>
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

        /// <summary>触发连接成功事件；无订阅者时直接关闭 Socket，避免句柄泄漏</summary>
        /// <param name="socket">已连接的套接字</param>
        /// <param name="endPoint">目标端点</param>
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

        /// <summary>触发连接失败事件；无订阅者时降级为警告日志</summary>
        /// <param name="endPoint">目标端点</param>
        /// <param name="error">套接字错误码</param>
        /// <param name="attempt">本次尝试序号</param>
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

        /// <summary>触发重连计划事件，回调异常仅写错误日志</summary>
        /// <param name="endPoint">目标端点</param>
        /// <param name="attempt">已尝试次数</param>
        /// <param name="delay">下次重连延迟毫秒</param>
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

        /// <summary>触发连接异常事件；无订阅者时降级为警告日志</summary>
        /// <param name="endPoint">目标端点</param>
        /// <param name="exception">待上报异常</param>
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
