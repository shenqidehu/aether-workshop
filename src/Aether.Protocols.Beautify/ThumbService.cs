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

                if (IsValidJpeg(outPath)) return outPath;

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

                SaveJpegAtomic(dst, outPath, 82L);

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
                if (IsValidJpeg(outPath)) return outPath;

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
                    SaveJpegAtomic(work, outPath, quality);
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

        /// <summary>
        /// 原子写 JPG：先写同目录临时文件，落盘成功后再替换目标。
        ///
        /// 为什么必须这样做：教室机器随时可能被直接关机/双击关闭，
        /// 而后台预取还在写缩略图。直接 Save(outPath) 会留下半截文件，
        /// 下次启动 "已存在且非空" 判定为已缓存，破图就永久修不回来了。
        /// File.Move(overwrite) 在同卷上是原子的，半截文件只会留在 .tmp 上。
        /// </summary>
        private static void SaveJpegAtomic(Bitmap bmp, string outPath, long quality)
        {
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmp = outPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                var codec = GetJpegCodec();
                if (codec != null)
                {
                    using var ps = new EncoderParameters(1);
                    ps.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                    bmp.Save(tmp, codec, ps);
                }
                else
                {
                    bmp.Save(tmp, ImageFormat.Jpeg);
                }

                File.Move(tmp, outPath, true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// 判断磁盘上的 JPG 是否完整：头部 SOI(FF D8) + 尾部 EOI(FF D9)。
        /// 只读 2+2 字节，用来识别上次崩溃留下的半截文件。
        /// </summary>
        public static bool IsValidJpeg(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 4) return false;

                int b0 = fs.ReadByte(), b1 = fs.ReadByte();
                if (b0 != 0xFF || b1 != 0xD8) return false;

                fs.Seek(-2, SeekOrigin.End);
                int e0 = fs.ReadByte(), e1 = fs.ReadByte();
                return e0 == 0xFF && e1 == 0xD9;
            }
            catch { return false; }
        }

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
