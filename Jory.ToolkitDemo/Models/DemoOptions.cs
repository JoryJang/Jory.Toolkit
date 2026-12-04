using System;
using System.IO.Ports;

namespace Jory.ToolkitDemo.Models
{
    /// <summary>可序列化为 XML 的界面配置，由 Functions.SerializeToXml 持久化。</summary>
    public sealed class DemoOptions
    {
        public DemoOptions()
        {
            TcpBindAddress = "0.0.0.0";
            TcpServerPort = 9000;
            TcpClientHost = "127.0.0.1";
            TcpClientPort = 9000;
            UdpBindAddress = "0.0.0.0";
            UdpLocalPort = 9001;
            UdpRemoteHost = "127.0.0.1";
            UdpRemotePort = 9001;
            MulticastGroup = "239.255.0.1";
            SerialPortName = string.Empty;
            SerialBaudRate = 115200;
            SerialDataBits = 8;
            Protocol = ProtocolMode.Line;
            ReceiveBufferSize = 8192;
            SendAsHex = false;
            EchoEnabled = true;
        }

        public string TcpBindAddress { get; set; }

        public int TcpServerPort { get; set; }

        public string TcpClientHost { get; set; }

        public int TcpClientPort { get; set; }

        public string UdpBindAddress { get; set; }

        public int UdpLocalPort { get; set; }

        public string UdpRemoteHost { get; set; }

        public int UdpRemotePort { get; set; }

        public string MulticastGroup { get; set; }

        /// <summary>串口名，如 COM3</summary>
        public string SerialPortName { get; set; }

        public int SerialBaudRate { get; set; }

        public int SerialDataBits { get; set; }

        public Parity SerialParity { get; set; }

        public StopBits SerialStopBits { get; set; }

        public Handshake SerialHandshake { get; set; }

        public bool SerialDtrEnable { get; set; }

        public bool SerialRtsEnable { get; set; }

        public bool SerialEchoEnabled { get; set; }

        public ProtocolMode Protocol { get; set; }

        public int ReceiveBufferSize { get; set; }

        public bool SendAsHex { get; set; }

        public bool EchoEnabled { get; set; }

        public DateTime SavedAt { get; set; }
    }
}
