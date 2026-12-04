using System;
using System.IO;
using System.Windows.Input;
using Jory.Common;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.Services;

namespace Jory.CommonDemo.ViewModels
{
    /// <summary>
    /// 主视图模型：聚合四个收发面板，负责配置持久化、日志导出、工具集自检与程序退出清理。
    /// 依赖全部通过构造函数注入，由 Jory.IOC.Container 解析。
    /// </summary>
    public sealed class MainViewModel : PropertyChangedModel
    {
        private readonly OptionsStore _options;
        private readonly CommonLibrarySelfTest _selfTest;

        private string _resultText = "就绪";

        public MainViewModel(
            LogHub log,
            ProtocolCodec codec,
            OptionsStore options,
            TcpServerViewModel tcpServer,
            TcpClientViewModel tcpClient,
            UdpServerViewModel udpServer,
            UdpClientViewModel udpClient)
        {
            if (log == null) throw new ArgumentNullException(nameof(log));
            if (options == null) throw new ArgumentNullException(nameof(options));

            Log = log;
            _options = options;
            _selfTest = new CommonLibrarySelfTest(log);

            TcpServer = tcpServer;
            TcpClient = tcpClient;
            UdpServer = udpServer;
            UdpClient = udpClient;

            SaveConfigCommand = new RelayCommand(SaveConfig);
            LoadConfigCommand = new RelayCommand(LoadConfig);
            ExportLogCommand = new RelayCommand(ExportLog);
            SelfTestCommand = new RelayCommand(RunSelfTest);
            ClearLogCommand = new RelayCommand(ClearLog);
            ToggleConsoleCommand = new RelayCommand(() => ConsoleManager.Toggle());
            SaveDumpCommand = new RelayCommand(SaveDump);
        }

        public LogHub Log { get; }

        public TcpServerViewModel TcpServer { get; }

        public TcpClientViewModel TcpClient { get; }

        public UdpServerViewModel UdpServer { get; }

        public UdpClientViewModel UdpClient { get; }

        public string ResultText
        {
            get { return _resultText; }
            private set { SetProperty(ref _resultText, value); }
        }

        public string ConfigPathText
        {
            get { return _options.XmlPath; }
        }

        public ICommand SaveConfigCommand { get; }

        public ICommand LoadConfigCommand { get; }

        public ICommand ExportLogCommand { get; }

        public ICommand SelfTestCommand { get; }

        public ICommand ClearLogCommand { get; }

        public ICommand ToggleConsoleCommand { get; }

        public ICommand SaveDumpCommand { get; }

        /// <summary>程序退出前停止全部传输，顺序与启动相反。</summary>
        public void Shutdown()
        {
            TryStop(TcpClient.Stop);
            TryStop(TcpServer.Stop);
            TryStop(UdpClient.Stop);
            TryStop(UdpServer.Stop);
        }

        private void SaveConfig()
        {
            DemoOptions options = Snapshot();
            bool xmlOk = _options.Save(options);
            _options.SaveQuick(options);

            string iniProtocol = _options.ReadQuickProtocol();
            string message = string.Format("配置已保存：XML={0}，INI 协议={1}，INI 端口={2}",
                xmlOk, iniProtocol, _options.ReadQuickServerPort());

            ResultText = message;
            Log.Info("配置", message);
            Log.Info("配置", "XML 路径：" + _options.XmlPath);
        }

        private void LoadConfig()
        {
            DemoOptions options = _options.Load();
            Apply(options);

            ResultText = "配置已加载：" + _options.XmlPath;
            Log.Info("配置", string.Format("已加载配置（保存时间 {0}）：{1}",
                options.SavedAt == default(DateTime) ? "<未记录>" : options.SavedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                _options.XmlPath));
        }

