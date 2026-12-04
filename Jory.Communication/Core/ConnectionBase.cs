using System;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Logging;

namespace Jory.Communication
{
    /// <summary>
    /// 通信状态机：Closed → Opening → Open → Faulted。
    /// </summary>
    /// <remarks>
    /// UDP 的 <see cref="CommState.Open"/> 表示"本地端口已绑定、可收发"，不代表已与对端建立连接；
    /// 业务不得用 <see cref="IComm.IsOpen"/> 判断对端可达性。
    /// </remarks>
    public enum CommState
    {
        /// <summary>已关闭，未占用任何资源</summary>
        Closed = 0,

        /// <summary>打开动作进行中（连接、绑定、创建客户端等）</summary>
        Opening = 1,

        /// <summary>已打开，可收发数据</summary>
        Open = 2,

        /// <summary>打开失败或运行中发生不可恢复故障，需上层决定是否重建</summary>
        Faulted = 3
    }

    /// <summary>
    /// 流式接收数据事件参数。<see cref="Data"/> 为本次接收的精确字节副本，可安全长期持有。
    /// </summary>
    /// <remarks>
    /// TCP 与串口是字节流，<see cref="Data"/> 只是随机切片，帧解析（长度头、分隔符、CRC）应放在分包器或上层完成。
    /// </remarks>
    public sealed class DataReceivedEventArgs : EventArgs
    {
        /// <summary>创建接收数据事件参数</summary>
        /// <param name="data">本次接收的字节副本，null 视为空数组</param>
        /// <param name="remote">来源描述，可为 null</param>
        public DataReceivedEventArgs(byte[] data, string remote)
        {
            Data = data ?? new byte[0];
            Remote = remote;
        }

        /// <summary>本次接收的精确字节副本</summary>
        public byte[] Data { get; private set; }

        /// <summary>来源描述：TCP 为对端端点、串口为端口名</summary>
        public string Remote { get; private set; }
    }

    /// <summary>
    /// 数据报接收事件参数。数据报边界由协议栈保证，一次回调即一个完整数据报。
    /// </summary>
    public sealed class DatagramReceivedEventArgs : EventArgs
    {
        /// <summary>创建数据报事件参数</summary>
        /// <param name="payload">负载，null 视为空数组</param>
        /// <param name="remote">来源端点，可为 null</param>
        public DatagramReceivedEventArgs(byte[] payload, System.Net.EndPoint remote)
        {
            Payload = payload ?? new byte[0];
            RemoteEndPoint = remote;
        }

        /// <summary>本次数据报负载</summary>
        public byte[] Payload { get; private set; }

        /// <summary>数据报来源端点</summary>
        public System.Net.EndPoint RemoteEndPoint { get; private set; }
    }

    /// <summary>
    /// 分包结果事件参数：一次接收可能解析出零个或多个完整包。
    /// </summary>
    public sealed class SessionPacketsEventArgs : EventArgs
    {
        /// <summary>创建分包结果事件参数</summary>
        /// <param name="packets">本次解析出的完整包</param>
        /// <param name="remote">来源描述</param>
        public SessionPacketsEventArgs(System.Collections.Generic.IList<byte[]> packets, string remote)
        {
            Packets = packets ?? new System.Collections.Generic.List<byte[]>();
            Remote = remote;
        }

        /// <summary>本次解析出的完整包，每个包为独立数组</summary>
        public System.Collections.Generic.IList<byte[]> Packets { get; private set; }

        /// <summary>来源描述，通常为对端端点</summary>
        public string Remote { get; private set; }
    }

    /// <summary>
    /// 通信错误事件参数。
    /// </summary>
    public sealed class CommErrorEventArgs : EventArgs
    {
        /// <summary>创建错误事件参数</summary>
        /// <param name="error">待上报异常</param>
        public CommErrorEventArgs(Exception error)
        {
            Error = error;
        }

        /// <summary>待上报异常</summary>
        public Exception Error { get; private set; }
    }

