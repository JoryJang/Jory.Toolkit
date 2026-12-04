using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Jory.Communication
{
    /// <summary>
    /// TCP 重连管理器：把"连接生命周期"与"重连策略"解耦，是 <see cref="CommBase"/> 不做重连这一职责归位的落点。
    /// </summary>
    /// <remarks>
    /// <para>持有一个 <see cref="TcpClientComm"/>（其内核已关闭自动重连），订阅其 <see cref="CommBase.StateChanged"/>，
    /// 状态跌回 Closed 时按指数退避重建连接。</para>
    /// <para>退避参数：<see cref="InitialDelay"/> 起，每次失败翻倍并封顶于 <see cref="MaxDelay"/>。</para>
    /// </remarks>
    public sealed class TcpReconnectManager : IDisposable
    {
        /// <summary>保护退避状态与停止标记的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>被管理的客户端通信，生命周期由本类负责</summary>
        private readonly TcpClientComm _comm;

        /// <summary>连接循环运行标记，1 表示已有循环在驱动</summary>
        private int _loopActive;

        /// <summary>当前连接轮次的失败次数，成功后归零</summary>
        private int _attempt;

        /// <summary>下次重连延迟毫秒</summary>
        private int _currentDelay;

        /// <summary>停止标记，为 true 时不再发起连接与重连</summary>
        private bool _stopped = true;

        /// <summary>首次连接完成源，无在途 StartAsync 时为 null</summary>
        private TaskCompletionSource<bool> _startTcs;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>以被管理的客户端通信创建重连管理器</summary>
        /// <param name="comm">客户端通信实例，其所有权转移给本类</param>
        /// <exception cref="ArgumentNullException"><paramref name="comm"/> 为 null</exception>
        public TcpReconnectManager(TcpClientComm comm)
        {
            if (comm == null) throw new ArgumentNullException("comm");

            _comm = comm;
            _currentDelay = InitialDelay;
            _comm.StateChanged += OnCommStateChanged;
        }

        /// <summary>被管理的客户端通信</summary>
        public TcpClientComm Comm
        {
            get { return _comm; }
        }

        /// <summary>首次重连延迟（毫秒），默认 1000</summary>
        public int InitialDelay { get; set; } = 1000;

        /// <summary>重连延迟上限（毫秒），默认 30000</summary>
        public int MaxDelay { get; set; } = 30000;

        /// <summary>最大尝试次数，0 表示不限次数</summary>
        public int MaxAttempts { get; set; }

        /// <summary>是否处于运行状态（未 Stop）</summary>
        public bool IsRunning
        {
            get { lock (_sync) { return !_stopped; } }
        }

        /// <summary>当前轮次已失败次数</summary>
        public int AttemptCount
        {
            get { lock (_sync) { return _attempt; } }
        }

        /// <summary>每次连接成功（含首次与重连）时触发</summary>
        public event EventHandler<TcpReconnectManager> Connected;

        /// <summary>每次连接尝试失败时触发</summary>
        public event EventHandler<CommErrorEventArgs> ConnectFailed;

        /// <summary>
        /// 启动并等待首次连接结果：成功时 Task 完成，重试次数耗尽或失败时 Task 抛出异常。
        /// </summary>
        /// <returns>首次连接结果的 Task</returns>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        public Task StartAsync()
        {
            ThrowIfDisposed();

            TaskCompletionSource<bool> tcs;
            lock (_sync)
            {
                if (!_stopped) return Task.FromResult(true);

                _stopped = false;
                _attempt = 0;
                _currentDelay = InitialDelay;
                tcs = new TaskCompletionSource<bool>();
                _startTcs = tcs;
            }

            EnsureConnecting();
            return tcs.Task;
        }

        /// <summary>停止重连并关闭连接</summary>
        public void Stop()
        {
            lock (_sync)
            {
                _stopped = true;
                _attempt = 0;
                _currentDelay = InitialDelay;
            }

            try
            {
                _comm.CloseAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("停止重连管理器时关闭连接异常：{0}", ex.Message);
            }
        }

        /// <summary>停止重连、退订事件并释放被管理的连接，重复调用无副作用</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            lock (_sync)
            {
                _stopped = true;
            }

            _comm.StateChanged -= OnCommStateChanged;

            try
            {
                _comm.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放重连管理器时异常：{0}", ex.Message);
            }

            Connected = null;
            ConnectFailed = null;
        }

        /// <summary>确保连接循环在运行，已在运行时直接返回</summary>
        private void EnsureConnecting()
        {
            if (Interlocked.CompareExchange(ref _loopActive, 1, 0) != 0) return;
            Task.Run(new Func<Task>(ConnectLoopAsync));
        }

        /// <summary>
        /// 连接循环：按退避策略反复尝试打开，成功即退出（后续断线由状态变化重新驱动）。
        /// </summary>
        /// <returns>循环结束的 Task</returns>
        private async Task ConnectLoopAsync()
        {
            try
            {
                while (true)
                {
                    bool stopped;
                    lock (_sync) { stopped = _stopped || _disposed != 0; }
                    if (stopped)
                    {
                        CompleteStart(null, null);
                        return;
                    }

                    if (_comm.IsOpen)
                    {
                        CompleteStart(true, null);
                        return;
                    }

                    try
                    {
                        await _comm.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        int delay;
                        bool giveUp;

                        lock (_sync)
                        {
                            _attempt++;
                            giveUp = _stopped || _disposed != 0 || (MaxAttempts > 0 && _attempt >= MaxAttempts);
                            delay = _currentDelay;

                            long next = (long)_currentDelay * 2;
                            _currentDelay = next > MaxDelay ? MaxDelay : (int)next;
                        }

                        RaiseConnectFailed(ex);

                        if (giveUp)
                        {
                            CompleteStart(null, ex);
                            return;
                        }

                        if (delay > 0) await Task.Delay(delay).ConfigureAwait(false);
                        continue;
                    }

                    lock (_sync)
                    {
                        _attempt = 0;
                        _currentDelay = InitialDelay;
                    }

                    CompleteStart(true, null);
                    return;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _loopActive, 0);
            }
        }

        /// <summary>连接状态变化：跌回 Closed 且未停止时重新驱动连接循环</summary>
        /// <param name="sender">来源通信</param>
        /// <param name="state">新状态</param>
        private void OnCommStateChanged(object sender, CommState state)
        {
            if (state != CommState.Closed) return;

            lock (_sync)
            {
                if (_stopped || _disposed != 0) return;
            }

            EnsureConnecting();
        }

        /// <summary>完成在途的首次连接等待，并触发相应事件</summary>
        /// <param name="succeeded">为 true 表示连接成功</param>
        /// <param name="error">失败时的异常</param>
        private void CompleteStart(bool? succeeded, Exception error)
        {
            TaskCompletionSource<bool> tcs;
            lock (_sync)
            {
                tcs = _startTcs;
                _startTcs = null;
            }

            if (tcs != null)
            {
                if (succeeded == true) tcs.TrySetResult(true);
                else if (error != null) tcs.TrySetException(error);
                else tcs.TrySetCanceled();
            }

            if (succeeded == true) RaiseConnected();
        }

        /// <summary>触发连接成功事件，订阅者异常仅写错误日志</summary>
        private void RaiseConnected()
        {
            EventHandler<TcpReconnectManager> handler = Connected;
            if (handler == null) return;

            try
            {
                handler(this, this);
            }
            catch (Exception ex)
            {
                Trace.TraceError("重连成功回调异常：{0}", ex);
            }
        }

        /// <summary>触发连接失败事件，订阅者异常仅写错误日志</summary>
        /// <param name="error">失败异常</param>
        private void RaiseConnectFailed(Exception error)
        {
            EventHandler<CommErrorEventArgs> handler = ConnectFailed;
            if (handler == null)
            {
                Trace.TraceWarning("重连失败：{0}", error);
                return;
            }

            try
            {
                handler(this, new CommErrorEventArgs(error));
            }
            catch (Exception ex)
            {
                Trace.TraceError("重连失败回调异常：{0}", ex);
            }
        }

        /// <summary>未释放则抛异常</summary>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);
        }
    }
}
