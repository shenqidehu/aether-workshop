using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aether.Core.Mvvm;
using Aether.Core.Protocols;
using Aether.Foundation;
using Microsoft.Win32;

namespace Aether.Protocols.Optimize.Views
{
    /// <summary>
    /// 一键优化页的视图模型。
    ///
    /// 只做两件事：让用户改"意图"（开关与路径），并把意图存到 D 盘。
    /// 真正落到系统上的动作由 OptimizeProtocol 执行，这样界面关掉也不影响重放。
    /// </summary>
    public sealed class OptimizeViewModel : ViewModelBase
    {
        private readonly IContext _ctx;
        private readonly OptimizeProtocol _proto;
        private readonly OptimizeConfig _cfg;

        private bool _kill360Enabled;
        private bool _firefoxEnabled;
        private bool _videoEnabled;
        private string _firefoxPath = string.Empty;
        private string _profilePath = string.Empty;
        private string _vlcPath = string.Empty;
        private string _status = "就绪";

        private string _kill360Summary = string.Empty;
        private string _firefoxSummary = string.Empty;
        private string _videoSummary = string.Empty;
        private bool _kill360Ok;
        private bool _firefoxOk;
        private bool _videoOk;

        public OptimizeViewModel(IContext ctx, OptimizeProtocol proto)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _proto = proto ?? throw new ArgumentNullException(nameof(proto));
            _cfg = proto.Config;

            _kill360Enabled = _cfg.Kill360.Enabled;
            _firefoxEnabled = _cfg.Browser.Enabled;
            _videoEnabled = _cfg.Video.Enabled;
            _firefoxPath = _cfg.Browser.FirefoxPath ?? string.Empty;
            _profilePath = _cfg.Browser.ProfilePath ?? string.Empty;
            _vlcPath = _cfg.Video.VlcPath ?? string.Empty;

            BrowseFirefoxCommand = new RelayCommand(BrowseFirefox);
            BrowseVlcCommand = new RelayCommand(BrowseVlc);
            SaveCommand = new RelayCommand(Save);
            RefreshCommand = new RelayCommand(Refresh);
            AutoDetectCommand = new RelayCommand(AutoDetect);

            Refresh();
        }

        // ------------------------------------------------------------ 绑定属性

        public bool Kill360Enabled
        {
            get => _kill360Enabled;
            set { if (SetProperty(ref _kill360Enabled, value)) MarkDirty(); }
        }

        public bool FirefoxEnabled
        {
            get => _firefoxEnabled;
            set { if (SetProperty(ref _firefoxEnabled, value)) MarkDirty(); }
        }

        public bool VideoEnabled
        {
            get => _videoEnabled;
            set { if (SetProperty(ref _videoEnabled, value)) MarkDirty(); }
        }

        public string FirefoxPath
        {
            get => _firefoxPath;
            set { if (SetProperty(ref _firefoxPath, value)) MarkDirty(); }
        }

        public string ProfilePath
        {
            get => _profilePath;
            set { if (SetProperty(ref _profilePath, value)) MarkDirty(); }
        }

