using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace Jory.Common
{
    /// <summary>
    /// 将基数据类型转换为指定端的一个字节数组，
    /// 或将一个字节数组转换为指定端基数据类型。
    /// <para>
    /// GetBytes 返回新数组；需要往已有缓冲区（如组包）写入时请使用 WriteBytes 重载，
    /// 直接按目标端序写入指定位置，不产生中转数组分配。
    /// </para>
    /// </summary>
    public class EndianConverter
    {
        private readonly bool _isSystemEndianMatch;

        /// <summary>
        /// 以大端
        /// </summary>
        public static readonly EndianConverter BigEndian;

        /// <summary>
        /// 以小端
        /// </summary>
        public static readonly EndianConverter LittleEndian;

        static EndianConverter()
        {
            BigEndian = new EndianConverter(EndianType.Big);
            LittleEndian = new EndianConverter(EndianType.Little);
            DefaultEndianType = EndianType.Little;
        }

        // 默认端的唯一真实来源。引用赋值本身是原子的，volatile 保证其他线程能及时看到新值。
        // DefaultEndianType 不再单独保存一份，而是从 Default 派生，二者永远是同一快照。
        private static volatile EndianConverter m_default;

        /// <summary>
        /// 以默认小端，可通过<see cref="EndianConverter.DefaultEndianType"/>重新指定默认端。
        /// </summary>
        public static EndianConverter Default => m_default;

        /// <summary>
        /// 默认大小端切换。
        /// <para>
        /// 该属性与<see cref="Default"/>是同一份数据的两个视图：读取时总是取同一快照，
        /// 不会出现“类型已是 Big、实例仍是 Little”的中间状态。
        /// </para>
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">value 不是<see cref="EndianType.Little"/>或<see cref="EndianType.Big"/>。</exception>
        public static EndianType DefaultEndianType
        {
            get => Default.EndianType;
            set
            {
                switch (value)
                {
                    case EndianType.Little:
                        m_default = LittleEndian;
                        break;

                    case EndianType.Big:
                        m_default = BigEndian;
                        break;

                    default:
                        throw new ArgumentOutOfRangeException(nameof(value), value, "不支持的端序类型。");
                }
            }
        }

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="endianType"></param>
        public EndianConverter(EndianType endianType)
        {
            this.EndianType = endianType;
            _isSystemEndianMatch = BitConverter.IsLittleEndian == (endianType == EndianType.Little);
        }

        /// <summary>
        /// 指定大小端。
        /// </summary>
        public EndianType EndianType { get; private set; }

        /// <summary>
        /// 判断当前系统是否为设置的大小端。
        /// <para>仅供调用方参考（例如决定能否使用机器端序的快路径）；本类所有转换方法均按指定端序处理，不依赖此值。</para>
        /// </summary>
        /// <returns></returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsSystemEndianMatch()
        {
            return _isSystemEndianMatch;
        }

        /// <summary>
        /// 校验写入缓冲区与位置，非法时抛出带说明的异常。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置。</param>
        /// <param name="size">本次写入的字节数。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ValidateWriteBuffer(byte[] buffer, int offset, int size)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (offset < 0 || offset > buffer.Length - size)
            {
                throw new ArgumentOutOfRangeException(nameof(offset),
                    string.Format("写入位置超出缓冲区范围（需要 {0} 字节，缓冲区长度 {1}）。", size, buffer.Length));
            }
        }

        /// <summary>
        /// 按当前端序读取 4 字节，不做边界校验（调用方须已校验）。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ReadInt32Unchecked(byte[] buffer, int offset)
        {
            if (EndianType == EndianType.Little)
            {
                return buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
            }
            else
            {
                return (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];
            }
        }

        /// <summary>
        /// 校验读取缓冲区与位置，非法时抛出带说明的异常。
        /// </summary>
        /// <param name="buffer">源缓冲区。</param>
        /// <param name="offset">读取起始位置。</param>
        /// <param name="size">本次读取的字节数。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ValidateReadBuffer(byte[] buffer, int offset, int size)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (offset < 0 || offset > buffer.Length - size)
            {
                throw new ArgumentOutOfRangeException(nameof(offset),
                    string.Format("读取位置超出缓冲区范围（需要 {0} 字节，缓冲区长度 {1}）。", size, buffer.Length));
            }
        }

        #region ushort

        /// <summary>
        /// 转换为指定端2字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(ushort value)
        {
            var bytes = new byte[2];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 2」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 2），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, ushort value)
        {
            ValidateWriteBuffer(buffer, offset, 2);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
            }
            else
            {
                buffer[offset] = (byte)(value >> 8);
                buffer[offset + 1] = (byte)value;
            }
            return offset + 2;
        }

        /// <summary>
        /// 转换为指定端模式的2字节转换为UInt16数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public ushort ToUInt16(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 2);
            if (this.EndianType == EndianType.Little)
            {
                return (ushort)(buffer[offset] | (buffer[offset + 1] << 8));
            }
            else
            {
                return (ushort)((buffer[offset] << 8) | buffer[offset + 1]);
            }
        }

        #endregion ushort

        #region ulong

        /// <summary>
        /// 转换为指定端8字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(ulong value)
        {
            var bytes = new byte[8];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 8」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 8），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, ulong value)
        {
            ValidateWriteBuffer(buffer, offset, 8);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
                buffer[offset + 2] = (byte)(value >> 16);
                buffer[offset + 3] = (byte)(value >> 24);
                buffer[offset + 4] = (byte)(value >> 32);
                buffer[offset + 5] = (byte)(value >> 40);
                buffer[offset + 6] = (byte)(value >> 48);
                buffer[offset + 7] = (byte)(value >> 56);
            }
            else
            {
                buffer[offset] = (byte)(value >> 56);
                buffer[offset + 1] = (byte)(value >> 48);
                buffer[offset + 2] = (byte)(value >> 40);
                buffer[offset + 3] = (byte)(value >> 32);
                buffer[offset + 4] = (byte)(value >> 24);
                buffer[offset + 5] = (byte)(value >> 16);
                buffer[offset + 6] = (byte)(value >> 8);
                buffer[offset + 7] = (byte)value;
            }
            return offset + 8;
        }

        /// <summary>
        /// 转换为指定端模式的Ulong数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public ulong ToUInt64(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 8);
            if (this.EndianType == EndianType.Little)
            {
                return ((ulong)buffer[offset]) |
                       ((ulong)buffer[offset + 1] << 8) |
                       ((ulong)buffer[offset + 2] << 16) |
                       ((ulong)buffer[offset + 3] << 24) |
                       ((ulong)buffer[offset + 4] << 32) |
                       ((ulong)buffer[offset + 5] << 40) |
                       ((ulong)buffer[offset + 6] << 48) |
                       ((ulong)buffer[offset + 7] << 56);
            }
            else
            {
                return ((ulong)buffer[offset] << 56) |
                       ((ulong)buffer[offset + 1] << 48) |
                       ((ulong)buffer[offset + 2] << 40) |
                       ((ulong)buffer[offset + 3] << 32) |
                       ((ulong)buffer[offset + 4] << 24) |
                       ((ulong)buffer[offset + 5] << 16) |
                       ((ulong)buffer[offset + 6] << 8) |
                       ((ulong)buffer[offset + 7]);
            }
        }

        #endregion ulong

        #region bool

        /// <summary>
        /// 转换为指定端1字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(bool value)
        {
            var bytes = new byte[1];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 1」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 1），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, bool value)
        {
            ValidateWriteBuffer(buffer, offset, 1);
            buffer[offset] = value ? (byte)1 : (byte)0;
            return offset + 1;
        }

        /// <summary>
        /// 转换为指定端模式的bool数据。非 0 字节视为 true。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public bool ToBoolean(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 1);
            return buffer[offset] != 0;
        }

        #endregion bool

        #region char

        /// <summary>
        /// 转换为指定端2字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(char value)
        {
            var bytes = new byte[2];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 2」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 2），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, char value)
        {
            ValidateWriteBuffer(buffer, offset, 2);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
            }
            else
            {
                buffer[offset] = (byte)(value >> 8);
                buffer[offset + 1] = (byte)value;
            }
            return offset + 2;
        }

        /// <summary>
        /// 转换为指定端模式的Char数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public char ToChar(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 2);
            if (this.EndianType == EndianType.Little)
            {
                return (char)(buffer[offset] | (buffer[offset + 1] << 8));
            }
            else
            {
                return (char)((buffer[offset] << 8) | buffer[offset + 1]);
            }
        }

        #endregion char

        #region short

        /// <summary>
        /// 转换为指定端2字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(short value)
        {
            var bytes = new byte[2];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 2」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 2），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, short value)
        {
            ValidateWriteBuffer(buffer, offset, 2);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
            }
            else
            {
                buffer[offset] = (byte)(value >> 8);
                buffer[offset + 1] = (byte)value;
            }
            return offset + 2;
        }

        /// <summary>
        /// 转换为指定端模式的Short数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public short ToInt16(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 2);
            if (this.EndianType == EndianType.Little)
            {
                return (short)(buffer[offset] | (buffer[offset + 1] << 8));
            }
            else
            {
                return (short)((buffer[offset] << 8) | buffer[offset + 1]);
            }
        }

        #endregion short

        #region int

        /// <summary>
        /// 转换为指定端4字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(int value)
        {
            var bytes = new byte[4];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 4」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 4），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, int value)
        {
            ValidateWriteBuffer(buffer, offset, 4);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
                buffer[offset + 2] = (byte)(value >> 16);
                buffer[offset + 3] = (byte)(value >> 24);
            }
            else
            {
                buffer[offset] = (byte)(value >> 24);
                buffer[offset + 1] = (byte)(value >> 16);
                buffer[offset + 2] = (byte)(value >> 8);
                buffer[offset + 3] = (byte)value;
            }
            return offset + 4;
        }

        /// <summary>
        /// 转换为指定端模式的int数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public int ToInt32(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 4);
            return ReadInt32Unchecked(buffer, offset);
        }

        #endregion int

        #region long

        /// <summary>
        /// 转换为指定端8字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(long value)
        {
            var bytes = new byte[8];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 8」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 8），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, long value)
        {
            ValidateWriteBuffer(buffer, offset, 8);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
                buffer[offset + 2] = (byte)(value >> 16);
                buffer[offset + 3] = (byte)(value >> 24);
                buffer[offset + 4] = (byte)(value >> 32);
                buffer[offset + 5] = (byte)(value >> 40);
                buffer[offset + 6] = (byte)(value >> 48);
                buffer[offset + 7] = (byte)(value >> 56);
            }
            else
            {
                buffer[offset] = (byte)(value >> 56);
                buffer[offset + 1] = (byte)(value >> 48);
                buffer[offset + 2] = (byte)(value >> 40);
                buffer[offset + 3] = (byte)(value >> 32);
                buffer[offset + 4] = (byte)(value >> 24);
                buffer[offset + 5] = (byte)(value >> 16);
                buffer[offset + 6] = (byte)(value >> 8);
                buffer[offset + 7] = (byte)value;
            }
            return offset + 8;
        }

        /// <summary>
        /// 转换为指定端模式的long数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public long ToInt64(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 8);
            if (this.EndianType == EndianType.Little)
            {
                return ((long)buffer[offset]) |
                       ((long)buffer[offset + 1] << 8) |
                       ((long)buffer[offset + 2] << 16) |
                       ((long)buffer[offset + 3] << 24) |
                       ((long)buffer[offset + 4] << 32) |
                       ((long)buffer[offset + 5] << 40) |
                       ((long)buffer[offset + 6] << 48) |
                       ((long)buffer[offset + 7] << 56);
            }
            else
            {
                return ((long)buffer[offset] << 56) |
                       ((long)buffer[offset + 1] << 48) |
                       ((long)buffer[offset + 2] << 40) |
                       ((long)buffer[offset + 3] << 32) |
                       ((long)buffer[offset + 4] << 24) |
                       ((long)buffer[offset + 5] << 16) |
                       ((long)buffer[offset + 6] << 8) |
                       ((long)buffer[offset + 7]);
            }
        }

        #endregion long

        #region uint

        /// <summary>
        /// 转换为指定端4字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(uint value)
        {
            var bytes = new byte[4];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 4」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 4），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, uint value)
        {
            ValidateWriteBuffer(buffer, offset, 4);
            if (EndianType == EndianType.Little)
            {
                buffer[offset] = (byte)value;
                buffer[offset + 1] = (byte)(value >> 8);
                buffer[offset + 2] = (byte)(value >> 16);
                buffer[offset + 3] = (byte)(value >> 24);
            }
            else
            {
                buffer[offset] = (byte)(value >> 24);
                buffer[offset + 1] = (byte)(value >> 16);
                buffer[offset + 2] = (byte)(value >> 8);
                buffer[offset + 3] = (byte)value;
            }
            return offset + 4;
        }

        /// <summary>
        /// 转换为指定端模式的Uint数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public uint ToUInt32(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 4);
            if (this.EndianType == EndianType.Little)
            {
                return (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
            }
            else
            {
                return (uint)((buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3]);
            }
        }

        #endregion uint

        #region float

        /// <summary>
        /// 转换为指定端4字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(float value)
        {
            var bytes = new byte[4];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 4」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 4），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, float value)
        {
            ValidateWriteBuffer(buffer, offset, 4);
            int bits;
            unsafe { bits = *(int*)&value; }
            return WriteBytes(buffer, offset, bits);
        }

        /// <summary>
        /// 转换为指定端模式的float数据。
        /// <para>边界由<see cref="ToInt32"/>校验，需 offset 至 offset + 4 在缓冲区内。</para>
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public float ToSingle(byte[] buffer, int offset)
        {
            int bits = ToInt32(buffer, offset);
            unsafe
            {
                return *(float*)&bits;
            }
        }

        #endregion float

        #region double

        /// <summary>
        /// 转换为指定端8字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(double value)
        {
            var bytes = new byte[8];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 8」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 8），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, double value)
        {
            ValidateWriteBuffer(buffer, offset, 8);
            long bits;
            unsafe { bits = *(long*)&value; }
            return WriteBytes(buffer, offset, bits);
        }

        /// <summary>
        /// 转换为指定端模式的double数据。
        /// <para>边界由<see cref="ToInt64"/>校验，需 offset 至 offset + 8 在缓冲区内。</para>
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public double ToDouble(byte[] buffer, int offset)
        {
            long bits = ToInt64(buffer, offset);
            unsafe
            {
                return *(double*)&bits;
            }
        }

        #endregion double

        #region decimal

        /// <summary>
        /// 转换为指定端16字节
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public byte[] GetBytes(decimal value)
        {
            var bytes = new byte[16];
            WriteBytes(bytes, 0, value);
            return bytes;
        }

        /// <summary>
        /// 将值按指定端序写入缓冲区的指定位置（不分配新数组，decimal.GetBits 的 int[4] 除外）。
        /// </summary>
        /// <param name="buffer">目标缓冲区。</param>
        /// <param name="offset">写入起始位置，取值 0 至「缓冲区长度 − 16」。</param>
        /// <param name="value">要写入的值。</param>
        /// <returns>写入后的下一位置（offset + 16），便于连续组包。</returns>
        public int WriteBytes(byte[] buffer, int offset, decimal value)
        {
            ValidateWriteBuffer(buffer, offset, 16);
            int[] bits = decimal.GetBits(value);
            if (EndianType == EndianType.Little)
            {
                WriteBytes(buffer, offset, bits[0]);
                WriteBytes(buffer, offset + 4, bits[1]);
                WriteBytes(buffer, offset + 8, bits[2]);
                WriteBytes(buffer, offset + 12, bits[3]);
            }
            else
            {
                // 大端：整体反转 16 字节 = 4 个 int 逆序且每个 int 内字节逆序
                WriteBytes(buffer, offset, bits[3]);
                WriteBytes(buffer, offset + 4, bits[2]);
                WriteBytes(buffer, offset + 8, bits[1]);
                WriteBytes(buffer, offset + 12, bits[0]);
            }
            return offset + 16;
        }

        /// <summary>
        /// 转换为指定端模式的<see cref="decimal"/>数据。
        /// 直接从缓冲区移位组装 4 个 int，省去 byte[16] 中转（仅 decimal 构造函数要求的 int[4] 分配）。
        /// </summary>
        /// <param name="buffer"></param>
        /// <param name="offset"></param>
        /// <returns></returns>
        public decimal ToDecimal(byte[] buffer, int offset)
        {
            ValidateReadBuffer(buffer, offset, 16);
            int[] bits = new int[4];
            if (EndianType == EndianType.Little)
            {
                bits[0] = ReadInt32Unchecked(buffer, offset);
                bits[1] = ReadInt32Unchecked(buffer, offset + 4);
                bits[2] = ReadInt32Unchecked(buffer, offset + 8);
                bits[3] = ReadInt32Unchecked(buffer, offset + 12);
            }
            else
            {
                // 大端：16 字节为 [int3 BE][int2 BE][int1 BE][int0 BE]
                bits[3] = ReadInt32Unchecked(buffer, offset);
                bits[2] = ReadInt32Unchecked(buffer, offset + 4);
                bits[1] = ReadInt32Unchecked(buffer, offset + 8);
                bits[0] = ReadInt32Unchecked(buffer, offset + 12);
            }
            return new decimal(bits);
        }

        #endregion decimal
    }

    /// <summary>
    /// 大小端类型
    /// </summary>
    public enum EndianType
    {
        /// <summary>
        /// 小端模式
        /// </summary>
        Little,

        /// <summary>
        /// 大端模式
        /// </summary>
        Big
    }
}