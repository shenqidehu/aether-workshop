using System;
using System.Collections.Generic;
using System.IO;
using Aether.Foundation;

namespace Aether.Protocols.Beautify
{
    /// <summary>
    /// 美化协议的全部可持久化状态。
    ///
    /// 设计前提：C 盘每次重启被还原，只有 D 盘留着。
    /// 所以这里存的全是"意图"，不是"结果"——
    /// 重启后协议重新跑一遍，把意图重新落到系统上。
    /// </summary>
    public sealed class BeautifyConfig
    {
        public WallpaperConfig Wallpaper { get; set; } = new WallpaperConfig();
        public IconConfig Icons { get; set; } = new IconConfig();
        public RepoConfig Repo { get; set; } = new RepoConfig();

        /// <summary>上次同步仓库的时间，用于判断缓存是否过期。</summary>
        public string LastSyncUtc { get; set; } = string.Empty;

        public static string ConfigPath => Path.Combine(AppPaths.Config, "desktop-beautify.json");

        public static BeautifyConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var c = Json.LoadFile<BeautifyConfig>(ConfigPath);
                    if (c != null) return c.Normalize();
                }
            }
            catch { }
            return new BeautifyConfig().Normalize();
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

        private BeautifyConfig Normalize()
        {
            Wallpaper ??= new WallpaperConfig();
            Icons ??= new IconConfig();
            Repo ??= new RepoConfig();
            Icons.Assignments ??= new List<IconAssignment>();
            return this;
        }
    }

    public sealed class WallpaperConfig
    {
        public bool Enabled { get; set; } = true;

        /// <summary>仓库清单里的条目 id，如 wp-001。</summary>
        public string ItemId { get; set; } = string.Empty;

        /// <summary>本地文件绝对路径（落在 D 盘 assets 下）。</summary>
        public string LocalPath { get; set; } = string.Empty;

        /// <summary>Center / Tile / Stretch / Fit / Fill</summary>
        public string Style { get; set; } = "Fill";

        public bool IsUsable =>
            Enabled && !string.IsNullOrWhiteSpace(LocalPath) && File.Exists(LocalPath);
    }

    /// <summary>一个 .lnk 的图标替换意图。</summary>
    public sealed class IconAssignment
    {
        /// <summary>快捷方式文件名（含 .lnk）。跨还原匹配靠它，因为用户名可能变。</summary>
        public string LinkFileName { get; set; } = string.Empty;

        /// <summary>上次记录的绝对路径，文件名匹配不到时兜底。</summary>
        public string LinkPath { get; set; } = string.Empty;

        public string IconId { get; set; } = string.Empty;

        /// <summary>本地 ICO 绝对路径。</summary>
        public string LocalPath { get; set; } = string.Empty;

        /// <summary>替换前的图标位置，用于回滚。</summary>
        public string OriginalIconPath { get; set; } = string.Empty;
        public int OriginalIconIndex { get; set; }
    }

    public sealed class IconConfig
    {
        public bool Enabled { get; set; } = true;
        public List<IconAssignment> Assignments { get; set; } = new List<IconAssignment>();

        public IconAssignment Find(string linkFileName)
        {
            if (string.IsNullOrWhiteSpace(linkFileName)) return null;
            foreach (var a in Assignments)
            {
                if (string.Equals(a.LinkFileName, linkFileName, StringComparison.OrdinalIgnoreCase))
                    return a;
            }
            return null;
        }
    }

    public sealed class RepoConfig
    {
        public string Owner { get; set; } = "shenqidehu";
        public string Repo { get; set; } = "aether-workshop";
        public string Branch { get; set; } = "main";

        /// <summary>壁纸目录（仓库内相对路径）。v0.6 起素材统一归并到 assets/ 下。</summary>
        public string WallpaperDir { get; set; } = "assets/wallpapers";

        /// <summary>图标目录（仓库内相对路径）。v0.6 起素材统一归并到 assets/ 下。</summary>
        public string IconDir { get; set; } = "assets/icons";

        // 兼容说明：v0.4.2 及更早版本把素材放在仓库根的 wallpapers/ 与 icons/。
        // 这些版本读的是自己 data/config/repo.json 里的目录名，改仓库布局不影响它们；
        // 但反过来，新版本遇到旧配置文件时也要能回退到旧路径 —— 见 RepoCatalogService.FallbackDirs。

        /// <summary>清单缓存有效期（分钟）。0 = 每次都拉。</summary>
        public int CacheMinutes { get; set; } = 60;

        public string RawBase =>
            $"https://raw.githubusercontent.com/{Owner}/{Repo}/{Branch}";
    }
}
