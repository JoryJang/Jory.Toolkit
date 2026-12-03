using Jory.CommonDemo.ViewModels;
using Jory.IOC;

namespace Jory.CommonDemo.Services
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

            container.RegisterSingleton(new LogHub());
            container.RegisterSingleton(new ProtocolCodec());
            container.RegisterSingleton(new OptionsStore());

            container.RegisterSingleton<TcpServerViewModel>();
            container.RegisterSingleton<TcpClientViewModel>();
            container.RegisterSingleton<UdpServerViewModel>();
            container.RegisterSingleton<UdpClientViewModel>();
            container.RegisterSingleton<MainViewModel>();

            return container;
        }
    }
}
