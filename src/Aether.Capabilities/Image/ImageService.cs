using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Aether.Foundation;

namespace Aether.Capabilities.Image
{
    /// <summary>
    /// 图片格式互转。声明式 Image.convert 指令与壁纸落盘共用。
    ///
    /// 为什么要单独一个服务：Win7 桌面壁纸对 PNG 兼容性差（部分版本直接黑屏），
    /// 必须统一转成 JPG 或 BMP。转 JPG 时还要处理 32bpp 带 alpha 的源图 ——
    /// 直接存会让透明区域变黑，所以先铺白底。
    /// </summary>
    public sealed class ImageService
    {
        private readonly ILogSink _log;

        /// <summary>默认 JPEG 质量。95 在 1920×1080 上约 300 KB，肉眼无损。</summary>
        public const long DefaultQuality = 95;

        public ImageService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        // ---------------------------------------------------------------- 查询

        /// <summary>取图片尺寸。失败返回 false，w/h 为 0。</summary>
        public bool TryGetSize(string path, out int width, out int height)
        {
            width = 0; height = 0;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

            try
            {
                using var bmp = LoadUnlocked(path);
                if (bmp == null) return false;
                width = bmp.Width;
                height = bmp.Height;
                return true;
            }
            catch (Exception ex)
            {
                _log.Debug($"读取图片尺寸失败 {Path.GetFileName(path)}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 从文件读 Bitmap，读完立刻释放文件句柄。
        /// GDI+ 的 Bitmap 会一直锁着源文件直到对象 Dispose，
        /// 而缩略图和格式转换都需要在之后删除或覆写源文件，所以必须先拷到内存流。
        /// </summary>
        public Bitmap LoadUnlocked(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                using var ms = new MemoryStream(bytes);
                using var tmp = new Bitmap(ms);
                // 再克隆一次，彻底脱离流
                return new Bitmap(tmp);
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- 转换

        /// <summary>
        /// 转换图片格式。目标格式由 destPath 的扩展名决定（.jpg/.jpeg/.png/.bmp/.gif）。
        /// maxWidth &gt; 0 时按比例缩放到该宽度。返回是否成功。
        /// </summary>
        public bool Convert(string sourcePath, string destPath, long quality = 0, int maxWidth = 0)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destPath))
                return false;
            if (!File.Exists(sourcePath))
            {
                _log.Warn($"源图不存在：{sourcePath}");
                return false;
            }

            if (quality <= 0) quality = DefaultQuality;

            try
            {
                using var src = LoadUnlocked(sourcePath);
                if (src == null)
                {
                    _log.Error($"图片解码失败：{Path.GetFileName(sourcePath)}");
                    return false;
                }

                int w = src.Width, h = src.Height;
                if (maxWidth > 0 && w > maxWidth)
                {
                    h = (int)Math.Round(h * (double)maxWidth / w);
                    w = maxWidth;
                }

                var ext = (Path.GetExtension(destPath) ?? string.Empty).ToLowerInvariant();
                var dir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                using var canvas = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(canvas))
                {
                    g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

                    // 源图带 alpha 时，不铺底会让透明区域在 JPG/BMP 里变黑
                    g.Clear(Color.White);
                    g.DrawImage(src, new Rectangle(0, 0, w, h));
                }

                SaveAtomic(canvas, destPath, ext, quality);
                _log.Debug($"图片转换：{Path.GetFileName(sourcePath)} → {Path.GetFileName(destPath)} ({w}×{h})");
                return true;
            }
            catch (Exception ex)
            {
                _log.Error($"图片转换失败 {Path.GetFileName(sourcePath)}: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>
        /// 原子写盘：先写临时文件再替换。
        /// 还原环境下进程可能被强制结束，半截 JPG 比没文件更糟 —— 缓存检查会把它当成有效。
        /// </summary>
        private static void SaveAtomic(Bitmap bmp, string outPath, string ext, long quality)
        {
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmp = outPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                bool isJpeg = ext == ".jpg" || ext == ".jpeg";
                var codec = PickCodec(ext);

                if (isJpeg && codec != null)
                {
                    var pars = new EncoderParameters(1);
                    try
                    {
                        pars.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                        bmp.Save(tmp, codec, pars);
                    }
                    finally
                    {
                        pars.Dispose();
                    }
                }
                else
                {
                    bmp.Save(tmp, codec == null ? ImageFormat.Png : new ImageFormat(codec.FormatID));
                }

                if (File.Exists(outPath)) File.Delete(outPath);
                File.Move(tmp, outPath);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static ImageCodecInfo PickCodec(string ext)
        {
            switch (ext)
            {
                case ".jpg":
                case ".jpeg": return FindCodec("image/jpeg");
                case ".png":  return FindCodec("image/png");
                case ".bmp":  return FindCodec("image/bmp");
                case ".gif":  return FindCodec("image/gif");
                case ".tif":
                case ".tiff": return FindCodec("image/tiff");
                default: return FindCodec("image/jpeg");
            }
        }

        private static ImageCodecInfo FindCodec(string mime)
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
            {
                if (string.Equals(c.MimeType, mime, StringComparison.OrdinalIgnoreCase)) return c;
            }
            return null;
        }

        // ---------------------------------------------------------------- 落盘

        /// <summary>
        /// 把任意图片转成 JPG 并写到指定路径。壁纸必须走这条路径。
        /// 同时支持「源和目标是同一个文件」的情况（先转临时文件再替换）。
        /// </summary>
        public bool ToJpeg(string sourcePath, string jpegPath, long quality = 0, int maxWidth = 0)
            => Convert(sourcePath, jpegPath, quality, maxWidth);
    }
}
