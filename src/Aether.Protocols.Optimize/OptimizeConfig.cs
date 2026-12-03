using System;
using System.Collections.Generic;
using System.IO;
using Aether.Foundation;

namespace Aether.Protocols.Optimize
{
    /// <summary>
    /// 一键优化协议的全部可持久化状态。
    ///
    /// 与美化协议同构：存的是"意图"不是"结果"。
    /// C 盘每次重启被还原，注册表写入全部丢失，
    /// 所以这里记录"要把 360 关掉、要 Firefox 当默认、要 VLC 接管视频"，
    /// 重启后重放一遍即可。
    /// </summary>
    public sealed class OptimizeConfig
    {
        public Kill360Config Kill360 { get; set; } = new Kill360Config();
        public BrowserConfig Browser { get; set; } = new BrowserConfig();
        public VideoConfig Video { get; set; } = new VideoConfig();

        public static string ConfigPath => Path.Combine(AppPaths.Config, "one-click-optimize.json");

        public static OptimizeConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var c = Json.LoadFile<OptimizeConfig>(ConfigPath);
                    if (c != null) return c.Normalize();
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

        /// <summary>是否三项全关，全关时 Validate 直接拒绝执行。</summary>
        public bool IsAllDisabled =>
            !Kill360.Enabled && !Browser.Enabled && !Video.Enabled;

        private OptimizeConfig Normalize()
        {
            Kill360 ??= new Kill360Config();
            Browser ??= new BrowserConfig();
            Video ??= new VideoConfig();

            Kill360.Processes ??= Kill360Config.DefaultProcesses();
            Video.Extensions ??= VideoConfig.DefaultExtensions();

            if (Kill360.Processes.Count == 0) Kill360.Processes = Kill360Config.DefaultProcesses();
            if (Video.Extensions.Count == 0) Video.Extensions = VideoConfig.DefaultExtensions();

            if (string.IsNullOrWhiteSpace(Browser.ProfilePath))
                Browser.ProfilePath = Path.Combine(AppPaths.Data, "firefox-profile");

            return this;
        }
    }

    /// <summary>360 全家桶清理。</summary>
    public sealed class Kill360Config
    {
        public bool Enabled { get; set; } = true;

        /// <summary>进程名，可带或不带 .exe。</summary>
        public List<string> Processes { get; set; } = DefaultProcesses();

        /// <summary>顺带清掉开机启动项（Run 键 + 启动文件夹）。</summary>
        public bool RemoveStartup { get; set; } = true;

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
