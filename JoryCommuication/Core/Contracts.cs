using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jory.Communication
{
    /// <summary>
    /// 所有通信类型的公共契约：生命周期、状态与错误上报。
    /// </summary>
    /// <remarks>
    /// 本接口刻意不包含任何发送方法：流式双工、数据报、请求响应、监听器的发送语义互不兼容，
    /// 由 <see cref="IStreamConnection"/>、<see cref="IDatagramChannel"/>、
    /// <see cref="IRequestResponseClient"/>、<see cref="IListener{TSession}"/> 分别定义。
    /// </remarks>
    public interface IComm : IDisposable
    {
        /// <summary>实例名，用于日志与异常消息</summary>
        string Name { get; }

        /// <summary>当前状态</summary>
        CommState State { get; }

        /// <summary>是否处于可收发状态（UDP 仅代表本地已绑定，不代表对端可达）</summary>
        bool IsOpen { get; }

        /// <summary>是否已释放</summary>
        bool IsDisposed { get; }

        /// <summary>打开通信</summary>
        /// <param name="ct">只约束本次打开动作</param>
        /// <returns>打开动作完成的 Task</returns>
        Task OpenAsync(CancellationToken ct = default(CancellationToken));

        /// <summary>关闭通信</summary>
        /// <returns>关闭动作完成的 Task</returns>
        Task CloseAsync();

        /// <summary>状态变化时触发，参数为新状态</summary>
        event EventHandler<CommState> StateChanged;

        /// <summary>发生错误时触发</summary>
        event EventHandler<CommErrorEventArgs> ErrorOccurred;
    }

    /// <summary>
    /// 流式双工连接契约：TCP 客户端、串口、服务端会话。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="SendAsync"/> 的完成语义是"已受理（入队）"而非"已送达"；
    /// 投递失败经 <see cref="IComm.ErrorOccurred"/> 与 <see cref="IComm.StateChanged"/> 上报。
    /// </para>
    /// <para>配置分包器后 <see cref="PacketsReceived"/> 提供完整帧；未配置时只触发 <see cref="DataReceived"/>。</para>
    /// </remarks>
    public interface IStreamConnection : IComm
    {
        /// <summary>发送数据，完成即表示已交给底层入队</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="ct">只约束本次发送动作</param>
        /// <returns>发送动作完成的 Task</returns>
        Task SendAsync(byte[] data, CancellationToken ct = default(CancellationToken));

        /// <summary>收到原始数据块时触发</summary>
        event EventHandler<DataReceivedEventArgs> DataReceived;

        /// <summary>分包器解析出一个及以上完整包时触发</summary>
        event EventHandler<SessionPacketsEventArgs> PacketsReceived;
    }

    /// <summary>
    /// 监听器契约：只负责接受连接与群发，不继承"单一对端发送"语义。
    /// </summary>
    /// <typeparam name="TSession">接入会话类型</typeparam>
    public interface IListener<TSession> : IComm
        where TSession : IStreamConnection
    {
        /// <summary>当前活动会话数量</summary>
        int SessionCount { get; }

        /// <summary>当前活动会话快照</summary>
        IReadOnlyCollection<TSession> Sessions { get; }

        /// <summary>向全部活动会话广播一段数据</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <returns>成功入队的会话数量</returns>
        int Broadcast(byte[] data);

        /// <summary>新连接已建立并创建会话视图时触发；无订阅者时会话被立即关闭</summary>
        event EventHandler<TSession> SessionAccepted;
    }

    /// <summary>
    /// 数据报通道契约：一个类型覆盖服务端、客户端、广播/组播。
    /// </summary>
    public interface IDatagramChannel : IComm
    {
        /// <summary>把数据报发给指定远端</summary>
        /// <param name="data">待发送负载，不可为 null</param>
        /// <param name="remote">目标端点</param>
        /// <param name="ct">只约束本次发送动作</param>
        /// <returns>发送动作完成的 Task</returns>
        Task SendToAsync(byte[] data, IPEndPoint remote, CancellationToken ct = default(CancellationToken));

        /// <summary>数据报到达时触发，一次回调即一个完整数据报</summary>
        event EventHandler<DatagramReceivedEventArgs> DatagramReceived;
    }

    /// <summary>
    /// 请求-响应客户端契约：HTTP 等一问一答协议，响应作为返回值而不是事件。
    /// </summary>
    public interface IRequestResponseClient : IComm
    {
        /// <summary>发送任意方法的请求并返回响应体</summary>
        /// <param name="method">HTTP 方法</param>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="body">请求体，可为 null</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        Task<byte[]> RequestAsync(HttpMethod method, string relative, byte[] body,
            CancellationToken ct = default(CancellationToken));

        /// <summary>发送 GET 请求并返回响应体</summary>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        Task<byte[]> GetAsync(string relative, CancellationToken ct = default(CancellationToken));

        /// <summary>发送 POST 请求并返回响应体</summary>
        /// <param name="relative">相对路径，为空时请求 BaseUrl</param>
        /// <param name="body">请求体，可为 null</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应体字节</returns>
        Task<byte[]> PostAsync(string relative, byte[] body, CancellationToken ct = default(CancellationToken));
    }
}
