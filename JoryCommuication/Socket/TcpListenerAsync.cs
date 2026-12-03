using System;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 异步TCP监听器，基于完成端口模式实现高性能连接监听
    /// 提供Start/AcceptAsync/Stop方法管理监听生命周期
    /// 实现IDisposable接口释放资源
    /// </summary>
    public sealed class TcpListenerAsync : IDisposable
    {
        #region 构造函数

        /// <summary>
        /// 通过本地端点初始化TcpListenerAsync
        /// </summary>
        /// <param name="localEP">本地监听端点（包含IP和端口）</param>
        /// <exception cref="ArgumentNullException">当localEP为null时抛出</exception>
        public TcpListenerAsync(IPEndPoint localEP)
        {
            if (localEP == null)
                throw new ArgumentNullException(nameof(localEP));

            LocalEndpoint = localEP;
            // 初始化监听Socket（IPv4、流式Socket、TCP协议）
            Server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            // 初始化异步参数并注册完成事件
            AsyncEventArgs = new SocketAsyncEventArgs();
            AsyncEventArgs.Completed += Server_Completed;
        }

        /// <summary>
        /// 通过IP地址和端口初始化TcpListenerAsync
        /// </summary>
        /// <param name="localaddr">本地监听IP地址</param>
        /// <param name="port">本地监听端口（0-65535）</param>
        /// <exception cref="ArgumentNullException">当localaddr为null时抛出</exception>
        /// <exception cref="ArgumentOutOfRangeException">当port超出有效范围时抛出</exception>
        public TcpListenerAsync(IPAddress localaddr, int port)
        {
            if (localaddr == null)
                throw new ArgumentNullException(nameof(localaddr));
            if (port < 0 || port > 0xffff)
                throw new ArgumentOutOfRangeException(nameof(port));

            LocalEndpoint = new IPEndPoint(localaddr, port);
            // 初始化监听Socket
            Server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            // 初始化异步参数并注册完成事件
            AsyncEventArgs = new SocketAsyncEventArgs();
            AsyncEventArgs.Completed += Server_Completed;
        }

        #endregion

        #region 公共属性

        /// <summary>
        /// 本地监听端点（IP和端口）
        /// </summary>
        public EndPoint LocalEndpoint { get; private set; }

        /// <summary>
        /// 监听Socket对象
        /// </summary>
        public Socket Server { get; private set; }

        /// <summary>
        /// 指示监听器是否处于活动状态（已启动并监听中）
        /// </summary>
        public bool Active { get; private set; }

        /// <summary>
        /// 是否独占地址使用（防止其他程序绑定到同一端口）
        /// 仅在未启动时可修改
        /// </summary>
        private bool m_ExclusiveAddressUse;
        public bool ExclusiveAddressUse
        {
            get { return m_ExclusiveAddressUse; }
            set
            {
                if (Active) return; // 已启动时不允许修改
                m_ExclusiveAddressUse = value;
                Server.ExclusiveAddressUse = value;
            }
        }

        #endregion

        #region 私有字段

        /// <summary>
        /// 异步接受连接的参数对象
        /// </summary>
        private SocketAsyncEventArgs AsyncEventArgs { get; set; }

        #endregion

        #region 公共方法

        /// <summary>
        /// 启动监听器，开始接受连接
        /// </summary>
        /// <param name="backlog">挂起连接队列的最大长度（默认int.MaxValue）</param>
        /// <exception cref="ArgumentOutOfRangeException">当backlog为负数或超出最大值时抛出</exception>
        public void Start(int backlog = 0x7FFFFFFF)
        {
            // 验证参数
            if (backlog < 0 || backlog > 0x7FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(backlog));

            // 若已启动则忽略
            if (Active)
            {
                Trace.TraceInformation("重复调用Start，已经在{0}侦听连接.", LocalEndpoint);
                return;
            }

            try
            {
                // 绑定到本地端点并开始监听
                Server.Bind(LocalEndpoint);
                Server.Listen(backlog);
                // 开始异步接受连接
                AcceptAsync();
            }
            catch (Exception ex)
            {
                Trace.TraceInformation("无法在{0}侦听连接.{1}", LocalEndpoint, ex.ToString());
                Stop(); // 启动失败时关闭
                return;
            }

            Active = true;
            Trace.TraceInformation("开始在{0}侦听连接...", LocalEndpoint);
        }

        /// <summary>
        /// 停止监听器，关闭监听Socket
        /// </summary>
        public void Stop()
        {
            if (!Active)
                return;

            Trace.TraceInformation("在{0}侦听开始关闭...", LocalEndpoint);
            if (Server != null)
            {
                try
                {
                    Server.Close(); // 关闭Socket（释放资源）
                }
                catch (Exception ex)
                {
                    Trace.TraceError("在{0}侦听关闭Socket异常：{1}", LocalEndpoint, ex.ToString());
                }
            }

            // 重置状态并重新创建Socket（支持再次Start）
            Active = false;
            Server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (ExclusiveAddressUse)
                Server.ExclusiveAddressUse = true;
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 异步接受连接
        /// </summary>
        private void AcceptAsync()
        {
            // 清除上一次接受的Socket
            AsyncEventArgs.AcceptSocket = null;

            try
            {
                // 发起异步接受连接
                // 若操作同步完成（返回false），则直接处理
                if (!Server.AcceptAsync(AsyncEventArgs))
                {
                    ProcessAccept(AsyncEventArgs);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError("在{0}侦听终端连接异常：{1}", LocalEndpoint, ex.ToString());
            }
        }

        /// <summary>
        /// 异步操作完成事件处理函数
        /// </summary>
        private void Server_Completed(object sender, SocketAsyncEventArgs e)
        {
            switch (e.LastOperation)
            {
                case SocketAsyncOperation.Accept:
                    // 处理接受连接结果
                    ProcessAccept(e);
                    break;
                default:
                    // 忽略其他操作类型
                    break;
            }
        }

        /// <summary>
        /// 处理接受连接的结果
        /// </summary>
        private void ProcessAccept(SocketAsyncEventArgs e)
        {
            if (e.SocketError == SocketError.Success)
            {
                try
                {
                    // 触发连接接受事件（传递新连接的Socket）
                    SocketAccepted?.Invoke(e.AcceptSocket);
                }
                catch (Exception ex)
                {
                    Trace.TraceError("在端口{0}创建TCP会话异常:{1}", LocalEndpoint, ex.ToString());
                }

                // 继续接受下一个连接
                AcceptAsync();
            }
            else
            {
                // 接受连接失败
                Trace.TraceError("在{0}侦听停止,SocketError:{1}", LocalEndpoint, e.SocketError);
                if (Active)
                {
                    // 若仍处于活动状态，重启监听器
                    Stop();
                    Start();
                }
            }
        }

        #endregion

        #region 公共事件

        /// <summary>
        /// 接收到新连接时触发
        /// 事件参数为新连接的Socket对象
        /// </summary>
        public event Action<Socket> SocketAccepted;

        #endregion

        #region IDisposable实现

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            // 清理事件订阅
            SocketAccepted = null;
            // 停止监听
            Stop();
        }

        #endregion
    }
}