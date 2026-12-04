using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Sockets;

namespace Jory.Communication
{
    /// <summary>
    /// TCP 服务端通信：负责绑定监听、接受连接，并把每个接入连接暴露为 <see cref="TcpSessionComm"/>。
    /// </summary>
    /// <remarks>
    /// <para>服务端本身没有"单一对端"，因此 <see cref="CommBase.SendAsync"/> 不支持，群发请用 <see cref="Broadcast"/>。</para>
    /// <para>内部委托现有 <see cref="TcpServer"/>（SAEA 接受循环 + 共享缓冲区池），会话生命周期仍由服务端管理。</para>
    /// </remarks>
    public sealed class TcpServerComm : CommBase
    {
        /// <summary>委托的现有服务端内核</summary>
        private readonly TcpServer _inner;

        /// <summary>活动会话视图表，键为会话 Id，会话关闭时移除</summary>
        private readonly ConcurrentDictionary<Guid, TcpSessionComm> _views =
            new ConcurrentDictionary<Guid, TcpSessionComm>();

        /// <summary>以监听端点创建服务端通信</summary>
        /// <param name="localEndPoint">监听端点，端口传 0 由系统分配</param>
        /// <param name="name">实例名，为空时取 "TCP 服务端 端点"</param>
        /// <exception cref="ArgumentNullException"><paramref name="localEndPoint"/> 为 null</exception>
        public TcpServerComm(IPEndPoint localEndPoint, string name = null)
            : base(name ?? ("TCP 服务端 " + localEndPoint))
        {
            if (localEndPoint == null) throw new ArgumentNullException("localEndPoint");

            _inner = new TcpServer(localEndPoint);
            _inner.SessionAccepted += OnInnerSessionAccepted;
            _inner.AcceptFailed += OnInnerAcceptFailed;
            _inner.Error += OnInnerError;
        }

        /// <summary>实际监听端点，端口传 0 时在打开后回填系统分配的端口</summary>
        public IPEndPoint LocalEndPoint
        {
            get { return _inner.LocalEndPoint; }
        }

        /// <summary>当前活动会话数量</summary>
        public int SessionCount
        {
            get { return _inner.SessionCount; }
        }

        /// <summary>当前活动会话快照</summary>
        public IReadOnlyCollection<TcpSession> Sessions
        {
            get { return _inner.Sessions; }
        }

        /// <summary>监听队列长度，默认 512，需在打开之前设置</summary>
        public int Backlog
        {
            get { return _inner.Backlog; }
            set { _inner.Backlog = value; }
        }

        /// <summary>单次接收缓冲区字节数，需在打开之前设置</summary>
        public int ReceiveBufferSize
        {
            get { return _inner.ReceiveBufferSize; }
            set { _inner.ReceiveBufferSize = value; }
        }

        /// <summary>是否禁用 Nagle 算法，需在打开之前设置</summary>
        public bool NoDelay
        {
            get { return _inner.NoDelay; }
            set { _inner.NoDelay = value; }
        }

        /// <summary>是否独占端口，需在打开之前设置</summary>
        public bool ExclusiveAddressUse
        {
            get { return _inner.ExclusiveAddressUse; }
            set { _inner.ExclusiveAddressUse = value; }
        }

        /// <summary>每个新连接的分包器工厂，为 null 时不分包</summary>
        public Func<IPacketReader> PacketReaderFactory
        {
            get { return _inner.PacketReaderFactory; }
            set { _inner.PacketReaderFactory = value; }
        }

        /// <summary>新连接已建立并创建会话视图时触发；无订阅者时会话被立即关闭</summary>
        public event EventHandler<TcpSessionComm> SessionAccepted;

        /// <summary>接受连接失败时触发，通常为瞬时错误，服务端会自动重启接受循环</summary>
        public event EventHandler<SocketError> AcceptFailed;

        /// <summary>绑定并开始监听</summary>
        /// <param name="ct">未使用，绑定与监听为同步动作</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="SocketException">绑定或监听失败（端口占用、无权限等）</exception>
        protected override Task OpenCoreAsync(CancellationToken ct)
        {
            _inner.Start();
            return Task.FromResult(true);
        }

        /// <summary>停止监听、关闭全部会话并释放会话视图</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            _inner.Stop();
            DisposeViews();
            return Task.FromResult(true);
        }

