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
        public UdpPacket(EndPoint remoteEndPoint, byte[] payload)
            : this(remoteEndPoint, payload, false)
        {
        }

        /// <param name="remoteEndPoint">数据报来源端点</param>
        /// <param name="payload">负载，null 视为空数据报</param>
        /// <param name="truncated">负载是否因超过接收缓冲区被截断</param>
        public UdpPacket(EndPoint remoteEndPoint, byte[] payload, bool truncated)
        {
            if (remoteEndPoint == null) throw new ArgumentNullException(nameof(remoteEndPoint));

            RemoteEndPoint = remoteEndPoint;
            Payload = payload ?? new byte[0];
            Truncated = truncated;
        }

        public EndPoint RemoteEndPoint { get; }

        /// <summary>负载，长度 0 表示合法的空数据报</summary>
        public byte[] Payload { get; }

        public int Length => Payload.Length;

        /// <summary>为 true 时 Payload 仅含已装入缓冲区的前段内容，剩余部分已被协议栈丢弃</summary>
        public bool Truncated { get; }
    }
}
