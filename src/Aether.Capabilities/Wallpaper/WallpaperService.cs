using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Aether.Foundation;
using Aether.Capabilities.Registry;

namespace Aether.Capabilities.Wallpaper
{
    /// <summary>
    /// 壁纸设置。
    ///
    /// Win7 的坑（见 docs §6.5）：
    ///   1. 对 PNG 兼容性差，偶发黑屏 → 统一转 JPG 或 24bit BMP
    ///   2. 没有 IDesktopWallpaper（Win8+ 才有）→ 只保证单屏
    ///   3. 壁纸路径必须指向 D 盘，否则重启被还原后是死链
    /// </summary>
    public sealed class WallpaperService
    {
        private readonly ILogSink _log;
        private readonly RegistryService _reg;

        private const uint SPI_SETDESKWALLPAPER = 0x0014;
        private const uint SPIF_UPDATEINIFILE = 0x01;
        private const uint SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam,
                                                        string pvParam, uint fWinIni);

        /// <summary>原壁纸备份文件（D 盘，重启不被还原）。</summary>
        public static string BackupFile =>
            Path.Combine(AppPaths.Backup, "wallpaper", "original.json");

        public WallpaperService(ILogSink log = null, RegistryService reg = null)
        {
            _log = log ?? NullLogSink.Instance;
            _reg = reg ?? new RegistryService(_log);
        }

        // ---------------------------------------------------------------- 读

        /// <summary>当前壁纸的绝对路径（读注册表，不是猜）。</summary>
        public string Current
        {
            get
            {
                try
                {
                    var v = _reg.GetString(Hive.HKCU, @"Control Panel\Desktop", "Wallpaper");
                    return string.IsNullOrWhiteSpace(v) ? null : v;
                }
                catch { return null; }
            }
        }

