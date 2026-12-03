using System;
using System.Net.Sockets;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// Socket扩展方法类，提供TCP连接的Keep-Alive配置功能
    /// </summary>
    public static class SocketExtend
    {
        /// <summary>
        /// 配置Socket的TCP保活机制
        /// </summary>
        /// <param name="socket">当前Socket实例（扩展方法目标）</param>
        /// <param name="enable">是否启用Keep-Alive机制</param>
        /// <param name="keepAliveTime">首次探测前的空闲时间（毫秒）
        /// 即：连接空闲多久后开始发送保活探测包</param>
        /// <param name="keepAliveInterval">探测包发送间隔（毫秒）
        /// 即：如果未收到对前一个探测包的响应，多久后再次发送</param>
        public static void KeepAlive(this Socket socket, bool enable, uint keepAliveTime, uint keepAliveInterval)
        {
            // 验证Socket状态：为空或未连接时不执行操作
            if (socket == null || !socket.Connected)
                return;

            // 构建WinSock所需的保活参数结构（12字节）
            // 结构定义：[4字节]启用标志 | [4字节]保活时间 | [4字节]探测间隔
            byte[] inOptionValues = new byte[12];

            // 复制参数到字节数组（小端字节序，符合Windows平台要求）
            BitConverter.GetBytes(enable).CopyTo(inOptionValues, 0);       // 偏移0：启用标志
            BitConverter.GetBytes(keepAliveTime).CopyTo(inOptionValues, 4); // 偏移4：保活时间
            BitConverter.GetBytes(keepAliveInterval).CopyTo(inOptionValues, 8); // 偏移8：探测间隔

            // 应用保活配置到Socket（使用IOControlCode.KeepAliveValues控制码）
            socket.IOControl(IOControlCode.KeepAliveValues, inOptionValues, null);
        }
    }
}