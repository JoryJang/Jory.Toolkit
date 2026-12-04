using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Jory.ToolkitDemo.Models;
using Jory.ToolkitDemo.ViewModels;

namespace Jory.ToolkitDemo
{
    /// <summary>主窗口：负责运行日志与各面板收发记录的自动滚动到最新一条。</summary>
    public partial class MainWindow : Window
    {
        private readonly List<MessageFeed> _messageFeeds = new List<MessageFeed>();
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

            for (int i = 0; i < _messageFeeds.Count; i++) _messageFeeds[i].Detach();
            _messageFeeds.Clear();

            var viewModel = e.NewValue as MainViewModel;
            if (viewModel == null) return;

            _boundLog = viewModel.Log.Entries;
            ((INotifyCollectionChanged)_boundLog).CollectionChanged += OnLogCollectionChanged;

            _messageFeeds.Add(new MessageFeed(this, TcpServerMessages, viewModel.TcpServer.Messages));
            _messageFeeds.Add(new MessageFeed(this, UdpServerMessages, viewModel.UdpServer.Messages));
            _messageFeeds.Add(new MessageFeed(this, TcpClientMessages, viewModel.TcpClient.Messages));
            _messageFeeds.Add(new MessageFeed(this, UdpClientMessages, viewModel.UdpClient.Messages));
            _messageFeeds.Add(new MessageFeed(this, SerialMessages, viewModel.Serial.Messages));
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

        /// <summary>把一个收发记录集合挂到对应列表上，新增记录时自动滚动到最新一条。</summary>
        private sealed class MessageFeed
        {
            private readonly MainWindow _owner;
            private readonly ListBox _listBox;
            private readonly INotifyCollectionChanged _source;

            public MessageFeed(MainWindow owner, ListBox listBox, ReadOnlyObservableCollection<MessageEntry> source)
            {
                if (owner == null || listBox == null || source == null) return;

                _owner = owner;
                _listBox = listBox;
                _source = source;
                _source.CollectionChanged += OnCollectionChanged;
            }

            public void Detach()
            {
                if (_source != null) _source.CollectionChanged -= OnCollectionChanged;
            }

            private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
            {
                if (e.Action != NotifyCollectionChangedAction.Add) return;

                // 与日志列表一致：延后到布局完成再滚动，避免重入容器生成器
                _owner.Dispatcher.BeginInvoke(new Action(ScrollToEnd), DispatcherPriority.Background);
            }

            private void ScrollToEnd()
            {
                if (_listBox.Items.Count == 0) return;
                _listBox.ScrollIntoView(_listBox.Items[_listBox.Items.Count - 1]);
            }
        }
    }
}
