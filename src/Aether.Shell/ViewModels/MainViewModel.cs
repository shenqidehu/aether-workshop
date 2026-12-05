using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Aether.Core.Logging;
using Aether.Core.Mvvm;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Shell.ViewModels
{
    /// <summary>左侧导航的一项，对应一个协议。</summary>
    public sealed class NavItemViewModel : ViewModelBase
    {
        public ProtocolManifest Manifest { get; }
        public string Id => Manifest?.Id ?? "?";
        public string Name => string.IsNullOrEmpty(Manifest?.Name) ? Id : Manifest.Name;
        public string Subtitle => Manifest?.Subtitle ?? string.Empty;
        public bool IsError => Manifest?.LoadError == true;
        public string ErrorText => Manifest?.LoadErrorText ?? string.Empty;

        private char _glyph = '◇';
        public char Glyph { get => _glyph; set => SetProperty(ref _glyph, value); }

        private ProtocolState _state = ProtocolState.Unknown;
        public ProtocolState State
        {
            get => _state;
            set
            {
                if (SetProperty(ref _state, value)) OnPropertyChanged(nameof(StateText));
            }
        }

        public string StateText => State switch
        {
            ProtocolState.Applied => "已应用",
            ProtocolState.Partial => "部分应用",
            ProtocolState.NotApplied => "未应用",
            _ => "未检测"
        };

        public string StateGlyph => State switch
        {
            ProtocolState.Applied => "●",
            ProtocolState.Partial => "◐",
            ProtocolState.NotApplied => "○",
            _ => "·"
        };

        // ---- 依赖预检（P1）----

        /// <summary>依赖不满足：管理员 / 系统版本 / .NET 版本 / 依赖路径。</summary>
        public bool IsUnavailable => IsError == false && Manifest?.Usable == false;

        public string UnavailableReason => Manifest?.UnavailableReason ?? string.Empty;

        /// <summary>能不能点进去跑。加载失败和依赖不满足都不让跑。</summary>
        public bool IsInteractive => !IsError && !IsUnavailable;

        /// <summary>
        /// 导航项上的一行提示：加载失败说失败原因，依赖不满足说缺什么。
        /// 两者共用一个位置，避免侧栏堆成两行错误。
        /// </summary>
        public string NoticeText
        {
            get
            {
                if (IsError)
                    return "⚠ " + (string.IsNullOrEmpty(ErrorText) ? "加载失败" : ErrorText);
                if (IsUnavailable)
                    return "⊙ " + (string.IsNullOrEmpty(UnavailableReason) ? "当前环境不满足运行条件" : UnavailableReason);
                return string.Empty;
            }
        }

        public bool HasNotice => NoticeText.Length > 0;

        /// <summary>该协议会动到哪些东西，说成人话。</summary>
        public string PermissionText =>
            Aether.Core.Execution.Permissions.Summarize(Manifest?.EffectivePermissions);

        public NavItemViewModel(ProtocolManifest m)
        {
            Manifest = m;
        }
    }

    public sealed class MainViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly Dispatcher _ui;

        public ObservableCollection<NavItemViewModel> NavItems { get; }
            = new ObservableCollection<NavItemViewModel>();

        public ObservableCollection<LogEntry> Logs { get; }
            = new ObservableCollection<LogEntry>();

        public ObservableCollection<string> NavFooter { get; }
            = new ObservableCollection<string>();

        public MainViewModel(AppHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _ui = Dispatcher.CurrentDispatcher;

            BuildNav();
            BuildEnvLines();
            HookLog();

            RunCommand = new RelayCommand(_ => _ = RunAsync(false), _ => !IsBusy && SelectedNav != null);
            DryRunCommand = new RelayCommand(_ => _ = RunAsync(true), _ => !IsBusy && SelectedNav != null);
            ClearLogCommand = new RelayCommand(_ => { Logs.Clear(); });
            OpenDataCommand = new RelayCommand(_ => ShellOpen(AppPaths.Data));
            OpenLogsCommand = new RelayCommand(_ => ShellOpen(AppPaths.Logs));

            if (NavItems.Count > 0) SelectedNav = NavItems[0];
        }

        // ---------------------------------------------------------------- 导航

        private void BuildNav()
        {
            var glyphs = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase)
            {
                ["desktop-beautify"]    = '◈',
                ["one-click-optimize"]  = '⚡',
                ["downloader"]          = '⤓',
                ["diagnostics"]         = '✦',
            };

            foreach (var m in _host.Protocols.Manifests)
            {
                var item = new NavItemViewModel(m);
                if (glyphs.TryGetValue(m.Id ?? string.Empty, out var g)) item.Glyph = g;
                NavItems.Add(item);
            }

            NavFooter.Add("设置");
            NavFooter.Add("关于");
        }

        private void BuildEnvLines()
        {
            var r = _host.Render;
            EnvLine1 = $"管理员 {(Elevation.IsAdmin ? "✓" : "✗")}   " +
                       $".NET {Env.CLRVersion}   " +
                       $"渲染档位 {r.QualityTier}（{r.TierDescription}）";

            EnvLine2 = $"{Env.OSVersionString}   " +
                       $"{(Env.Is64BitOS ? "x64" : "x86")}   " +
                       $"{Env.FrameworkDescription}";
        }

        public string EnvLine1 { get; private set; } = string.Empty;
        public string EnvLine2 { get; private set; } = string.Empty;

        /// <summary>
        /// 左下角构建标识。版本号取自程序集（csproj 的 &lt;Version&gt;），
        /// 不在 XAML 里写死，避免发版时两处不同步。
        /// </summary>
        public string BuildStamp
        {
            get
            {
                var v = typeof(MainViewModel).Assembly.GetName().Version;
                var s = v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
                return $"构建 v{s}";
            }
        }

        private NavItemViewModel _selectedNav;
        public NavItemViewModel SelectedNav
        {
            get => _selectedNav;
            set
            {
                if (SetProperty(ref _selectedNav, value))
                {
                    OnPropertyChanged(nameof(HasSelection));
                    OnPropertyChanged(nameof(SelectedTitle));
                    OnPropertyChanged(nameof(SelectedSubtitle));
                    OnPropertyChanged(nameof(SelectedId));
                    OnPropertyChanged(nameof(SelectedErrorText));
                    OnPropertyChanged(nameof(HasError));
                    OnPropertyChanged(nameof(SelectedPermissionText));
                    OnPropertyChanged(nameof(SelectedUnavailableReason));
                    OnPropertyChanged(nameof(HasUnavailable));
                    OnPropertyChanged(nameof(HasPlaceholder));
                    OnPropertyChanged(nameof(CanRun));
                    (RunCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    (DryRunCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    LoadViewFor(value);
                    RefreshStateAsync();
                }
            }
        }

        // ---------------------------------------------------------------- 协议视图

        /// <summary>
        /// 协议自带的界面缓存。
        /// 切走再切回来复用同一个实例，避免重复构造与重复拉清单。
        /// </summary>
        private readonly Dictionary<string, object> _viewCache =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private object _currentView;
        public object CurrentView
        {
            get => _currentView;
            private set
            {
                if (SetProperty(ref _currentView, value))
                {
                    OnPropertyChanged(nameof(HasCustomView));
                    OnPropertyChanged(nameof(HasPlaceholder));
                }
            }
        }

        public bool HasCustomView => _currentView != null;

        /// <summary>有选中项、但协议没提供界面、也不是错误/不可用态 → 显示"待实现"占位。</summary>
        public bool HasPlaceholder => HasSelection && !HasCustomView && !HasError && !HasUnavailable;

        private void LoadViewFor(NavItemViewModel item)
        {
            // 加载失败 / 依赖不满足：不加载协议视图。
            // 视图构造时会拉清单、起下载，环境不满足就让它跑等于制造半截状态。
            if (item == null || !item.IsInteractive)
            {
                CurrentView = null;
                return;
            }

            if (_viewCache.TryGetValue(item.Id, out var cached))
            {
                CurrentView = cached;
                return;
            }

            object view = null;
            try
            {
                view = _host.Protocols.CreateView(item.Id, _host.Context);
            }
            catch (Exception ex)
            {
                _host.Log.Warn("创建协议视图失败：" + ex.Message, item.Id, "view");
            }

            if (view == null)
            {
                // 声明式协议没有 native 视图（CreateView 返回 null），此前只能显示占位符。
                // 带 config.schema 的协议改用自动生成的配置界面 —— 模块作者只写 schema，
                // 界面自动就有，不用为每个声明式协议手写一份 XAML。
                // For() 在没有 schema 时返回 null，所以对老协议不改变任何行为。
                try
                {
                    view = Views.ConfigView.For(_host.Protocols, item.Id, _host.Context);
                }
                catch (Exception ex)
                {
                    _host.Log.Warn("生成配置界面失败：" + ex.Message, item.Id, "view");
                }
            }

            if (view != null) _viewCache[item.Id] = view;
            CurrentView = view;
        }

        public bool HasSelection => _selectedNav != null;

        /// <summary>
        /// 关窗口时调用：把缓存里的协议视图逐个释放。
        ///
        /// 协议视图可能带着后台任务（美化页会串行预取 13 张壁纸）。
        /// 不释放的话，进程退出时还在下载/写盘，容易留下半截缓存文件。
        /// 视图实现 IDisposable 才会被通知，没实现的直接跳过。
        /// </summary>
        public void DisposeViews()
        {
            foreach (var v in _viewCache.Values)
            {
                try { (v as IDisposable)?.Dispose(); } catch { }
            }
            _viewCache.Clear();
        }
        public bool HasError => _selectedNav?.IsError == true;
        public string SelectedTitle => _selectedNav?.Name ?? "银狼 · 以太工坊";
        public string SelectedSubtitle => _selectedNav?.Subtitle ?? "选择左侧的一个协议开始";
        public string SelectedId => _selectedNav?.Id ?? string.Empty;
        public string SelectedErrorText => _selectedNav?.ErrorText ?? string.Empty;

        /// <summary>选中协议会动到的范围，点"执行"之前就该看得见。</summary>
        public string SelectedPermissionText => _selectedNav?.PermissionText ?? "无";

        /// <summary>依赖不满足时的原因，显示在标题下方。</summary>
        public string SelectedUnavailableReason => _selectedNav?.UnavailableReason ?? string.Empty;

        public bool HasUnavailable => _selectedNav?.IsUnavailable == true;

        /// <summary>加载失败和依赖不满足都不允许执行 —— 与其让它跑到一半炸，不如按钮直接灰掉。</summary>
        public bool CanRun => !IsBusy && _selectedNav != null && _selectedNav.IsInteractive;

        // ---------------------------------------------------------------- 日志

        private const int MaxUiLogs = 800;
        private int _pendingLogs;

        private void HookLog()
        {
            // 先放已有日志
            foreach (var e in _host.Log.Snapshot()) AppendLog(e);

            _host.Log.EntryAdded += e =>
            {
                _ui.BeginInvoke(new Action(() => AppendLog(e)), DispatcherPriority.Background);
            };
        }

        private void AppendLog(LogEntry e)
        {
            Logs.Add(e);
            if (Logs.Count > MaxUiLogs) Logs.RemoveAt(0);
            _pendingLogs++;
        }

        // ---------------------------------------------------------------- 状态

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanRun));
                    OnPropertyChanged(nameof(BusyText));
                    // Core 版 RelayCommand 不挂 CommandManager，需要显式刷新
                    (RunCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    (DryRunCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        public string BusyText => IsBusy ? "执行中…" : string.Empty;

        private string _statusText = "就绪";
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private async void RefreshStateAsync()
        {
            var sel = _selectedNav;
            if (sel == null || sel.IsError) return;

            var proto = _host.Protocols.Get(sel.Id);
            if (proto == null) return;

            try
            {
                var st = await proto.ProbeAsync(_host.Context, CancellationToken.None).ConfigureAwait(true);
                if (st != null) sel.State = st.State;
            }
            catch (Exception ex)
            {
                _host.Log.Warn("状态探测失败：" + ex.Message, sel.Id, "probe");
            }
        }

        // ---------------------------------------------------------------- 命令

        public ICommand RunCommand { get; }
        public ICommand DryRunCommand { get; }
        public ICommand ClearLogCommand { get; }
        public ICommand OpenDataCommand { get; }
        public ICommand OpenLogsCommand { get; }

        private async Task RunAsync(bool dryRun)
        {
            var sel = _selectedNav;
            if (sel == null || IsBusy) return;

            var proto = _host.Protocols.Get(sel.Id);
            if (proto == null)
            {
                StatusText = "该协议未加载：" + sel.ErrorText;
                return;
            }

            IsBusy = true;
            StatusText = dryRun ? "预演中…" : "执行中…";

            try
            {
                var progress = new Progress<StepProgress>(s =>
                {
                    StatusText = $"[{s.Index}/{s.Total}] {s.Description}";
                });

                var report = await _host.Engine.RunAsync(
                    proto, _host.Context, dryRun, progress, CancellationToken.None);

                StatusText = report.SummaryText;
                RefreshStateAsync();
            }
            catch (Exception ex)
            {
                StatusText = "执行异常：" + ex.Message;
                _host.Log.Error("执行异常", sel.Id, null, ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private static void ShellOpen(string path)
        {
            try
            {
                if (!System.IO.Directory.Exists(path)) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }
}