        /// <summary>服务端没有单一对端，统一发送入口不支持</summary>
        /// <param name="data">未使用</param>
        /// <param name="ct">未使用</param>
        /// <returns>不会正常返回</returns>
        /// <exception cref="NotSupportedException">总是抛出，请改用 <see cref="Broadcast"/> 或会话级发送</exception>
        protected override Task SendCoreAsync(byte[] data, CancellationToken ct)
        {
            throw new NotSupportedException(
                Name + " 是服务端，没有单一对端；群发请用 Broadcast，单播请对 TcpSessionComm 调用 SendAsync。");
        }

        /// <summary>向全部活动会话广播一段数据</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <returns>成功入队的会话数量</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="InvalidOperationException">服务端未打开</exception>
        public int Broadcast(byte[] data)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法广播。");

            int count = 0;
            foreach (TcpSession session in _inner.Sessions)
            {
                if (session.Send(data)) count++;
            }

            return count;
        }

        /// <summary>向全部活动会话广播一段数据（异步包装，语义同为"已受理"）</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="ct">未使用</param>
        /// <returns>成功入队的会话数量</returns>
        public Task<int> BroadcastAsync(byte[] data, CancellationToken ct = default(CancellationToken))
        {
            return Task.FromResult(Broadcast(data));
        }

        /// <summary>退订内核事件并释放服务端与全部会话视图</summary>
        protected override void DisposeCore()
        {
            _inner.SessionAccepted -= OnInnerSessionAccepted;
            _inner.AcceptFailed -= OnInnerAcceptFailed;
            _inner.Error -= OnInnerError;

            DisposeViews();
            _inner.Dispose();

            SessionAccepted = null;
            AcceptFailed = null;
        }

        /// <summary>把内核会话包装成统一契约视图并交予订阅者</summary>
        /// <param name="server">来源服务端</param>
        /// <param name="session">已建立的会话</param>
        private void OnInnerSessionAccepted(TcpServer server, TcpSession session)
        {
            EventHandler<TcpSessionComm> handler = SessionAccepted;
            if (handler == null)
            {
                // 无订阅者时不保留会话，保持"不接受即关闭"的既有语义，避免句柄泄漏
                session.Close();
                return;
            }

            EndPoint remote = session.RemoteEndPoint;
            var view = new TcpSessionComm(session, Name + " / " + (remote != null ? remote.ToString() : "会话"));

            _views[session.Id] = view;
            view.StateChanged += OnViewStateChanged;

            try
            {
                handler(this, view);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
                view.Dispose();
            }
        }

        /// <summary>会话视图跌回 Closed 时从活动表移除，避免表无限增长</summary>
        /// <param name="sender">状态变化的会话视图</param>
        /// <param name="state">新状态</param>
        private void OnViewStateChanged(object sender, CommState state)
        {
            if (state != CommState.Closed) return;

            var view = sender as TcpSessionComm;
            if (view == null) return;

            TcpSessionComm removed;
            if (_views.TryRemove(view.SessionId, out removed)) removed.StateChanged -= OnViewStateChanged;
        }

        /// <summary>关闭并移除全部会话视图</summary>
        private void DisposeViews()
        {
            foreach (KeyValuePair<Guid, TcpSessionComm> pair in _views)
            {
                TcpSessionComm view;
                if (!_views.TryRemove(pair.Key, out view)) continue;

                view.StateChanged -= OnViewStateChanged;
                try
                {
                    view.Dispose();
                }
                catch (Exception ex)
                {
                    RaiseError(ex);
                }
            }
        }

        /// <summary>转发接受失败</summary>
        /// <param name="server">来源服务端</param>
        /// <param name="error">套接字错误码</param>
        private void OnInnerAcceptFailed(TcpServer server, SocketError error)
        {
            EventHandler<SocketError> handler = AcceptFailed;
            if (handler == null) return;

            try
            {
                handler(this, error);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>服务端或会话异常转发到 ErrorOccurred</summary>
        /// <param name="server">来源服务端</param>
        /// <param name="exception">待上报异常</param>
        private void OnInnerError(TcpServer server, Exception exception)
        {
            RaiseError(exception);
        }
    }
}