    /// <summary>
    /// 通信基类：只做状态机、生命周期与错误事件三件事，收发语义由各契约接口定义。
    /// </summary>
    /// <remarks>
    /// <para>职责边界：不做粘包（交分包器），不做重连（交 <see cref="ReconnectManager"/>），不定义发送语义。</para>
    /// <para>所有事件均在后台线程触发，业务更新 UI 必须自行 Invoke/Dispatcher，本类不切换同步上下文。</para>
    /// </remarks>
    public abstract class ConnectionBase : IComm
    {
        /// <summary>保护 _state 读写的同步对象</summary>
        private readonly object _stateLock = new object();

        /// <summary>打开/关闭互斥，避免并发 OpenAsync/CloseAsync 交叉</summary>
        private readonly SemaphoreSlim _lifecycleLock = new SemaphoreSlim(1, 1);

        /// <summary>接收循环的生命周期令牌源，打开时创建、关闭时取消并释放</summary>
        private CancellationTokenSource _lifetimeCts;

        /// <summary>当前状态，读写均需持有 _stateLock</summary>
        private CommState _state = CommState.Closed;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>本实例日志器，懒创建，分类取实际类型名</summary>
        private ILogger _logger;

        /// <summary>创建通信实例</summary>
        /// <param name="name">实例名，用于日志与异常消息；为空时取类型名</param>
        protected ConnectionBase(string name)
        {
            Name = string.IsNullOrWhiteSpace(name) ? GetType().Name : name;
        }

        /// <summary>实例名，用于日志与异常消息</summary>
        public string Name { get; private set; }

        /// <summary>本实例日志器，分类为实际类型名，便于宿主按类型过滤</summary>
        protected ILogger Logger
        {
            get { return _logger ?? (_logger = Log.For(GetType())); }
        }

        /// <summary>当前状态</summary>
        public CommState State
        {
            get { lock (_stateLock) { return _state; } }
        }

        /// <summary>是否处于可收发状态</summary>
        public bool IsOpen
        {
            get { return State == CommState.Open; }
        }

        /// <summary>是否已释放</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _disposed) != 0; }
        }

        /// <summary>
        /// 接收循环的生命周期令牌，关闭时取消。
        /// 与 <see cref="OpenAsync"/> 的取消令牌严格区分：前者约束接收循环，后者只约束打开动作。
        /// </summary>
        protected CancellationToken LifetimeToken
        {
            get
            {
                CancellationTokenSource cts = _lifetimeCts;
                return cts != null ? cts.Token : CancellationToken.None;
            }
        }

        /// <summary>状态变化时触发，参数为新状态</summary>
        public event EventHandler<CommState> StateChanged;

        /// <summary>发生错误时触发</summary>
        public event EventHandler<CommErrorEventArgs> ErrorOccurred;

        /// <summary>
        /// 打开通信：先置 Opening，再调子类 OpenCoreAsync，成功后置 Open。
        /// </summary>
        /// <param name="ct">只约束本次打开动作，不影响接收循环</param>
        /// <returns>打开动作完成的 Task</returns>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        /// <exception cref="OperationCanceledException">打开动作被取消，状态回到 Closed</exception>
        public async Task OpenAsync(CancellationToken ct = default(CancellationToken))
        {
            ThrowIfDisposed();

            await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (State == CommState.Open) return;

                SetState(CommState.Opening);
                ResetLifetimeCts();

                try
                {
                    await OpenCoreAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    DisposeLifetimeCts();
                    SetState(CommState.Closed);
                    throw;
                }
                catch (Exception ex)
                {
                    DisposeLifetimeCts();
                    SetState(CommState.Faulted);
                    RaiseError(ex);
                    throw;
                }

                // 打开过程中连接可能已被对端关闭，此时不再强行置 Open
                if (State == CommState.Opening) SetState(CommState.Open);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        /// <summary>
        /// 关闭通信：取消生命周期令牌，再调子类 CloseCoreAsync，最后置 Closed。
        /// 关闭过程中的异常经 <see cref="ErrorOccurred"/> 上报而不外抛。
        /// </summary>
        /// <returns>关闭动作完成的 Task</returns>
        public async Task CloseAsync()
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (State == CommState.Closed)
                {
                    DisposeLifetimeCts();
                    return;
                }

                CancelLifetime();

                try
                {
                    await CloseCoreAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                }
                finally
                {
                    DisposeLifetimeCts();
                    SetState(CommState.Closed);
                }
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }

