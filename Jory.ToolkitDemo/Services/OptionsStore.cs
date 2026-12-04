using System;
using System.IO;
using Jory.Common;
using Jory.ToolkitDemo.Models;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// 配置持久化：XML 保存完整快照（Functions 序列化），INI 保存常用项（INIFile）。
    /// 目录固定在程序目录 Config 下，避免写入工作目录造成路径漂移。
    /// </summary>
    public sealed class OptionsStore
    {
        private readonly string _xmlPath;
        private readonly INIFile _ini;

        public OptionsStore()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config");
            Functions.EnsureDirectory(dir);

            _xmlPath = Path.Combine(dir, "demo-options.xml");
            _ini = new INIFile(Path.Combine(dir, "demo.ini"));
        }

        public string XmlPath
        {
            get { return _xmlPath; }
        }

        public string IniPath
        {
            get { return _ini.path; }
        }

        public DemoOptions Load()
        {
            DemoOptions options = Functions.DeserializeFromXml<DemoOptions>(_xmlPath);
            return options ?? new DemoOptions();
        }

        public bool Save(DemoOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            options.SavedAt = DateTime.Now;
            return Functions.SerializeToXml(options, _xmlPath);
        }

        public void SaveQuick(DemoOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            _ini.WriteValue("tcp", "bind", options.TcpBindAddress);
            _ini.WriteInt("tcp", "serverPort", options.TcpServerPort);
            _ini.WriteValue("tcp", "protocol", options.Protocol.ToString());
            _ini.WriteBool("tcp", "echo", options.EchoEnabled);
            _ini.WriteValue("udp", "remoteHost", options.UdpRemoteHost);
            _ini.WriteInt("udp", "remotePort", options.UdpRemotePort);
        }

        /// <summary>读取 INI 中的协议名，用于验证 INI 与 XML 的双通道持久化。</summary>
        public string ReadQuickProtocol()
        {
            return _ini.ReadValue("tcp", "protocol", "Line");
        }

        public int ReadQuickServerPort()
        {
            return _ini.ReadInt("tcp", "serverPort", 9000);
        }
    }
}
