using System;
using System.Collections.Generic;

namespace Jory.Communication
{
    /// <summary>
    /// 分包器：把连续字节流切分为完整数据包，实现方需自行缓存不完整数据以处理粘包与拆包。
    /// 实现不要求线程安全，同一实例只由一个接收循环使用。
    /// </summary>
    public interface IPacketReader : IDisposable
    {
        /// <summary>
        /// 尝试解析出零个或多个完整包。返回 null 或空集合表示数据不足。
        /// </summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次解析出的完整包，每个包为独立数组</returns>
        IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count);

        /// <summary>清空缓存的半包数据，通常在连接重建时调用</summary>
        void Reset();
    }
}
