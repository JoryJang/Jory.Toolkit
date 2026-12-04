using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication.Sockets;

namespace Jory.Communication
{
    /// <summary>
    /// 服务端接入会话的统一视图：把一个已建立的 <see cref="TcpSession"/> 暴露为 <see cref="CommBase"/>。
    /// </summary>
    /// <remarks>
    /// <para>会话在创建时已建立，因此状态初始即为 Open；<see cref="CommBase.OpenAsync"/> 为幂等的空动作。</para>
    /// <para>底层 <see cref="TcpSession"/> 的所有权归 <see cref="TcpServer"/>，本类只做契约映射，不释放会话。</para>
    /// </remarks>
    public sealed class TcpSessionComm : CommBase
    {
        /// <summary>被包装的会话，所有权属于服务端</summary>
        private readonly TcpSession _session;

        /// <summary>对端描述，创建时固定，避免会话关闭后取不到端点</summary>
        private readonly string _remote;

        /// <summary>由服务端在接入连接时创建会话视图</summary>
        /// <param name="session">已建立的会话</param>
        /// <param name="name">实例名</param>
        /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 null</exception>
        internal TcpSessionComm(TcpSession session, string name)
            : base(name)
        {
            if (session == null) throw new ArgumentNullException("session");

            _session = session;
            _remote = session.RemoteEndPoint != null ? session.RemoteEndPoint.ToString() : null;

            _session.DataReceived += OnSessionDataReceived;
            _session.PacketsReceived += OnSessionPacketsReceived;
            _session.Closed += OnSessionClosed;
            _session.Error += OnSessionError;

            MarkEstablished();
        }

        /// <summary>底层会话，仅用于查询会话 Id、活动时间等高级信息</summary>
        public TcpSession Session
        {
            get { return _session; }
        }

        /// <summary>对端端点</summary>
        public EndPoint RemoteEndPoint
        {
            get { return _session.RemoteEndPoint; }
        }

        /// <summary>会话 Id</summary>
        public Guid SessionId
        {
            get { return _session.Id; }
        }

        /// <summary>当前会话使用的分包器，未配置时为 null</summary>
        public IPacketReader PacketReader
        {
            get { return _session.PacketReader; }
        }

        /// <summary>分包器解析出一个及以上完整包时触发（粘包分帧仍归上层，不进基类契约）</summary>
        public event EventHandler<SessionPacketsEventArgs> PacketsReceived;

        /// <summary>会话已建立，无需再做打开动作</summary>
        /// <param name="ct">未使用</param>
        /// <returns>已完成的 Task</returns>
        protected override Task OpenCoreAsync(CancellationToken ct)
        {
            return Task.FromResult(true);
        }

        /// <summary>关闭底层会话，随后由服务端完成会话表清理与释放</summary>
        /// <returns>已完成的 Task</returns>
        protected override Task CloseCoreAsync()
        {
            _session.Close();
            return Task.FromResult(true);
        }

        /// <summary>把数据交给会话入队</summary>
        /// <param name="data">待发送负载</param>
        /// <param name="ct">未使用，会话发送为入队模型</param>
        /// <returns>已完成的 Task</returns>
        /// <exception cref="InvalidOperationException">会话已关闭</exception>
        protected override Task SendCoreAsync(byte[] data, CancellationToken ct)
        {
            if (!_session.Send(data)) throw new InvalidOperationException(Name + " 会话已关闭，无法发送。");
            return Task.FromResult(true);
        }

        /// <summary>退订会话事件，不释放会话（所有权在服务端）</summary>
        protected override void DisposeCore()
        {
            _session.DataReceived -= OnSessionDataReceived;
            _session.PacketsReceived -= OnSessionPacketsReceived;
            _session.Closed -= OnSessionClosed;
            _session.Error -= OnSessionError;
            PacketsReceived = null;
        }

        /// <summary>转发原始数据块，来源固定为对端端点</summary>
        /// <param name="session">来源会话</param>
        /// <param name="data">本次接收的数据副本</param>
        private void OnSessionDataReceived(TcpSession session, byte[] data)
        {
            RaiseData(data, _remote);
        }

        /// <summary>转发分包结果</summary>
        /// <param name="session">来源会话</param>
        /// <param name="packets">本次解析出的完整包</param>
        private void OnSessionPacketsReceived(TcpSession session, IList<byte[]> packets)
        {
            EventHandler<SessionPacketsEventArgs> handler = PacketsReceived;
            if (handler == null) return;

            try
            {
                handler(this, new SessionPacketsEventArgs(packets, _remote));
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>会话关闭：把状态打回 Closed，交上层决定后续处理</summary>
        /// <param name="session">已关闭会话</param>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
        private void OnSessionClosed(TcpSession session, Exception reason)
        {
            OnConnectionLost();
        }

        /// <summary>会话异常转发到 ErrorOccurred</summary>
        /// <param name="session">出错会话</param>
        /// <param name="exception">待上报异常</param>
        private void OnSessionError(TcpSession session, Exception exception)
        {
            RaiseError(exception);
        }
    }

    /// <summary>
    /// 分包结果事件参数：一次接收可能解析出零个或多个完整包。
    /// </summary>
    public sealed class SessionPacketsEventArgs : EventArgs
    {
        /// <summary>创建分包结果事件参数</summary>
        /// <param name="packets">本次解析出的完整包</param>
        /// <param name="remote">来源描述</param>
        public SessionPacketsEventArgs(IList<byte[]> packets, string remote)
        {
            Packets = packets ?? new List<byte[]>();
            Remote = remote;
        }

        /// <summary>本次解析出的完整包，每个包为独立数组</summary>
        public IList<byte[]> Packets { get; private set; }

        /// <summary>来源描述，通常为对端端点</summary>
        public string Remote { get; private set; }
    }
}
