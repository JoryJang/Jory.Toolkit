using System;
using System.Net;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 一个已接收的 UDP 数据报。
    /// 负载为独立数组，与接收缓冲区对象池无引用关系，接收回调后可安全长期持有。
    /// </summary>
    public sealed class UdpPacket
    {
        /// <summary>创建数据报，默认标记为未截断</summary>
        /// <param name="remoteEndPoint">数据报来源端点</param>
        /// <param name="payload">负载，null 视为空数据报</param>
        public UdpPacket(EndPoint remoteEndPoint, byte[] payload)
            : this(remoteEndPoint, payload, false)
        {
        }

        /// <param name="remoteEndPoint">数据报来源端点</param>
        /// <param name="payload">负载，null 视为空数据报</param>
        /// <param name="truncated">负载是否因超过接收缓冲区被截断</param>
        /// <exception cref="ArgumentNullException"><paramref name="remoteEndPoint"/> 为 null</exception>
        public UdpPacket(EndPoint remoteEndPoint, byte[] payload, bool truncated)
        {
            if (remoteEndPoint == null) throw new ArgumentNullException(nameof(remoteEndPoint));

            RemoteEndPoint = remoteEndPoint;
            Payload = payload ?? new byte[0];
            Truncated = truncated;
        }

        /// <summary>发送方地址与端口；广播或组播接收时为对端单播地址</summary>
        public EndPoint RemoteEndPoint { get; }

        /// <summary>负载，长度 0 表示合法的空数据报</summary>
        public byte[] Payload { get; }

        /// <summary>负载字节数</summary>
        public int Length => Payload.Length;

        /// <summary>为 true 时 Payload 仅含已装入缓冲区的前段内容，剩余部分已被协议栈丢弃</summary>
        public bool Truncated { get; }
    }
}