        private void ExportLog()
        {
            try
            {
                long size;
                string path = Log.ExportToFile(out size);
                string directory = Path.GetDirectoryName(path);
                bool exists = DirectoryHelper.IsExistDirectory(directory);

                ResultText = "日志已导出：" + path;
                Log.Info("主界面", string.Format("日志导出成功：{0}（{1} 字节，目录存在={2}）", path, size, exists));
            }
            catch (Exception ex)
            {
                ResultText = "日志导出失败";
                Log.Error("主界面", "日志导出失败", ex);
            }
        }

        private void RunSelfTest()
        {
            _selfTest.Run();
            ResultText = "Jory.Common 工具集自检完成，详见日志。";
        }

        private void ClearLog()
        {
            Log.Clear();
            ResultText = "界面日志已清空。";
        }

        private void SaveDump()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Dump");
            Functions.EnsureDirectory(dir);

            // DumpHelper 会按 "yyyy-MM-dd HH-mm-ss" 解析同目录文件名，命名格式不可更改
            string path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + ".dmp");
            double elapsed = StopwatchHelper.Measure(() =>
            {
                bool ok = DumpHelper.Write(path);
                ResultText = ok ? "转储已写入：" + path : "转储写入失败";
            });

            Log.Info("主界面", string.Format("DumpHelper.Write 返回，耗时 {0:F1} ms，目标 {1}", elapsed, path));
        }

        private DemoOptions Snapshot()
        {
            return new DemoOptions
            {
                TcpBindAddress = TcpServer.BindAddress,
                TcpServerPort = TcpServer.Port,
                TcpClientHost = TcpClient.Host,
                TcpClientPort = TcpClient.Port,
                UdpBindAddress = UdpServer.BindAddress,
                UdpLocalPort = UdpServer.LocalPort,
                UdpRemoteHost = UdpServer.RemoteHost,
                UdpRemotePort = UdpServer.RemotePort,
                MulticastGroup = UdpServer.MulticastGroup,
                Protocol = TcpServer.CurrentMode,
                ReceiveBufferSize = TcpServer.ReceiveBufferSize,
                SendAsHex = TcpServer.SendAsHex,
                EchoEnabled = TcpServer.EchoEnabled
            };
        }

        private void Apply(DemoOptions options)
        {
            TcpServer.BindAddress = options.TcpBindAddress;
            TcpServer.Port = options.TcpServerPort;
            TcpServer.ReceiveBufferSize = options.ReceiveBufferSize;
            TcpServer.SendAsHex = options.SendAsHex;
            TcpServer.EchoEnabled = options.EchoEnabled;
            SelectProtocol(TcpServer, options.Protocol);

            TcpClient.Host = options.TcpClientHost;
            TcpClient.Port = options.TcpClientPort;
            TcpClient.SendAsHex = options.SendAsHex;
            SelectProtocol(TcpClient, options.Protocol);

            UdpServer.BindAddress = options.UdpBindAddress;
            UdpServer.LocalPort = options.UdpLocalPort;
            UdpServer.RemoteHost = options.UdpRemoteHost;
            UdpServer.RemotePort = options.UdpRemotePort;
            UdpServer.MulticastGroup = options.MulticastGroup;
            UdpServer.SendAsHex = options.SendAsHex;
            UdpServer.EchoEnabled = options.EchoEnabled;
            SelectProtocol(UdpServer, options.Protocol);

            UdpClient.RemoteHost = options.UdpRemoteHost;
            UdpClient.RemotePort = options.UdpRemotePort;
            UdpClient.SendAsHex = options.SendAsHex;
            UdpClient.EchoEnabled = options.EchoEnabled;
            SelectProtocol(UdpClient, options.Protocol);
        }

        private static void SelectProtocol(TransportViewModelBase viewModel, ProtocolMode mode)
        {
            for (int i = 0; i < viewModel.Protocols.Count; i++)
            {
                if (viewModel.Protocols[i].Mode != mode) continue;
                viewModel.SelectedProtocol = viewModel.Protocols[i];
                return;
            }
        }

        private void TryStop(Action stop)
        {
            try
            {
                stop();
            }
            catch (Exception ex)
            {
                Log.Warn("主界面", "停止传输时异常：" + ex.Message);
            }
        }
    }
}
