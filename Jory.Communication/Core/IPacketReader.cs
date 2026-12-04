using System;
using System.Collections.Generic;

namespace Jory.Communication
{
    /// <summary>
    /// 分包器：把连续字节流切分为完整数据包，实现方需自行缓存不完整数据以处理粘包与拆包。
    /// 实现不要求线程安全，同一实例只由一个接收循环使用。
    /// </summary>
    /// <remarks>
    /// 库内提供三种实现：<see cref="DelimiterPacketReader"/>（单/多字节分隔符）、
    /// <see cref="LengthPrefixPacketReader"/>（1/2/4 字节长度前缀）与
    /// <see cref="FixedLengthPacketReader"/>（定长帧）。
    /// </remarks>
    public interface IPacketReader : IDisposable
    {
        /// <summary>
        /// 尝试解析出零个或多个完整包。返回 null 或空集合表示数据不足。
        /// </summary>
        /// <param name="buffer">原始接收缓冲区</param>
        /// <param name="offset">有效数据起始偏移</param>
        /// <param name="count">有效数据字节数</param>
        /// <returns>本次解析出的完整包，每个包为独立数组</returns>
        /// <remarks>
        /// 未构成完整包的数据由实现方内部缓存，调用方无需保留 buffer 内容。
        /// 已 Dispose 的实现通常返回 null 而非抛出异常。
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 或 <paramref name="count"/> 超出缓冲区范围</exception>
        IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count);

        /// <summary>清空缓存的半包数据，通常在连接重建时调用</summary>
        void Reset();
    }
}
