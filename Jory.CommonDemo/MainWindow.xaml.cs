using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using Jory.CommonDemo.Models;
using Jory.CommonDemo.ViewModels;

namespace Jory.CommonDemo
{
    /// <summary>主窗口：仅负责日志列表自动滚动到最新一条。</summary>
    public partial class MainWindow : Window
    {
        private ReadOnlyObservableCollection<LogEntry> _boundLog;

        public MainWindow()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_boundLog != null)
            {
                ((INotifyCollectionChanged)_boundLog).CollectionChanged -= OnLogCollectionChanged;
                _boundLog = null;
            }

            var viewModel = e.NewValue as MainViewModel;
            if (viewModel == null) return;

            _boundLog = viewModel.Log.Entries;
            ((INotifyCollectionChanged)_boundLog).CollectionChanged += OnLogCollectionChanged;
        }

        private void OnLogCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // 集合变更回调内同步滚动会重入布局，导致 ItemContainerGenerator 计数错乱
            Dispatcher.BeginInvoke(new System.Action(ScrollLogToEnd), DispatcherPriority.Background);
        }

        private void ScrollLogToEnd()
        {
            if (LogList.Items.Count == 0) return;
            LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        }
    }
}