        public bool IsApplied(string expectedPath)
        {
            if (string.IsNullOrWhiteSpace(expectedPath)) return false;
            var cur = Current;
            if (string.IsNullOrWhiteSpace(cur)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(cur), Path.GetFullPath(expectedPath),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 当前壁纸指向的文件是否已不存在（黑屏风险）。
        /// 还原系统环境下高频出现：注册表被还原成死链，但文件早已不在。
        /// </summary>
        public bool IsCurrentBroken()
        {
            var cur = Current;
            if (string.IsNullOrWhiteSpace(cur)) return false;   // 纯色背景，不算故障
            try { return !File.Exists(cur); }
            catch { return true; }
        }

        // ---------------------------------------------------------------- 备份 / 还原

        /// <summary>
        /// 记录"换壁纸之前"的原壁纸。幂等：已备份过就不再覆盖，
        /// 否则重放多次会把工具自己设的壁纸当成原壁纸。
        /// 返回 true 表示本次新写了备份。
        /// </summary>
        public bool BackupOriginal(bool force = false)
        {
            if (!force && File.Exists(BackupFile)) return false;

            try
            {
                var cur = Current;
                var rec = new OriginalWallpaper
                {
                    BackedUpAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Wallpaper  = cur,
                    Existed    = !string.IsNullOrWhiteSpace(cur) && File.Exists(cur),
                    StyleText  = _reg.GetString(Hive.HKCU, @"Control Panel\Desktop", "WallpaperStyle"),
                    TileText   = _reg.GetString(Hive.HKCU, @"Control Panel\Desktop", "TileWallpaper"),
                };

                var dir = Path.GetDirectoryName(BackupFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var tmp = BackupFile + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(rec), new System.Text.UTF8Encoding(false));
                File.Move(tmp, BackupFile, true);

                _log.Info($"已备份原壁纸：{(string.IsNullOrWhiteSpace(cur) ? "(纯色)" : cur)}");
                return true;
            }
            catch (Exception ex)
            {
                // 备份失败不能中断设壁纸，但要留痕
                _log.Warn($"备份原壁纸失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>是否已经备份过原壁纸。</summary>
        public bool HasBackup
        {
            get { try { return File.Exists(BackupFile); } catch { return false; } }
        }

        /// <summary>
        /// 还原到备份时的壁纸。备份里记录的是纯色背景就回退到纯色。
        /// 返回 true 表示还原成功。
        /// </summary>
        public bool Restore()
        {
            if (!PermissionGuard.Allow(PermissionNames.DesktopWallpaper, "还原壁纸", _log))
                return false;

            if (!HasBackup)
            {
                _log.Warn("没有原壁纸备份，无法还原");
                return false;
            }

            try
            {
                var rec = Json.Deserialize<OriginalWallpaper>(File.ReadAllText(BackupFile));
                if (rec == null)
                {
                    _log.Error("原壁纸备份内容损坏");
                    return false;
                }

                // 先恢复样式，再恢复壁纸
                try
                {
                    if (!string.IsNullOrEmpty(rec.StyleText))
                        _reg.SetString(Hive.HKCU, @"Control Panel\Desktop", "WallpaperStyle", rec.StyleText);
                    if (!string.IsNullOrEmpty(rec.TileText))
                        _reg.SetString(Hive.HKCU, @"Control Panel\Desktop", "TileWallpaper", rec.TileText);
                }
                catch (Exception ex) { _log.Warn($"恢复壁纸样式失败：{ex.Message}"); }

                if (string.IsNullOrWhiteSpace(rec.Wallpaper))
                {
                    var okClear = Clear();
                    if (okClear) _log.Info("已还原为纯色背景");
                    return okClear;
                }

                if (!File.Exists(rec.Wallpaper))
                {
                    // 原图不在了：退回纯色比留一张死链更安全
                    _log.Warn($"原壁纸文件已不存在，回退纯色：{rec.Wallpaper}");
                    return Clear();
                }

                bool ok = SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, rec.Wallpaper,
                                               SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                if (!ok)
                {
                    _log.Error($"还原壁纸失败，Win32 错误码 {Marshal.GetLastWin32Error()}");
                    return false;
                }

                if (IsApplied(rec.Wallpaper)) _log.Info($"壁纸已还原：{rec.Wallpaper}");
                else _log.Warn("还原调用成功但读回不一致");

                return true;
            }
            catch (Exception ex)
            {
                _log.Error($"还原壁纸失败：{ex.Message}", ex);
                return false;
            }
        }

        /// <summary>原壁纸备份记录。</summary>
        public sealed class OriginalWallpaper
        {
            public string BackedUpAt { get; set; }
            public string Wallpaper  { get; set; }
            public bool   Existed    { get; set; }
            public string StyleText  { get; set; }
            public string TileText   { get; set; }
        }

        // ---------------------------------------------------------------- 设置

        /// <summary>
        /// 设置壁纸。自动把不兼容格式（PNG/WebP）转成 JPG。
        /// 返回实际生效的文件路径。
        /// </summary>
        public string Apply(string imagePath, WallpaperStyle style = WallpaperStyle.Fill)
        {
            // W7：能力层权限断言（native 私有动作不经指令表，靠这里兜底）。
            if (!PermissionGuard.Allow(PermissionNames.DesktopWallpaper, "更换壁纸 " + (imagePath ?? ""), _log))
                return null;

            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                _log.Warn($"壁纸文件不存在：{imagePath}");
                return null;
            }

            var finalPath = imagePath;

            // 改之前先记下原壁纸，只记一次（幂等）。
            // 必须在 ApplyStyle 之前，否则备份到的是工具自己写的样式。
            BackupOriginal();

            try
            {
                // Win7 对 PNG 兼容性差，统一转 JPG
                var ext = Path.GetExtension(imagePath).ToLowerInvariant();
                if (ext != ".jpg" && ext != ".jpeg" && ext != ".bmp")
                {
                    finalPath = ConvertToCompatible(imagePath);
                    if (finalPath == null) return null;
                }
            }
            catch (Exception ex)
            {
                _log.Error($"壁纸格式转换失败：{ex.Message}", ex);
                return null;
            }

            try
            {
                // 先写样式，再设壁纸
                ApplyStyle(style);

                bool ok = SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, finalPath,
                                               SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                if (!ok)
                {
                    var err = Marshal.GetLastWin32Error();
                    _log.Error($"SystemParametersInfo 失败，Win32 错误码 {err}");
                    return null;
                }

                // 读回验证
                if (IsApplied(finalPath))
                {
                    _log.Info($"壁纸已更换：{AppPaths.Relativize(finalPath)}");
                }
                else
                {
                    _log.Warn("壁纸调用成功但读回不一致，可能被其他程序改回去了");
                }

                return finalPath;
            }
            catch (Exception ex)
            {
                _log.Error($"设置壁纸失败：{ex.Message}", ex);
                return null;
            }
        }

        /// <summary>清空壁纸（回到纯色背景）。</summary>
        public bool Clear()
        {
            if (!PermissionGuard.Allow(PermissionNames.DesktopWallpaper, "清除壁纸", _log))
                return false;

            try
            {
                return SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, string.Empty,
                                            SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 转换

        private string ConvertToCompatible(string sourcePath)
        {
            try
            {
                var dir = Path.Combine(AppPaths.Wallpapers);
                Directory.CreateDirectory(dir);

                var name = Path.GetFileNameWithoutExtension(sourcePath) + ".jpg";
                var outPath = Path.Combine(dir, name);

                using var src = new Bitmap(sourcePath);

                // 大图先降到 1920 宽以内，省内存也够用
                int maxW = 1920;
                Bitmap work = src;
                if (src.Width > maxW)
                {
                    int h = (int)(src.Height * (double)maxW / src.Width);
                    work = new Bitmap(src, maxW, h);
                }

                try
                {
                    var codec = GetJpegCodec();
                    if (codec != null)
                    {
                        var ps = new EncoderParameters(1);
                        ps.Param[0] = new EncoderParameter(Encoder.Quality, 95L);
                        work.Save(outPath, codec, ps);
                    }
                    else
                    {
                        work.Save(outPath, ImageFormat.Jpeg);
                    }
                }
                finally
                {
                    if (!ReferenceEquals(work, src)) work.Dispose();
                }

                _log.Info($"壁纸已转换：{Path.GetFileName(sourcePath)} -> {Path.GetFileName(outPath)}");
                return outPath;
            }
            catch (Exception ex)
            {
                _log.Error($"壁纸转换失败：{ex.Message}", ex);
                return null;
            }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            try
            {
                foreach (var c in ImageCodecInfo.GetImageEncoders())
                {
                    if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------- 样式

        public enum WallpaperStyle
        {
            Center = 0,
            Tile = 1,
            Stretch = 2,
            Fit = 6,
            Fill = 10
        }

        private void ApplyStyle(WallpaperStyle style)
        {
            try
            {
                string s, t;
                switch (style)
                {
                    case WallpaperStyle.Center:  s = "0"; t = "0"; break;
                    case WallpaperStyle.Tile:    s = "0"; t = "1"; break;
                    case WallpaperStyle.Stretch: s = "2"; t = "0"; break;
                    case WallpaperStyle.Fit:     s = "6"; t = "0"; break;
                    default:                     s = "10"; t = "0"; break;
                }
                _reg.SetString(Hive.HKCU, @"Control Panel\Desktop", "WallpaperStyle", s);
                _reg.SetString(Hive.HKCU, @"Control Panel\Desktop", "TileWallpaper", t);
            }
            catch { }
        }
    }
}
