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

        public int DataBits { get; set; } = 8;

        public Parity Parity { get; set; } = Parity.None;

        public StopBits StopBits { get; set; } = StopBits.One;

        public Handshake Handshake { get; set; } = Handshake.None;

        /// <summary>DTR 电平，部分 USB 转串口设备需要置位才能收发</summary>
        public bool DtrEnable { get; set; }

        public bool RtsEnable { get; set; }

        public int ReadBufferSize { get; set; } = 4096;

        public int WriteBufferSize { get; set; } = 4096;

        /// <summary>同步读超时，默认 500 ms</summary>
        public int ReadTimeout { get; set; } = 500;

        /// <summary>写超时，默认 3000 ms</summary>
        public int WriteTimeout { get; set; } = 3000;

        /// <summary>字符串收发编码，默认 ASCII</summary>
        public Encoding TextEncoding { get; set; } = Encoding.ASCII;

        public SerialPortSettings Clone()
        {
            return (SerialPortSettings)MemberwiseClone();
        }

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
