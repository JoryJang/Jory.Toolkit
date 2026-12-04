using System;
using System.IO.Ports;
using System.Text;

namespace Jory.Communication.Serial
{
    /// <summary>
    /// 串口连接参数。用于 SerialPortTransport.Open，未指定的项取本类默认值。
    /// </summary>
    public sealed class SerialPortSettings
    {
        /// <summary>波特率，默认 115200</summary>
        public int BaudRate { get; set; } = 115200;

        /// <summary>数据位，取值 5 至 8，默认 8</summary>
        public int DataBits { get; set; } = 8;

        /// <summary>校验位，默认无校验</summary>
        public Parity Parity { get; set; } = Parity.None;

        /// <summary>停止位，默认 1 位</summary>
        public StopBits StopBits { get; set; } = StopBits.One;

        /// <summary>流控方式，默认不启用</summary>
        public Handshake Handshake { get; set; } = Handshake.None;

        /// <summary>DTR 电平，部分 USB 转串口设备需要置位才能收发</summary>
        public bool DtrEnable { get; set; }

        /// <summary>RTS 电平，与 Handshake 中的 RTS 流控互斥</summary>
        public bool RtsEnable { get; set; }

        /// <summary>驱动接收缓冲区字节数，默认 4096</summary>
        public int ReadBufferSize { get; set; } = 4096;

        /// <summary>驱动发送缓冲区字节数，默认 4096</summary>
        public int WriteBufferSize { get; set; } = 4096;

        /// <summary>同步读超时，默认 500 ms</summary>
        public int ReadTimeout { get; set; } = 500;

        /// <summary>写超时，默认 3000 ms</summary>
        public int WriteTimeout { get; set; } = 3000;

        /// <summary>字符串收发编码，默认 ASCII</summary>
        public Encoding TextEncoding { get; set; } = Encoding.ASCII;

        /// <summary>浅拷贝当前参数，用于 Open 时留存快照，避免调用方后续改动影响已打开的连接</summary>
        /// <returns>参数值相同的新实例</returns>
        public SerialPortSettings Clone()
        {
            return (SerialPortSettings)MemberwiseClone();
        }

        /// <summary>校验参数合法性，在应用到 SerialPort 之前调用</summary>
        /// <exception cref="ArgumentOutOfRangeException">波特率、数据位或缓冲区尺寸超出范围</exception>
        /// <exception cref="ArgumentNullException"><see cref="TextEncoding"/> 为 null</exception>
        internal void Validate()
        {
            if (BaudRate <= 0) throw new ArgumentOutOfRangeException(nameof(BaudRate));
            if (DataBits < 5 || DataBits > 8) throw new ArgumentOutOfRangeException(nameof(DataBits));
            if (ReadBufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(ReadBufferSize));
            if (WriteBufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(WriteBufferSize));
            if (TextEncoding == null) throw new ArgumentNullException(nameof(TextEncoding));
        }
    }
}