        /// <summary>子类实现：执行打开动作（连接、绑定、创建客户端等）</summary>
        /// <param name="ct">只约束本次打开动作</param>
        /// <returns>打开动作完成的 Task</returns>
        protected abstract Task OpenCoreAsync(CancellationToken ct);

        /// <summary>子类实现：执行关闭动作并释放底层资源</summary>
        /// <returns>关闭动作完成的 Task</returns>
        protected abstract Task CloseCoreAsync();

        /// <summary>供子类上报错误，无订阅者时降级为警告日志</summary>
        /// <param name="ex">待上报异常</param>
        protected void RaiseError(Exception ex)
        {
            EventHandler<CommErrorEventArgs> handler = ErrorOccurred;
            if (handler == null)
            {
                Logger.Warn(ex, "{0} 异常未被处理", Name);
                return;
            }

            try
            {
                handler(this, new CommErrorEventArgs(ex));
            }
            catch (Exception inner)
            {
                Logger.Error(inner, "{0} 错误回调异常", Name);
            }
        }

        /// <summary>供子类切换状态，同值不重复触发；订阅者异常转投 <see cref="ErrorOccurred"/></summary>
        /// <param name="state">新状态</param>
        protected void SetState(CommState state)
        {
            lock (_stateLock)
            {
                if (_state == state) return;
                _state = state;
            }

            EventHandler<CommState> handler = StateChanged;
            if (handler == null) return;

            try
            {
                handler(this, state);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>
        /// 供"连接由外部建立"的子类（如服务端会话视图）直接把状态标记为 Open，
        /// 避免为已建立的连接再跑一次打开流程。
        /// </summary>
        protected void MarkEstablished()
        {
            if (_lifetimeCts == null) _lifetimeCts = new CancellationTokenSource();
            SetState(CommState.Open);
        }

        /// <summary>
        /// 接收循环意外退出时由子类调用，把状态打回 Closed，交上层决定是否重连。
        /// </summary>
        protected void OnConnectionLost()
        {
            CommState state = State;
            if (state == CommState.Open || state == CommState.Opening) SetState(CommState.Closed);
        }

        /// <summary>释放：先关闭通信，再释放生命周期令牌与子类资源，重复调用无副作用</summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>释放实现</summary>
        /// <param name="disposing">为 true 表示由 Dispose 调用</param>
        protected virtual void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (!disposing) return;

            try
            {
                CloseAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "{0} 释放时关闭异常", Name);
            }

            DisposeLifetimeCts();

            // 生命周期锁不显式释放：未访问 AvailableWaitHandle 时其不持有非托管资源，
            // 释放反而会让并发在途的 Release() 抛 ObjectDisposedException。
            DisposeCore();

            StateChanged = null;
            ErrorOccurred = null;
        }

        /// <summary>子类释放底层资源，由 <see cref="Dispose(bool)"/> 在关闭之后调用</summary>
        protected virtual void DisposeCore()
        {
        }

        /// <summary>未释放则抛异常，供子类在公开操作入口调用</summary>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        protected void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);
        }

        /// <summary>为本次打开创建新的生命周期令牌源，旧的先释放</summary>
        private void ResetLifetimeCts()
        {
            DisposeLifetimeCts();
            _lifetimeCts = new CancellationTokenSource();
        }

        /// <summary>取消生命周期令牌，令牌源不存在时忽略</summary>
        private void CancelLifetime()
        {
            CancellationTokenSource cts = _lifetimeCts;
            if (cts == null) return;

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>取消并释放生命周期令牌源</summary>
        private void DisposeLifetimeCts()
        {
            CancellationTokenSource cts = _lifetimeCts;
            _lifetimeCts = null;
            if (cts == null) return;

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
