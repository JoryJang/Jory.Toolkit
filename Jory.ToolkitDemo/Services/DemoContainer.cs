using Jory.ToolkitDemo.ViewModels;
using Jory.Communication.Logging;
using Jory.IOC;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// 组合根：使用 Jory.IOC.Container 注册并解析视图模型。
    /// 构造注入由容器按参数类型自动完成，注册顺序不影响解析。
    /// </summary>
    public static class DemoContainer
    {
        public static Container Build()
        {
            var container = new Container();

            var logHub = new LogHub();
            container.RegisterSingleton(logHub);

            // 库内日志接入界面日志：必须在创建任何通信对象之前设置工厂
            // （外层命名空间 Jory.Log 与类型同名，这里用完全限定名避免歧义）
            Jory.Communication.Logging.Log.Factory = new LogHubLoggerFactory(logHub);

            container.RegisterSingleton(new ProtocolCodec());
            container.RegisterSingleton(new OptionsStore());

            container.RegisterSingleton<TcpServerViewModel>();
            container.RegisterSingleton<TcpClientViewModel>();
            container.RegisterSingleton<UdpServerViewModel>();
            container.RegisterSingleton<UdpClientViewModel>();
            container.RegisterSingleton<SerialPortViewModel>();
            container.RegisterSingleton<MainViewModel>();

            return container;
        }
    }
}
