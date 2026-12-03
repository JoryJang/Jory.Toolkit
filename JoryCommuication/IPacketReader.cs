using System;
namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 数据包读取器接口，定义从字节流中解析完整数据包的规范
    /// 实现类需处理粘包、拆包问题，将连续字节流拆分为独立数据包
    /// </summary>
    public interface IPacketReader : IDisposable
    {
        /// <summary>
        /// 尝试从字节数据中解析出一个或多个完整数据包
        /// </summary>
        /// <param name="data">原始字节数据缓冲区</param>
        /// <param name="offset">数据起始偏移量</param>
        /// <param name="count">有效数据长度</param>
        /// <returns>解析出的完整数据包数组（无完整包时返回null或空数组）</returns>
        byte[][] TryReadPackets(byte[] data, int offset, int count);

        /// <summary>
        /// 重置读取器状态（如：清空缓存的不完整数据）
        /// 通常在连接重置或重新开始接收数据时调用
        /// </summary>
        void Reset();
    }
}
