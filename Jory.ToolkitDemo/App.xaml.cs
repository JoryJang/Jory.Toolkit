using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Jory.ToolkitDemo.Services;
using Jory.ToolkitDemo.ViewModels;
using Jory.IOC;
using Jory.Log;

namespace Jory.ToolkitDemo
{
    public partial class App : Application
    {
        private Container _container;
        private MainViewModel _viewModel;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            NLogger.Init("ToolkitDemo");
            NLogger.WriteInfo("启动 Jory.ToolkitDemo，运行时 {0}，进程 {1}",
                Environment.Version, Process.GetCurrentProcess().Id);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            _container = DemoContainer.Build();
            _viewModel = _container.Resolve<MainViewModel>();

            var window = new MainWindow { DataContext = _viewModel };
            MainWindow = window;
            window.Show();

            _viewModel.Log.Info("主界面", "就绪。五个面板可分别测试 TCP/UDP 的客户端与服务端以及串口；点击“工具集自检”验证 Jory.Common。");
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.Shutdown();
                _viewModel.Log.Info("主界面", "程序退出，传输已全部停止。");
            }

            if (_container != null)
            {
                _container.Dispose();
                _container = null;
            }

            NLogger.WriteInfo("Jory.ToolkitDemo 已退出。");
            NLogger.ShutDown();

            base.OnExit(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            NLogger.WriteError("界面未处理异常：{0}", e.Exception);
            if (_viewModel != null) _viewModel.Log.Error("未处理异常", e.Exception.ToString());
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;
            NLogger.WriteFatal("域未处理异常：{0}", exception == null ? (object)e.ExceptionObject : exception.ToString());
        }
    }
}
