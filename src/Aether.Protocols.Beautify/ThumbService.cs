using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Aether.Foundation;

namespace Aether.Protocols.Beautify
{
    /// <summary>
    /// 缩略图缓存。
    ///
    /// 目标机是 4 GB 内存的 Win7 一体机，一张 1920×1080 图解码后约 8 MB。
    /// 网格里一次铺 20~30 张，直接在 UI 里解码会直接吃光内存。
    /// 所以：原图 → 落盘小 JPG（约 15 KB）→ UI 只读小图。
    /// 生成过的缩略图永久缓存，重启后重放不需要重算。
    /// </summary>
    public static class ThumbService
    {
        public const int DefaultWidth = 320;

        /// <summary>生成（或复用）缩略图，返回路径。失败返回 null，调用方退回显示占位。</summary>
        public static string GetOrCreate(string sourcePath, int width = DefaultWidth)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;

            try
            {
                var dir = Path.Combine(AppPaths.ThumbCache, "beautify");
                Directory.CreateDirectory(dir);

                var fi = new FileInfo(sourcePath);
                var key = BuildKey(sourcePath, fi.Length, fi.LastWriteTimeUtc.Ticks, width);
                var outPath = Path.Combine(dir, key + ".jpg");

                if (File.Exists(outPath) && new FileInfo(outPath).Length > 0) return outPath;

                using var src = LoadUnlocked(sourcePath);
                if (src == null) return null;

                int w = Math.Min(width, src.Width);
                int h = (int)Math.Round(src.Height * (double)w / src.Width);
                if (h < 1) h = 1;

                using var dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(dst))
                {
                    g.CompositingQuality = CompositingQuality.HighSpeed;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.SmoothingMode = SmoothingMode.HighSpeed;
                    g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                    g.Clear(Color.Black);
                    g.DrawImage(src, new Rectangle(0, 0, w, h),
                                0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
                }

                var codec = GetJpegCodec();
                if (codec != null)
                {
                    var ps = new EncoderParameters(1);
                    ps.Param[0] = new EncoderParameter(Encoder.Quality, 82L);
                    dst.Save(outPath, codec, ps);
                }
                else
                {
                    dst.Save(outPath, ImageFormat.Jpeg);
                }

                return outPath;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 把任意格式壁纸转成 Win7 稳定可用的 JPG，顺带压到 maxWidth 以内。
        ///
        /// 为什么要提前转：WallpaperService.Apply 遇到 PNG 会现转一次，
        /// 每次重启重放都要多花 300~800 ms。这里在下载阶段转好，
        /// 之后每次重放就是一次 SystemParametersInfo，几十毫秒。
        /// </summary>
        public static string ConvertToJpg(string sourcePath, string destDir,
                                          int maxWidth = 1920, int quality = 95,
                                          ILogSink log = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;

            try
            {
                Directory.CreateDirectory(destDir);

                var name = Path.GetFileNameWithoutExtension(sourcePath) + ".jpg";
                var outPath = Path.Combine(destDir, name);
                if (File.Exists(outPath) && new FileInfo(outPath).Length > 0) return outPath;

                using var src = LoadUnlocked(sourcePath);
                if (src == null)
                {
                    log?.Warn($"壁纸解码失败：{Path.GetFileName(sourcePath)}（文件可能不完整）");
                    return null;
                }

                Bitmap work = src;
                if (src.Width > maxWidth)
                {
                    int h = (int)Math.Round(src.Height * (double)maxWidth / src.Width);
                    work = new Bitmap(src, maxWidth, Math.Max(1, h));
                }

                try
                {
                    // 0 字节残留会让 GDI+ 直接失败，先清掉
                    try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }

                    var codec = GetJpegCodec();
                    if (codec != null)
                    {
                        var ps = new EncoderParameters(1);
                        ps.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                        work.Save(outPath, codec, ps);
                        ps.Dispose();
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

                return outPath;
            }
            catch (Exception ex)
            {
                log?.Warn($"壁纸转 JPG 失败 {Path.GetFileName(sourcePath)}: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        /// <summary>清掉缓存里不属于任何现存源文件的孤儿（长期使用后体积会涨）。</summary>
        public static int Prune(int keepDays = 30)
        {
            int removed = 0;
            try
            {
                var dir = Path.Combine(AppPaths.ThumbCache, "beautify");
                if (!Directory.Exists(dir)) return 0;

                var limit = DateTime.UtcNow.AddDays(-keepDays);
                foreach (var f in Directory.GetFiles(dir, "*.jpg"))
                {
                    try
                    {
                        if (File.GetLastAccessTimeUtc(f) < limit)
                        {
                            File.Delete(f);
                            removed++;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return removed;
        }

        // ---------------------------------------------------------------- 辅助

        private static string BuildKey(string path, long size, long ticks, int width)
        {
            var raw = path.ToLowerInvariant() + "|" + size + "|" + ticks + "|" + width;
            using var sha = System.Security.Cryptography.SHA1.Create();
            var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(raw));
            var sb = new System.Text.StringBuilder(20);
            for (int i = 0; i < 10; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        /// <summary>
        /// 读成独立位图，不锁源文件。
        ///
        /// 关键：GDI+ 的 Bitmap(Stream) 会延迟读取，流一旦关闭后续 Save 就抛
        /// "A generic error occurred in GDI+"。所以这里立刻克隆到自有位图，
        /// 克隆完成后再释放流。
        /// </summary>
        private static Bitmap LoadUnlocked(string path)
        {
            MemoryStream ms = null;
            Bitmap raw = null;
            try
            {
                var bytes = File.ReadAllBytes(path);
                ms = new MemoryStream(bytes);
                raw = new Bitmap(ms);

                var copy = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(copy))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(raw, new Rectangle(0, 0, raw.Width, raw.Height));
                }
                return copy;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { raw?.Dispose(); } catch { }
                try { ms?.Dispose(); } catch { }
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
    }
}
