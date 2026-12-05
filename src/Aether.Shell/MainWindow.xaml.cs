using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Aether.Core.Logging;
using Aether.Shell.ViewModels;

namespace Aether.Shell
{
    public partial class MainWindow : Window
    {
        private readonly AppHost _host;
        private readonly MainViewModel _vm;
        private bool _logExpanded;
        private bool _autoScroll = true;

        public MainWindow(AppHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));

            InitializeComponent();

            _vm = new MainViewModel(host);
            DataContext = _vm;

            ApplyWindowBounds();

            _vm.Logs.CollectionChanged += OnLogsChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;

            Loaded += OnLoaded;
            Closing += OnClosing;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _host.Log.Info($"UI 就绪，总启动 {_host.StartupWatch.ElapsedMilliseconds} ms");
                UpdateLatestLogLine();
            }
            catch { }
        }

        // ------------------------------------------------------------ 窗口位置

        private void ApplyWindowBounds()
        {
            try
            {
                var cfg = _host.AppConfig;
                if (cfg.WindowWidth >= MinWidth) Width = cfg.WindowWidth;
                if (cfg.WindowHeight >= MinHeight) Height = cfg.WindowHeight;

                // 保证窗口落在可见屏幕内（防止上次在副屏上，现在副屏没了）
                var wa = SystemParameters.WorkArea;
                if (Left < wa.Left - 50 || Left > wa.Right - 200) Left = wa.Left + (wa.Width - Width) / 2;
                if (Top < wa.Top - 50 || Top > wa.Bottom - 150) Top = wa.Top + (wa.Height - Height) / 2;

                if (cfg.WindowMaximized) WindowState = WindowState.Maximized;
            }
            catch { }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            try
            {
                var cfg = _host.AppConfig;
                if (WindowState == WindowState.Normal)
                {
                    cfg.WindowWidth = Width;
                    cfg.WindowHeight = Height;
                }
                cfg.WindowMaximized = WindowState == WindowState.Maximized;
                _host.SaveAppConfig();
            }
            catch { }

            // 先让协议视图收尾（取消后台预取），再走进程退出
            try { _vm.DisposeViews(); } catch { }
        }

        // ------------------------------------------------------------ 日志抽屉

        private void LogToggle_Click(object sender, RoutedEventArgs e)
        {
            _logExpanded = !_logExpanded;
            LogPanel.Visibility = _logExpanded ? Visibility.Visible : Visibility.Collapsed;

            // ▸ / ▾ 在 Win7 上没有字形回退，改成切 Path 的 Data
            LogCaretGlyph.Data = (Geometry)FindResource(
                _logExpanded ? "Geo.Caret.Down" : "Geo.Caret.Right");

            if (_logExpanded) ScrollLogToEnd();
        }

        private void OnLogsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateLatestLogLine();
            if (_logExpanded && _autoScroll) ScrollLogToEnd();
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.StatusText))
            {
                UpdateLatestLogLine();
            }
        }

        private void UpdateLatestLogLine()
        {
            try
            {
                var logs = _vm.Logs;
                if (logs.Count == 0)
                {
                    LogLatest.Text = "（暂无日志）";
                    return;
                }
                var last = logs[logs.Count - 1];
                LogLatest.Text = last.ToString();
            }
            catch { }
        }

        private void ScrollLogToEnd()
        {
            try
            {
                if (_vm.Logs.Count == 0) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var last = _vm.Logs[_vm.Logs.Count - 1];
                        LogList.ScrollIntoView(last);
                    }
                    catch { }
                }), DispatcherPriority.Background);
            }
            catch { }
        }

        // ------------------------------------------------------------ 快捷键

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            try
            {
                if (e.Key == System.Windows.Input.Key.F5)
                {
                    if (_vm.RunCommand.CanExecute(null)) _vm.RunCommand.Execute(null);
                    e.Handled = true;
                }
                else if (e.Key == System.Windows.Input.Key.L &&
                         (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
                {
                    LogToggle_Click(this, null);
                    e.Handled = true;
                }
                else if (e.Key == System.Windows.Input.Key.Escape)
                {
                    if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                }
            }
            catch { }
            base.OnKeyDown(e);
        }
    }
}
