using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Aether.Foundation;

namespace Aether.Protocols.Optimize
{
    /// <summary>
    /// 一键优化协议的全部可持久化状态。
    ///
    /// 与美化协议同构：存的是"意图"不是"结果"。
    /// C 盘每次重启被还原，注册表写入全部丢失，
    /// 所以这里记录"要压制 360、要 Firefox 当默认、要 VLC 接管视频"，
    /// 重启后重放一遍即可。
    ///
    /// v0.6 重置（docs/11 §2）：360 在「C 盘还原 + 冰点类」环境下不可能被永久关闭
    /// —— 还原卡会把 IFEO、服务禁用、启动项压制连同 360 本体一起抹掉。
    /// 所以目标从「关掉 360」改为「压制 360 并与之共存」，配置按四层拆开：
    ///
    ///   A 层 <see cref="CoexistConfig"/>          共存加固（默认开，立即生效）
    ///   B 层 <see cref="StartupSuppressConfig"/>  启动压制（默认开，下次开机生效）
    ///   C 层 <see cref="AggressiveConfig"/>       运行时尝试（默认关，真机基本必败）
    ///   D 层 <see cref="GuidanceConfig"/>         精确引导（总是开，只读状态给步骤）
    ///
    /// 旧的单一节点 <c>kill360</c> 会被 <see cref="Load"/> 迁移成 C 层，
    /// 但 <c>enabled</c> 不迁移 —— C 层必须保持默认关闭，否则每次重放都会做一次注定失败的尝试。
    /// </summary>
    public sealed class OptimizeConfig
    {
        /// <summary>A 层 · 共存加固。</summary>
        public CoexistConfig Coexist { get; set; } = new CoexistConfig();

        /// <summary>B 层 · 启动压制。</summary>
        public StartupSuppressConfig StartupSuppress { get; set; } = new StartupSuppressConfig();

        /// <summary>C 层 · 激进模式（原 L1/L2/L3）。默认关。</summary>
        public AggressiveConfig Aggressive { get; set; } = new AggressiveConfig();

        /// <summary>D 层 · 精确引导。</summary>
        public GuidanceConfig Guidance { get; set; } = new GuidanceConfig();

        public BrowserConfig Browser { get; set; } = new BrowserConfig();
        public VideoConfig Video { get; set; } = new VideoConfig();

        /// <summary>最近一次探测到的 360 产品版本，仅用于界面展示，不参与决策。</summary>
        public string Detected360Version { get; set; } = string.Empty;

        public static string ConfigPath => Path.Combine(AppPaths.Config, "one-click-optimize.json");