        public string VlcPath
        {
            get => _vlcPath;
            set { if (SetProperty(ref _vlcPath, value)) MarkDirty(); }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string Kill360Summary
        {
            get => _kill360Summary;
            private set => SetProperty(ref _kill360Summary, value);
        }

        public string FirefoxSummary
        {
            get => _firefoxSummary;
            private set => SetProperty(ref _firefoxSummary, value);
        }

        public string VideoSummary
        {
            get => _videoSummary;
            private set => SetProperty(ref _videoSummary, value);
        }

        public bool Kill360Ok
        {
            get => _kill360Ok;
            private set => SetProperty(ref _kill360Ok, value);
        }

        public bool FirefoxOk
        {
            get => _firefoxOk;
            private set => SetProperty(ref _firefoxOk, value);
        }

        public bool VideoOk
        {
            get => _videoOk;
            private set => SetProperty(ref _videoOk, value);
        }

        public RelayCommand BrowseFirefoxCommand { get; }
        public RelayCommand BrowseVlcCommand { get; }
        public RelayCommand SaveCommand { get; }
        public RelayCommand RefreshCommand { get; }
        public RelayCommand AutoDetectCommand { get; }

        // ------------------------------------------------------------ 探测

        /// <summary>重新读系统状态，刷新三张卡片上的徽章与摘要。</summary>
        public void Refresh()
        {
            // ---- 360 ----
            var running = new List<string>();
            try
            {
                foreach (var n in _cfg.Kill360.Processes)
                {
                    if (_ctx.Processes.IsRunning(n)) running.Add(n);
                }
            }
            catch (Exception ex)
            {
                _ctx.Log.Warn("检查 360 进程失败：" + ex.Message);
            }

            Kill360Ok = running.Count == 0;
            Kill360Summary = running.Count == 0
                ? $"监视 {_cfg.Kill360.Processes.Count} 个进程 · 当前全部未运行"
                : $"监视 {_cfg.Kill360.Processes.Count} 个进程 · {running.Count} 个在运行：{string.Join("、", running.Take(4))}";

            // ---- Firefox ----
            var ff = ToolLocator.IsExe(_firefoxPath) ? _firefoxPath : ToolLocator.FindFirefox(_ctx.Registry);
            FirefoxOk = ToolLocator.IsExe(ff);
            FirefoxSummary = FirefoxOk
                ? $"已找到 Firefox · profile 落在 {Shorten(_profilePath)}"
                : "未找到 firefox.exe，点右侧「浏览」指定";

            // ---- VLC ----
            var vlc = ToolLocator.IsExe(_vlcPath) ? _vlcPath : ToolLocator.FindVlc(_ctx.Registry);
            VideoOk = ToolLocator.IsExe(vlc);
            VideoSummary = VideoOk
                ? $"已找到 VLC · 接管 {_cfg.Video.Extensions.Count} 种视频格式"
                : "未找到 vlc.exe，点右侧「浏览」指定";

            Status = Kill360Ok && FirefoxOk && VideoOk
                ? "三项均已就绪"
                : "有项目待处理，见上方提示";
        }

        // ------------------------------------------------------------ 命令

        private void BrowseFirefox()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 firefox.exe",
                Filter = "Firefox|firefox.exe|可执行文件|*.exe",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true)
            {
                FirefoxPath = dlg.FileName;
                Refresh();
            }
        }

        private void BrowseVlc()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 vlc.exe",
                Filter = "VLC|vlc.exe|可执行文件|*.exe",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true)
            {
                VlcPath = dlg.FileName;
                Refresh();
            }
        }

        private void AutoDetect()
        {
            var ff = ToolLocator.FindFirefox(_ctx.Registry);
            if (ToolLocator.IsExe(ff)) FirefoxPath = ff;

            var vlc = ToolLocator.FindVlc(_ctx.Registry);
            if (ToolLocator.IsExe(vlc)) VlcPath = vlc;

            if (string.IsNullOrWhiteSpace(ProfilePath))
                ProfilePath = Path.Combine(AppPaths.Data, "firefox-profile");

            Refresh();
            Status = "已自动探测";
        }

        private void Save()
        {
            try
            {
                _cfg.Kill360.Enabled = Kill360Enabled;
                _cfg.Browser.Enabled = FirefoxEnabled;
                _cfg.Video.Enabled = VideoEnabled;

                _cfg.Browser.FirefoxPath = FirefoxPath;
                _cfg.Browser.ProfilePath = ProfilePath;
                _cfg.Video.VlcPath = VlcPath;

                if (string.IsNullOrWhiteSpace(_cfg.Browser.ProfilePath))
                    _cfg.Browser.ProfilePath = Path.Combine(AppPaths.Data, "firefox-profile");

                var ok = _cfg.Save();
                _proto.ReloadConfig();
                Status = ok ? "配置已保存到 D 盘" : "保存失败，检查磁盘权限";
            }
            catch (Exception ex)
            {
                Status = "保存失败：" + ex.Message;
            }
        }

        private void MarkDirty() => Status = "有未保存的改动";

        private static string Shorten(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "（默认）";
            try
            {
                var rel = AppPaths.Relativize(p);
                return rel.Length > 46 ? "…" + rel.Substring(rel.Length - 44) : rel;
            }
            catch { return p; }
        }
    }
}
