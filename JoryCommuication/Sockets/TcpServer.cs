using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 异步 TCP 服务端：监听、接收连接、创建 TcpSession 并跟踪会话生命周期。
    /// 会话使用服务端共享的缓冲区对象池，连接断开后自动释放。
    /// </summary>
    public sealed class TcpServer : IDisposable, ISocketOperationOwner
    {
        private const int RestartDelay = 200;

        private readonly object _sync = new object();
        private readonly ConcurrentDictionary<Guid, TcpSession> _sessions = new ConcurrentDictionary<Guid, TcpSession>();
        private readonly ConcurrentDictionary<Guid, IPacketReader> _sessionReaders = new ConcurrentDictionary<Guid, IPacketReader>();
        private readonly Timer _restartTimer;

        private SocketAsyncEventArgsPool _pool;
        private Socket _listener;
        private int _acceptActive;
        private int _active;
        private int _disposed;

        public TcpServer(IPEndPoint localEndPoint)
        {
            if (localEndPoint == null) throw new ArgumentNullException(nameof(localEndPoint));

            LocalEndPoint = localEndPoint;
            _restartTimer = new Timer(OnRestartTimer, null, Timeout.Infinite, Timeout.Infinite);
        }

        public TcpServer(IPAddress address, int port)
            : this(new IPEndPoint(address ?? throw new ArgumentNullException(nameof(address)), port))
        {
        }

        /// <summary>实际监听端点，端口传 0 时在 Start 后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint { get; private set; }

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

        public int SessionCount => _sessions.Count;

        /// <summary>新连接已建立并创建会话，订阅者可在此挂接事件；无订阅者时会话被立即关闭</summary>
        public event Action<TcpServer, TcpSession> SessionAccepted;

        /// <summary>接受连接失败</summary>
        public event Action<TcpServer, SocketError> AcceptFailed;

        public event Action<TcpServer, Exception> Error;

        /// <summary>
        /// 开始监听。失败时抛出异常（端口占用等），不触发 Error 事件。
        /// </summary>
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

            Trace.TraceInformation("TCP 服务端已开始监听：{0}", LocalEndPoint);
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

            Trace.TraceInformation("TCP 服务端已停止监听：{0}", LocalEndPoint);
        }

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

        private void OnSessionError(TcpSession session, Exception exception)
        {
            RaiseError(exception);
        }

        private void ScheduleRestart()
        {
            lock (_sync)
            {
                if (_active == 0 || _disposed != 0) return;
            }

            _restartTimer.Change(RestartDelay, Timeout.Infinite);
        }

        private void OnRestartTimer(object state)
        {
            lock (_sync)
            {
                if (_active == 0 || _disposed != 0) return;
            }

            AcceptLoop();
        }

        private void RaiseAcceptFailed(SocketError error)
        {
            Trace.TraceWarning("接受连接失败：{0}", error);

            var handler = AcceptFailed;
            if (handler == null) return;

            try
            {
                handler(this, error);
            }
            catch (Exception ex)
            {
                Trace.TraceError("接受连接失败回调异常：{0}", ex);
            }
        }

        private void RaiseError(Exception exception)
        {
            Trace.TraceError("TCP 服务端异常：{0}", exception);

            var handler = Error;
            if (handler == null) return;

            try
            {
                handler(this, exception);
            }
            catch (Exception ex)
            {
                Trace.TraceError("错误回调异常：{0}", ex);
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

        private static void SafeClose(Socket socket)
        {
            if (socket == null) return;

            try
            {
                socket.Close();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("关闭监听 Socket 异常：{0}", ex.Message);
            }
        }
    }
}
