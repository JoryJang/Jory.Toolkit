using System;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Logging;

namespace Jory.Communication
{
    /// <summary>
    /// 重连管理器：把"连接生命周期"与"重连策略"解耦，是 <see cref="ConnectionBase"/> 不做重连这一职责归位的唯一落点。
    /// </summary>
    /// <remarks>
    /// <para>持有一个 <see cref="IComm"/>，订阅其 <see cref="IComm.StateChanged"/>，
    /// 状态跌回 Closed 时按指数退避 + 随机抖动重建连接。</para>
    /// <para>退避参数：<see cref="InitialDelay"/> 起，每次失败翻倍并封顶于 <see cref="MaxDelay"/>，
    /// 实际延迟乘以 0.5～1.0 的随机系数，避免大量客户端同时重连形成惊群。</para>
    /// <para>已建立连接断开后的首次重建等待 <see cref="ReconnectDelay"/>，
    /// 防止"对端 accept 后立即关闭"导致热循环。</para>
    /// </remarks>
    public sealed class ReconnectManager : IDisposable
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(ReconnectManager));

        /// <summary>保护退避状态与停止标记的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>被管理的通信实例，生命周期由本类负责</summary>
        private readonly IComm _comm;

        /// <summary>抖动随机源，仅在持有 _sync 时使用</summary>
        private readonly Random _random = new Random();

        /// <summary>连接循环运行标记，1 表示已有循环在驱动</summary>
        private int _loopActive;

        /// <summary>当前连接轮次的失败次数，成功后归零</summary>
        private int _attempt;

        /// <summary>停止标记，为 true 时不再发起连接与重连</summary>
        private bool _stopped = true;

        /// <summary>首次连接完成源，无在途 StartAsync 时为 null</summary>
        private TaskCompletionSource<bool> _startTcs;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>以被管理的通信实例创建重连管理器</summary>
        /// <param name="comm">通信实例，其所有权转移给本类</param>
        /// <exception cref="ArgumentNullException"><paramref name="comm"/> 为 null</exception>
        public ReconnectManager(IComm comm)
        {
            if (comm == null) throw new ArgumentNullException("comm");

            _comm = comm;
            _comm.StateChanged += OnCommStateChanged;
        }

        /// <summary>被管理的通信实例</summary>
        public IComm Comm
        {
            get { return _comm; }
        }

        /// <summary>首次重连延迟（毫秒），默认 1000</summary>
        public int InitialDelay { get; set; } = 1000;

        /// <summary>重连延迟上限（毫秒），默认 30000</summary>
        public int MaxDelay { get; set; } = 30000;

        /// <summary>最大尝试次数，0 表示不限次数</summary>
        public int MaxAttempts { get; set; }

        /// <summary>已建立连接断开后、发起重连前的固定延迟（毫秒），默认 500</summary>
        public int ReconnectDelay { get; set; } = 500;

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
        public event EventHandler<ReconnectManager> Connected;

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
            }

            try
            {
                _comm.CloseAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "停止重连管理器时关闭连接异常");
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
                _log.Warn(ex, "释放重连管理器时异常");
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
                            delay = ComputeDelayLocked(_attempt);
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

        /// <summary>
        /// 计算第 attempt 次失败后的退避延迟：指数翻倍封顶后再乘以 0.5～1.0 的随机系数。
        /// 调用方需持有 _sync。
        /// </summary>
        /// <param name="attempt">当前失败次数，从 1 开始</param>
        /// <returns>实际延迟毫秒</returns>
        private int ComputeDelayLocked(int attempt)
        {
            int exponent = Math.Min(attempt - 1, 30);
            double raw = InitialDelay * Math.Pow(2, exponent);
            if (raw > MaxDelay) raw = MaxDelay;

            double jittered = raw * (0.5 + _random.NextDouble() * 0.5);
            return jittered < 0 ? 0 : (int)jittered;
        }

        /// <summary>连接状态变化：跌回 Closed 且未停止时按 ReconnectDelay 重新驱动连接循环</summary>
        /// <param name="sender">来源通信</param>
        /// <param name="state">新状态</param>
        private void OnCommStateChanged(object sender, CommState state)
        {
            if (state != CommState.Closed) return;

            lock (_sync)
            {
                if (_stopped || _disposed != 0) return;
            }

            ScheduleReconnect();
        }

        /// <summary>等待 ReconnectDelay 后驱动连接循环，防止对端立即关闭造成热循环</summary>
        private void ScheduleReconnect()
        {
            int delay = ReconnectDelay;
            if (delay <= 0)
            {
                EnsureConnecting();
                return;
            }

            Task.Run(async delegate
            {
                await Task.Delay(delay).ConfigureAwait(false);

                lock (_sync)
                {
                    if (_stopped || _disposed != 0) return;
                }

                EnsureConnecting();
            });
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
            EventHandler<ReconnectManager> handler = Connected;
            if (handler == null) return;

            try
            {
                handler(this, this);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "重连成功回调异常");
            }
        }

        /// <summary>触发连接失败事件，订阅者异常仅写错误日志</summary>
        /// <param name="error">失败异常</param>
        private void RaiseConnectFailed(Exception error)
        {
            EventHandler<CommErrorEventArgs> handler = ConnectFailed;
            if (handler == null)
            {
                _log.Warn("重连失败：{0}", error);
                return;
            }

            try
            {
                handler(this, new CommErrorEventArgs(error));
            }
            catch (Exception ex)
            {
                _log.Error(ex, "重连失败回调异常");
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
