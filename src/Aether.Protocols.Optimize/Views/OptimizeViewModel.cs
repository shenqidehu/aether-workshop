using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aether.Capabilities.Process;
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
    ///
    /// v0.6：360 从「一个开关」变成四层（共存 / 启动压制 / 激进 / 引导），
    /// 每层一个开关；「检测 360」读一遍真实状态，含自保护。
    /// </summary>
    public sealed class OptimizeViewModel : ViewModelBase
    {
        private readonly IContext _ctx;
        private readonly OptimizeProtocol _proto;
        private readonly OptimizeConfig _cfg;

        private bool _coexistEnabled;
        private bool _startupSuppressEnabled;
        private bool _aggressiveEnabled;
        private bool _guidanceEnabled;
        private bool _qihooPresent;

        private bool _firefoxEnabled;
        private bool _videoEnabled;
        private string _firefoxPath = string.Empty;
        private string _profilePath = string.Empty;
        private string _vlcPath = string.Empty;
        private string _status = "就绪";

        private string _qihooSummary = string.Empty;
        private string _selfProtectSummary = string.Empty;
        private string _firefoxSummary = string.Empty;
        private string _videoSummary = string.Empty;
        private bool _firefoxOk;
        private bool _videoOk;

        public OptimizeViewModel(IContext ctx, OptimizeProtocol proto)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _proto = proto ?? throw new ArgumentNullException(nameof(proto));
            _cfg = proto.Config;

            _coexistEnabled = _cfg.Coexist.Enabled;
            _startupSuppressEnabled = _cfg.StartupSuppress.Enabled;
            _aggressiveEnabled = _cfg.Aggressive.Enabled;
            _guidanceEnabled = _cfg.Guidance.Enabled;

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
            DetectQihooCommand = new RelayCommand(DetectQihoo);
            Open360SettingsCommand = new RelayCommand(Open360Settings);

            Refresh();
        }

        // ------------------------------------------------------------ 绑定属性（360 四层）

        /// <summary>A 层 · 共存加固。</summary>
        public bool CoexistEnabled
        {
            get => _coexistEnabled;
            set { if (SetProperty(ref _coexistEnabled, value)) MarkDirty(); }
        }

        /// <summary>B 层 · 启动压制。</summary>
        public bool StartupSuppressEnabled
        {
            get => _startupSuppressEnabled;
            set { if (SetProperty(ref _startupSuppressEnabled, value)) MarkDirty(); }
        }

        /// <summary>C 层 · 激进模式（默认关）。</summary>
        public bool AggressiveEnabled
        {
            get => _aggressiveEnabled;
            set { if (SetProperty(ref _aggressiveEnabled, value)) MarkDirty(); }
        }

        /// <summary>D 层 · 精确引导。</summary>
        public bool GuidanceEnabled
        {
            get => _guidanceEnabled;
            set { if (SetProperty(ref _guidanceEnabled, value)) MarkDirty(); }
        }

        /// <summary>本机是否检测到 360（决定 360 分组的状态徽章）。</summary>
        public bool QihooPresent
        {
            get => _qihooPresent;
            private set => SetProperty(ref _qihooPresent, value);
        }

        public string QihooSummary
        {
            get => _qihooSummary;
            private set => SetProperty(ref _qihooSummary, value);
        }

        public string SelfProtectSummary
        {
            get => _selfProtectSummary;
            private set => SetProperty(ref _selfProtectSummary, value);
        }

        // ------------------------------------------------------------ 绑定属性（浏览器 / 视频）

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
        public RelayCommand DetectQihooCommand { get; }
        public RelayCommand Open360SettingsCommand { get; }

        // ------------------------------------------------------------ 探测

        /// <summary>重新读系统状态，刷新卡片上的徽章与摘要。</summary>
        public void Refresh()
        {
            var qh = OptimizeProtocol.Detect360(_ctx);
            ApplyQihoo(qh, null);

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

            var mediaReady = FirefoxOk && VideoOk;
            if (!qh.Present)
            {
                Status = mediaReady ? "未检测到 360 · 浏览器与视频关联已就绪" : "未检测到 360 · 浏览器与视频关联待处理";
            }
            else
            {
                Status = mediaReady ? "360 已检测到（压制 + 共存）· 浏览器与视频已就绪" : "有项目待处理，见上方提示";
            }
        }

        private void ApplyQihoo(QihooInfo qh, SelfProtectionState sp)
        {
            QihooPresent = qh != null && qh.Present;

            if (!QihooPresent)
            {
                QihooSummary = "未检测到 360，执行时整个 360 分组不会出现";
                SelfProtectSummary = "自保护：不适用";
                return;
            }

            QihooSummary = qh.Describe() + " · 压制配置下次开机生效";
            if (sp != null)
            {
                var note = string.IsNullOrWhiteSpace(sp.Note) ? string.Empty : "（" + sp.Note + "）";
                SelfProtectSummary = "自保护：" + sp.Describe() + note;
            }
            else if (string.IsNullOrWhiteSpace(SelfProtectSummary) || SelfProtectSummary == "自保护：不适用")
            {
                SelfProtectSummary = "自保护：点「检测 360」读取";
            }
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

        /// <summary>「检测 360」：额外读自保护状态（会起两个 sc 查服务，稍慢）。</summary>
        private void DetectQihoo()
        {
            var qh = OptimizeProtocol.Detect360(_ctx, readSelfProtection: true);
            ApplyQihoo(qh, qh.SelfProtection);

            var ver = qh.Version ?? string.Empty;
            if (!string.Equals(ver, _cfg.Detected360Version, StringComparison.Ordinal))
            {
                _cfg.Detected360Version = ver;
                _cfg.Save();
            }

            Status = qh.Present ? "已检测 360：" + qh.Describe() : "未检测到 360";
        }

        private void Open360Settings()
        {
            var ok = _proto.Open360Settings(_ctx);
            Status = ok
                ? "已尝试打开 360 设置页"
                : "没能打开 360 设置页（路径待取样确认）·请从托盘右键进入设置";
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
                // A / B / C / D 四层
                _cfg.Coexist.Enabled = CoexistEnabled;
                _cfg.StartupSuppress.Enabled = StartupSuppressEnabled;
                _cfg.Aggressive.Enabled = AggressiveEnabled;
                _cfg.Guidance.Enabled = GuidanceEnabled;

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
