using System.Net.Sockets;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// SocketAsyncEventArgs 的异步操作完成回调承载者。
    /// 由对象池在租赁时写入 UserToken，完成事件统一回调到该接口，避免每次操作订阅/退订事件。
    /// </summary>
    public interface ISocketOperationOwner
    {
        void OnSocketOperationCompleted(SocketAsyncEventArgs args);
    }
}
