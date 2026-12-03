using System.Net.Sockets;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// SocketAsyncEventArgs 的异步操作完成回调承载者。
    /// 由对象池在租赁时写入 UserToken，完成事件统一回调到该接口，避免每次操作订阅/退订事件。
    /// </summary>
    public interface ISocketOperationOwner
    {
        /// <summary>
        /// 异步操作完成时由对象池回调。实现方需按 args.LastOperation 区分操作类型，
        /// 并在处理结束后把 args 归还池、重新发起下一次同类型操作。
        /// </summary>
        /// <param name="args">已完成的参数对象，其 UserToken 指向本次实现实例</param>
        void OnSocketOperationCompleted(SocketAsyncEventArgs args);
    }
}