        public static OptimizeConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var c = Json.LoadFile<OptimizeConfig>(ConfigPath);
                    if (c != null) return MigrateLegacy(c, ConfigPath).Normalize();
                }
            }
            catch { }
            return new OptimizeConfig().Normalize();
        }

        public bool Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Json.SaveFile(ConfigPath, this);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 是否没有任何可执行内容，全关时 Validate 直接拒绝执行。
        /// D 层（引导）不算 —— 它只读状态、给步骤，不写系统。
        /// </summary>
        public bool IsAllDisabled =>
            !Coexist.Enabled && !StartupSuppress.Enabled && !Aggressive.Enabled
            && !Browser.Enabled && !Video.Enabled;

        /// <summary>360 相关三层里是否有任意一层被打开。</summary>
        public bool AnyQihooLayerEnabled =>
            Coexist.Enabled || StartupSuppress.Enabled || Aggressive.Enabled;

        private OptimizeConfig Normalize()
        {
            Coexist ??= new CoexistConfig();
            StartupSuppress ??= new StartupSuppressConfig();
            Aggressive ??= new AggressiveConfig();
            Guidance ??= new GuidanceConfig();
            Browser ??= new BrowserConfig();
            Video ??= new VideoConfig();

            Coexist.TrustKeyCandidates ??= CoexistConfig.DefaultTrustKeyCandidates();
            Coexist.QuietSpecs ??= CoexistConfig.DefaultQuietSpecs();
            StartupSuppress.IfeoTargets ??= StartupSuppressConfig.DefaultIfeoTargets();
            StartupSuppress.Services ??= StartupSuppressConfig.DefaultServices();
            Aggressive.Processes ??= AggressiveConfig.DefaultProcesses();
            Video.Extensions ??= VideoConfig.DefaultExtensions();

            if (Coexist.TrustKeyCandidates.Count == 0)
                Coexist.TrustKeyCandidates = CoexistConfig.DefaultTrustKeyCandidates();
            if (Coexist.QuietSpecs.Count == 0)
                Coexist.QuietSpecs = CoexistConfig.DefaultQuietSpecs();
            if (StartupSuppress.IfeoTargets.Count == 0)
                StartupSuppress.IfeoTargets = StartupSuppressConfig.DefaultIfeoTargets();
            if (StartupSuppress.Services.Count == 0)
                StartupSuppress.Services = StartupSuppressConfig.DefaultServices();
            if (Aggressive.Processes.Count == 0)
                Aggressive.Processes = AggressiveConfig.DefaultProcesses();
            if (Video.Extensions.Count == 0)
                Video.Extensions = VideoConfig.DefaultExtensions();

            if (string.IsNullOrWhiteSpace(Coexist.TrustKeyConfirmed))
                Coexist.TrustKeyConfirmed = string.Empty;

            if (string.IsNullOrWhiteSpace(StartupSuppress.IfeoDebugger))
                StartupSuppress.IfeoDebugger = StartupSuppressConfig.DefaultIfeoDebugger;

            if (string.IsNullOrWhiteSpace(Browser.ProfilePath))
                Browser.ProfilePath = Path.Combine(AppPaths.Data, "firefox-profile");

            return this;
        }

        /// <summary>
        /// 迁移 v0.4/v0.5 的单一 <c>kill360</c> 节点到 C 层。
        ///
        /// 只迁移进程清单：<c>enabled</c> / <c>removeStartup</c> 一律不迁移。
        ///   · <c>enabled</c> 不迁移 —— C 层默认必须关，旧配置里它恒为 true。
        ///   · <c>removeStartup</c> 不迁移 —— 启动项压制属于 B 层，B 层默认就开。
        /// 已经有了 <c>aggressive</c> 节点就不再迁移，避免反复覆盖用户的新选择。
        /// </summary>
        private static OptimizeConfig MigrateLegacy(OptimizeConfig cfg, string path)
        {
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text)) return cfg;
                if (!Json.TryParse(text, out var doc) || doc == null) return cfg;

                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return cfg;

                    bool hasNew = root.TryGetProperty("aggressive", out _)
                                  || root.TryGetProperty("startupSuppress", out _)
                                  || root.TryGetProperty("coexist", out _);
                    if (hasNew) return cfg;

                    if (!root.TryGetProperty("kill360", out var legacy)
                        || legacy.ValueKind != JsonValueKind.Object) return cfg;

                    if (legacy.TryGetProperty("processes", out var procs)
                        && procs.ValueKind == JsonValueKind.Array)
                    {
                        var list = new List<string>();
                        foreach (var e in procs.EnumerateArray())
                        {
                            if (e.ValueKind != JsonValueKind.String) continue;
                            var s = e.GetString();
                            if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
                        }
                        if (list.Count > 0) cfg.Aggressive.Processes = list;
                    }
                }
            }
            catch { }
            return cfg;
        }
    }

    // ======================================================================
    // A 层 · 共存加固
    // ======================================================================

    /// <summary>
    /// A 层：让工具箱自己不被 360 拦。
    ///
    /// 手段只有两个，都不对抗 360：
    ///   1. 把工具箱目录塞进 360 信任区（360 不再拦这个目录里的进程与注册表写入）
    ///   2. 关掉 360 的推广位 / 悬浮窗 / 热点资讯 / 开机加速提示（纯用户体验）
    ///
    /// ⚠ 键路径全部「待取样确认」。360 的信任区与设置项位置随版本变化，
    /// 必须先用 tools/probe-360.ps1 在真机取样，再把确认过的键填进
    /// <see cref="TrustKeyConfirmed"/>，否则本层只会挑"已经存在"的候选键写入。
    /// </summary>
    public sealed class CoexistConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>把工具箱目录加入 360 信任区。</summary>
        public bool TrustToolboxDirectory { get; set; } = true;

        /// <summary>关闭推广位 / 悬浮窗 / 热点资讯 / 开机加速提示。</summary>
        public bool QuietPromotions { get; set; } = true;

        /// <summary>
        /// 已经取样确认过的信任区键路径（相对 HKLM，空表示还没确认）。
        /// 填了就只用这一个键，不再遍历候选。
        /// </summary>
        public string TrustKeyConfirmed { get; set; } = string.Empty;

        /// <summary>信任区键候选（相对 HKLM）。第一个真实存在的键胜出。</summary>
        public List<string> TrustKeyCandidates { get; set; } = DefaultTrustKeyCandidates();

        /// <summary>关闭推广位的写入项，Note 全是「待取样确认」。</summary>
        public List<RegWriteSpec> QuietSpecs { get; set; } = DefaultQuietSpecs();

        /// <summary>待取样确认。</summary>
        public static List<string> DefaultTrustKeyCandidates() => new List<string>
        {
            @"SOFTWARE\360Safe\safemon",
            @"SOFTWARE\WOW6432Node\360Safe\safemon",
            @"SOFTWARE\360Safe",
            @"SOFTWARE\WOW6432Node\360Safe"
        };

        /// <summary>待取样确认：360 的推广位/热点资讯开关位置随版本变化。</summary>
        public static List<RegWriteSpec> DefaultQuietSpecs() => new List<RegWriteSpec>
        {
            new RegWriteSpec
            {
                Hive = "HKLM", Key = @"SOFTWARE\360Safe\safemon",
                Name = "PopWnd", Value = 0, Note = "待取样确认"
            },
            new RegWriteSpec
            {
                Hive = "HKCU", Key = @"Software\360Safe\safemon",
                Name = "PopWnd", Value = 0, Note = "待取样确认"
            },
            new RegWriteSpec
            {
                Hive = "HKLM", Key = @"SOFTWARE\360Safe\safemon",
                Name = "HotNews", Value = 0, Note = "待取样确认"
            },
            new RegWriteSpec
            {
                Hive = "HKLM", Key = @"SOFTWARE\360Safe\safemon",
                Name = "SpeedUpTip", Value = 0, Note = "待取样确认"
            }
        };
    }

    /// <summary>
    /// 一条注册表写入项。
    /// <see cref="Note"/> 是来源标注 —— 未取样确认的项必须写「待取样确认」，
    /// 不许在文档或界面里假装已验证。
    /// </summary>
    public sealed class RegWriteSpec
    {
        /// <summary>"HKLM" 或 "HKCU"。</summary>
        public string Hive { get; set; } = "HKLM";

        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }

        /// <summary>来源标注：「待取样确认」/「probe-360.ps1 取样确认」。</summary>
        public string Note { get; set; } = "待取样确认";

        public bool Enabled { get; set; } = true;
    }

    // ======================================================================
    // B 层 · 启动压制
    // ======================================================================

    /// <summary>
    /// B 层：让 360 下次开机"启动不起来"，而不是把它从系统里删掉。
    ///
    /// 四个手段（任一成功都算这一层没白做）：
    ///   · IFEO <c>Debugger</c> 重定向  —— 目标 exe 一启动就被替换成无害程序
    ///   · 服务 <c>Start=4</c>          —— 服务不再随系统加载
    ///   · Run / RunOnce 键压制        —— 去掉开机自启
    ///   · 计划任务禁用                 —— 去掉定时拉起
    ///
    /// 全部「下次开机生效」，且**下次开机可能被还原卡抹掉** —— 这是预期内的。
    /// 计划描述与执行结果都必须带「（重启后生效）」。
    /// </summary>
    public sealed class StartupSuppressConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>IFEO Debugger 重定向。</summary>
        public bool UseIfeo { get; set; } = true;

        /// <summary>被重定向的映像名（带 .exe）。</summary>
        public List<string> IfeoTargets { get; set; } = DefaultIfeoTargets();

        /// <summary>重定向目标。写成系统自带的 systray.exe：启动后立刻退出，等于"启动了但没启动"。</summary>
        public string IfeoDebugger { get; set; } = DefaultIfeoDebugger;

        /// <summary>服务 Start=4（禁用）。</summary>
        public bool SetServiceDisabled { get; set; } = true;

        /// <summary>360 相关服务名。服务名随版本变化，probe-360.ps1 会导出现网真实列表。</summary>
        public List<string> Services { get; set; } = DefaultServices();

        /// <summary>Run / RunOnce 键里的 360 条目压制（删除值，写前自动快照）。</summary>
        public bool SuppressRunKeys { get; set; } = true;

        /// <summary>计划任务里的 360 条目禁用。</summary>
        public bool DisableScheduledTasks { get; set; } = true;

        public const string DefaultIfeoDebugger = @"%SystemRoot%\System32\systray.exe";

        public static List<string> DefaultIfeoTargets() => new List<string>
        {
            "360tray.exe",
            "360Safe.exe",
            "QHSafeTray.exe",
            "QHActiveDefense.exe",
            "360sd.exe"
        };

        public static List<string> DefaultServices() => new List<string>
        {
            "360rp",
            "ZhuDongFangYu",
            "360sd",
            "QHActiveDefense",
            "360Box",
            "360Safe"
        };
    }

    // ======================================================================
    // C 层 · 激进模式（原 Kill360Config）
    // ======================================================================

    /// <summary>
    /// C 层：原来的 L1/L2/L3 三级降级，改叫「激进模式」，**默认关闭**。
    ///
    /// 真机结果（docs/11 §2.1）：
    ///   L1 Process.Kill  → Access Denied（360Box / 360AntiHacker 内核回调拦截）
    ///   L2 taskkill      → 同上（内部也是 TerminateProcess）
    ///   L3 sc stop       → 拒绝（驱动拒绝 SERVICE_CONTROL_STOP）
    ///   即使成功          → 3 秒后 QHWatchdog 拉起
    ///
    /// 失败不是 bug，是设计内的预期 —— 所以失败报 <c>Skip</c>，不报 <c>Fail</c>。
    /// </summary>
    public sealed class AggressiveConfig
    {
        /// <summary>默认关。真机基本必败，开着只会污染结果列表。</summary>
        public bool Enabled { get; set; }

        /// <summary>进程名，可带或不带 .exe。</summary>
        public List<string> Processes { get; set; } = DefaultProcesses();

        /// <summary>L3：结束进程后顺带 `sc stop` 防护服务。</summary>
        public bool StopServices { get; set; } = true;

        /// <summary>
        /// 360 的进程矩阵。默认值覆盖安全卫士、杀毒、浏览器、软件管家、
        /// 主动防御服务与看门狗。用户可以在界面上勾选。
        /// </summary>
        public static List<string> DefaultProcesses() => new List<string>
        {
            "360tray",          // 安全卫士托盘
            "360sd",            // 360 杀毒
            "360Safe",          // 安全卫士主程序
            "360se",            // 360 安全浏览器
            "360rp",            // 实时防护
            "360sdupd",         // 升级程序
            "360speedld",       // 极速浏览器
            "360leakfixer",     // 漏洞修复
            "360SoftMgrLite",   // 软件管家精简版
            "SoftMgrLite",      // 软件管家
            "QHSafeTray",       // 360 托盘（新版命名）
            "QHActiveDefense",  // 主动防御
            "QHWatchdog",       // 看门狗
            "ZhuDongFangYu",    // 主动防御服务
            "LiveUpdate360",    // 升级
            "QHClient"          // 企业版客户端
        };
    }

    // ======================================================================
    // D 层 · 精确引导
    // ======================================================================

    /// <summary>
    /// D 层：不做任何对抗，只回答"现在到底什么状态、你该点哪里"。
    ///
    /// 读自保护状态 → 拼出可照做的手动步骤 → 提供一键打开 360 设置页的入口。
    /// 这一层永远打开：它是唯一在真机上确定有效的手段。
    /// </summary>
    public sealed class GuidanceConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>允许界面上一键打开 360 设置页。</summary>
        public bool AllowOpenSettings { get; set; } = true;

        /// <summary>交给 360 的设置页命令行，空表示自动探测。待取样确认。</summary>
        public string SettingsPageCommand { get; set; } = string.Empty;
    }

    // ======================================================================
    // 默认浏览器 / 视频关联（未改动）
    // ======================================================================

    /// <summary>默认浏览器。</summary>
    public sealed class BrowserConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>firefox.exe 绝对路径，空表示自动探测。</summary>
        public string FirefoxPath { get; set; } = string.Empty;

        /// <summary>profile 目录，默认落在 D 盘 data\firefox-profile。</summary>
        public string ProfilePath { get; set; } = string.Empty;

        /// <summary>启动时带上 -profile 参数，让配置和历史都留在 D 盘。</summary>
        public bool UseProfile { get; set; } = true;

        /// <summary>写入 http/https 协议关联。</summary>
        public bool SetAsDefault { get; set; } = true;
    }

    /// <summary>视频文件关联到 VLC。</summary>
    public sealed class VideoConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>vlc.exe 绝对路径，空表示自动探测。</summary>
        public string VlcPath { get; set; } = string.Empty;

        public List<string> Extensions { get; set; } = DefaultExtensions();

        public static List<string> DefaultExtensions() => new List<string>
        {
            ".mp4", ".mkv", ".avi", ".flv", ".wmv", ".mov",
            ".rmvb", ".rm", ".ts", ".m4v", ".webm", ".mpg",
            ".mpeg", ".3gp", ".f4v", ".asf"
        };
    }
}
