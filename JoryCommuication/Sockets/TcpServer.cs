using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Logging;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 异步 TCP 服务端：监听、接收连接、创建 TcpSession 并跟踪会话生命周期。
    /// 会话使用服务端共享的缓冲区对象池，连接断开后自动释放。
    /// </summary>
    public sealed class TcpServer : IDisposable, ISocketOperationOwner
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(TcpServer));

        /// <summary>接受连接意外中断后重新启动接收循环的延迟，毫秒</summary>
        private const int RestartDelay = 200;

        /// <summary>保护监听套接字与活动标记的同步对象</summary>
        private readonly object _sync = new object();

        /// <summary>活动会话表，键为会话 Id，关闭时移除</summary>
        private readonly ConcurrentDictionary<Guid, TcpSession> _sessions = new ConcurrentDictionary<Guid, TcpSession>();

        /// <summary>会话对应的分包器，由服务端创建并随会话关闭释放</summary>
        private readonly ConcurrentDictionary<Guid, IPacketReader> _sessionReaders = new ConcurrentDictionary<Guid, IPacketReader>();

        /// <summary>监听中断后的重启定时器，单次触发</summary>
        private readonly Timer _restartTimer;

        /// <summary>共享缓冲区对象池，首次 Start 时按 ReceiveBufferSize 创建</summary>
        private SocketAsyncEventArgsPool _pool;

        /// <summary>监听套接字，停止监听时置空并关闭</summary>
        private Socket _listener;

        /// <summary>接收循环运行标记，1 表示已有 AcceptAsync 在途或正在循环内</summary>
        private int _acceptActive;

        /// <summary>活动标记，0 为已停止、1 为监听中</summary>
        private int _active;

        /// <summary>释放标记，0 为可用、1 为已释放</summary>
        private int _disposed;

        /// <summary>以监听端点创建服务端实例</summary>
        /// <param name="localEndPoint">监听端点，端口传 0 由系统分配</param>
        /// <exception cref="ArgumentNullException"><paramref name="localEndPoint"/> 为 null</exception>
        public TcpServer(IPEndPoint localEndPoint)
        {
            if (localEndPoint == null) throw new ArgumentNullException(nameof(localEndPoint));

            LocalEndPoint = localEndPoint;
            _restartTimer = new Timer(OnRestartTimer, null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>以地址与端口创建服务端实例</summary>
        /// <param name="address">监听地址</param>
        /// <param name="port">监听端口，0 由系统分配</param>
        /// <exception cref="ArgumentNullException"><paramref name="address"/> 为 null</exception>
        public TcpServer(IPAddress address, int port)
            : this(new IPEndPoint(address ?? throw new ArgumentNullException(nameof(address)), port))
        {
        }

        /// <summary>实际监听端点，端口传 0 时在 Start 后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint { get; private set; }

        /// <summary>是否处于监听状态</summary>
        public bool IsActive => Volatile.Read(ref _active) != 0;

        /// <summary>监听队列长度，默认 512</summary>
        public int Backlog { get; set; } = 512;

        /// <summary>单次接收缓冲区字节数，需在 Start 之前设置</summary>
        public int ReceiveBufferSize { get; set; } = TcpSession.DefaultReceiveBufferSize;

        /// <summary>是否禁用 Nagle 算法</summary>
        public bool NoDelay { get; set; } = true;

        /// <summary>是否独占端口，需在 Start 之前设置</summary>
        public bool ExclusiveAddressUse { get; set; }

        /// <summary>每个新连接的分包器工厂，为 null 时不分包</summary>
        public Func<IPacketReader> PacketReaderFactory { get; set; }

        /// <summary>当前活动会话快照</summary>
        public IReadOnlyCollection<TcpSession> Sessions
        {
            get
            {
                var snapshot = new List<TcpSession>(_sessions.Count);
                foreach (var pair in _sessions) snapshot.Add(pair.Value);
                return snapshot;
            }
        }

        /// <summary>当前活动会话数量</summary>
        public int SessionCount => _sessions.Count;

        /// <summary>新连接已建立并创建会话，订阅者可在此挂接事件；无订阅者时会话被立即关闭</summary>
        public event Action<TcpServer, TcpSession> SessionAccepted;

        /// <summary>接受连接失败</summary>
        public event Action<TcpServer, SocketError> AcceptFailed;

        /// <summary>服务端或会话的未处理异常</summary>
        public event Action<TcpServer, Exception> Error;

        /// <summary>
        /// 开始监听。失败时抛出异常（端口占用等），不触发 Error 事件。
        /// </summary>
        /// <exception cref="ObjectDisposedException">实例已释放</exception>
        /// <exception cref="SocketException">绑定或监听失败</exception>
        public void Start()
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);

            lock (_sync)
            {
                if (_active != 0) return;

                if (_pool == null) _pool = new SocketAsyncEventArgsPool(ReceiveBufferSize, 64);

                var listener = new Socket(LocalEndPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    if (ExclusiveAddressUse) listener.ExclusiveAddressUse = true;
                    listener.Bind(LocalEndPoint);
                    listener.Listen(Backlog);
                }
                catch (Exception)
                {
                    SafeClose(listener);
                    throw;
                }

                _listener = listener;
                LocalEndPoint = (IPEndPoint)listener.LocalEndPoint;
                Volatile.Write(ref _active, 1);
            }

            _log.Info("TCP 服务端已开始监听：{0}", LocalEndPoint);
            AcceptLoop();
        }

        /// <summary>停止监听并关闭所有会话</summary>
        public void Stop()
        {
            Socket listener;

            lock (_sync)
            {
                Volatile.Write(ref _active, 0);
                listener = _listener;
                _listener = null;
            }

            TryStopTimer(_restartTimer);
            SafeClose(listener);

            var snapshot = new List<TcpSession>(_sessions.Values);
            foreach (TcpSession session in snapshot)
            {
                session.Close();
            }

            _log.Info("TCP 服务端已停止监听：{0}", LocalEndPoint);
        }

        /// <summary>停止监听、释放全部会话分包器与共享缓冲区池，重复调用无副作用</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _restartTimer.Dispose();
            Stop();

            foreach (var pair in _sessionReaders)
            {
                pair.Value?.Dispose();
            }
            _sessionReaders.Clear();

            SessionAccepted = null;
            AcceptFailed = null;
            Error = null;

            if (_pool != null)
            {
                // 不置空：Dispose 后仍可能有在途 Accept 完成回调需要归还对象
                _pool.Dispose();
            }
        }

        /// <summary>
        /// 接受完成回调：处理连接后决定继续接收或按需重启。
        /// 非 Accept 操作（如会话池误用）直接归还参数。
        /// </summary>
        /// <param name="args">已完成的接受参数对象</param>
        void ISocketOperationOwner.OnSocketOperationCompleted(SocketAsyncEventArgs args)
        {
            if (args.LastOperation != SocketAsyncOperation.Accept)
            {
                _pool.Return(args);
                return;
            }

            bool keepRunning = ProcessAccept(args);
            _pool.Return(args);

            if (!keepRunning)
            {
                ScheduleRestart();
                return;
            }

            if (IsActive) AcceptLoop();
        }

        /// <summary>
        /// 接受驱动循环：租赁无缓冲区参数、提交 AcceptAsync，同步完成则就地处理并继续。
        /// 异步挂起时退出，由完成回调续接；_acceptActive 保证同一时刻只有一个在途接受。
        /// </summary>
        private void AcceptLoop()
        {
            if (Interlocked.CompareExchange(ref _acceptActive, 1, 0) != 0) return;

            try
            {
                while (IsActive)
                {
                    SocketAsyncEventArgs args;
                    try
                    {
                        args = _pool.RentWithoutBuffer(this);
                    }
                    catch (Exception ex)
                    {
                        RaiseError(ex);
                        return;
                    }

                    bool pending;
                    try
                    {
                        pending = _listener.AcceptAsync(args);
                    }
                    catch (ObjectDisposedException)
                    {
                        _pool.Return(args);
                        return;
                    }
                    catch (Exception ex)
                    {
                        _pool.Return(args);
                        RaiseError(ex);
                        ScheduleRestart();
                        return;
                    }

                    if (pending) return;

                    bool keepRunning = ProcessAccept(args);
                    _pool.Return(args);
                    if (!keepRunning)
                    {
                        ScheduleRestart();
                        return;
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _acceptActive, 0);
            }
        }

        /// <summary>处理一次接受结果：成功后移交套接字，失败则关闭并上报错误码</summary>
        /// <param name="args">已完成的接受参数对象</param>
        /// <returns>可继续接受下一个连接时为 true</returns>
        private bool ProcessAccept(SocketAsyncEventArgs args)
        {
            Socket socket = args.AcceptSocket;
            args.AcceptSocket = null;

            if (args.SocketError != SocketError.Success || socket == null)
            {
                SafeClose(socket);
                RaiseAcceptFailed(args.SocketError);
                return false;
            }

            AcceptSession(socket);
            return true;
        }

        /// <summary>
        /// 为已接受的套接字创建会话并交予订阅者，随后启动接收循环。
        /// 无订阅者或构造/回调异常时关闭套接字（以及已创建的分包器），避免句柄泄漏。
        /// </summary>
        /// <param name="socket">已接受的套接字，所有权转移给会话</param>
        private void AcceptSession(Socket socket)
        {
            var handler = SessionAccepted;
            if (handler == null)
            {
                SafeClose(socket);
                return;
            }

            IPacketReader reader = null;
            TcpSession session;

            try
            {
                if (PacketReaderFactory != null) reader = PacketReaderFactory();
                session = new TcpSession(socket, _pool, reader, ReceiveBufferSize, NoDelay);
            }
            catch (Exception ex)
            {
                SafeClose(socket);
                reader?.Dispose();
                RaiseError(ex);
                return;
            }

            session.Closed += OnSessionClosed;
            session.Error += OnSessionError;
            _sessions[session.Id] = session;
            if (reader != null) _sessionReaders[session.Id] = reader;

            try
            {
                handler(this, session);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
                session.Dispose();
                return;
            }

            session.Start();
        }

        /// <summary>会话关闭处理：退订事件、从活动表移除、释放分包器与会话</summary>
        /// <param name="session">已关闭的会话</param>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            session.Closed -= OnSessionClosed;
            session.Error -= OnSessionError;
            _sessions.TryRemove(session.Id, out _);

            IPacketReader reader;
            if (_sessionReaders.TryRemove(session.Id, out reader) && reader != null)
            {
                reader.Dispose();
            }

            session.Dispose();
        }

        /// <summary>会话错误转发到服务端 Error 事件</summary>
        /// <param name="session">出错会话</param>
        /// <param name="exception">待上报异常</param>
        private void OnSessionError(TcpSession session, Exception exception)
        {
            RaiseError(exception);
        }

        /// <summary>安排一次延迟重启，仅在监听中且未释放时生效</summary>
        private void ScheduleRestart()
        {
            lock (_sync)
            {
                if (_active == 0 || _disposed != 0) return;
            }

            _restartTimer.Change(RestartDelay, Timeout.Infinite);
        }

        /// <summary>重启定时器回调，重新进入接受循环</summary>
        /// <param name="state">未使用</param>
        private void OnRestartTimer(object state)
        {
            lock (_sync)
            {
                if (_active == 0 || _disposed != 0) return;
            }

            AcceptLoop();
        }

        /// <summary>触发接受失败事件；无订阅者时仅记录警告</summary>
        /// <param name="error">套接字错误码</param>
        private void RaiseAcceptFailed(SocketError error)
        {
            _log.Warn("接受连接失败：{0}", error);

            var handler = AcceptFailed;
            if (handler == null) return;

            try
            {
                handler(this, error);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "接受连接失败回调异常");
            }
        }

        /// <summary>记录异常并触发 Error 事件，回调自身异常仅写错误日志</summary>
        /// <param name="exception">待上报异常</param>
        private void RaiseError(Exception exception)
        {
            _log.Error(exception, "TCP 服务端异常");

            var handler = Error;
            if (handler == null) return;

            try
            {
                handler(this, exception);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "错误回调异常");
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
        private static void SafeClose(Socket socket)
        {
            if (socket == null) return;

            try
            {
                socket.Close();
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "关闭监听 Socket 异常");
            }
        }
    }
}
