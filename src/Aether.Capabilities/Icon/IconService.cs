using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Aether.Foundation;

namespace Aether.Capabilities.Icon
{
    /// <summary>
    /// PNG → ICO 转换。
    ///
    /// 关键规则（Win7 兼容性，见 docs §6.5）：
    ///   小尺寸帧（16/24/32/48/64/128）用 32bpp BMP DIB
    ///   只有 256×256 帧用 PNG 压缩
    /// 全 PNG 会让旧 shell 组件和第三方工具读不出来。
    ///
    /// 另外 SetIconLocation 不能直接吃 PNG，必须先转 ICO。
    /// </summary>
    public sealed class IconService
    {
        private readonly ILogSink _log;

        public static readonly int[] DefaultSizes = { 16, 24, 32, 48, 64, 128, 256 };

        /// <summary>达到这个尺寸的帧用 PNG 压缩，其余用 BMP。</summary>
        public const int PngFrameThreshold = 256;

        public IconService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        // ---------------------------------------------------------------- 转换

        /// <summary>把任意图片转成多尺寸 ICO。返回生成的 ICO 路径。</summary>
        public string ConvertToIco(string sourcePath, string icoPath, int[] sizes = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                _log.Warn($"图标源不存在：{sourcePath}");
                return null;
            }

            sizes ??= DefaultSizes;

            try
            {
                var dir = Path.GetDirectoryName(icoPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                using var src = LoadBitmap(sourcePath);
                if (src == null) return null;

                var frames = new List<byte[]>();
                var dims = new List<int>();

                foreach (var size in sizes)
                {
                    if (size <= 0 || size > 256) continue;
                    try
                    {
                        var frame = size >= PngFrameThreshold
                            ? BuildPngFrame(src, size)
                            : BuildBmpFrame(src, size);
                        if (frame != null && frame.Length > 0)
                        {
                            frames.Add(frame);
                            dims.Add(size);
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"生成 {size}px 帧失败：{ex.Message}");
                    }
                }

                if (frames.Count == 0)
                {
                    _log.Error("没有生成任何 ICO 帧");
                    return null;
                }

                WriteIco(icoPath, frames, dims);
                return icoPath;
            }
            catch (Exception ex)
            {
                _log.Error($"ICO 转换失败 {sourcePath}: {ex.Message}", ex);
                return null;
            }
        }

        private static Bitmap LoadBitmap(string path)
        {
            // 先读进内存再解码，避免锁住源文件
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }

        // ---------------------------------------------------------------- BMP 帧

        private static byte[] BuildBmpFrame(Bitmap src, int size)
        {
            using var bmp = Resize(src, size);

            int w = bmp.Width;
            int h = bmp.Height;

            // BITMAPINFOHEADER：高度写两倍，因为后面还有 AND 掩码
            var header = new byte[40];
            WriteInt32(header, 0, 40);          // biSize
            WriteInt32(header, 4, w);           // biWidth
            WriteInt32(header, 8, h * 2);       // biHeight
            WriteInt16(header, 12, 1);          // biPlanes
            WriteInt16(header, 14, 32);         // biBitCount
            WriteInt32(header, 16, 0);          // biCompression = BI_RGB
            WriteInt32(header, 20, w * h * 4);  // biSizeImage
            WriteInt32(header, 24, 0);          // biXPelsPerMeter
            WriteInt32(header, 28, 0);          // biYPelsPerMeter
            WriteInt32(header, 32, 0);          // biClrUsed
            WriteInt32(header, 36, 0);          // biClrImportant

            // XOR 数据：BGRA，自下而上
            var xor = new byte[w * h * 4];
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var row = new byte[Math.Abs(stride)];
                for (int y = 0; y < h; y++)
                {
                    // 目标第 y 行（自下而上）对应源第 h-1-y 行
                    IntPtr srcRow = IntPtr.Add(data.Scan0, (h - 1 - y) * stride);
                    Marshal.Copy(srcRow, row, 0, row.Length);

                    int dstBase = y * w * 4;
                    for (int x = 0; x < w; x++)
                    {
                        int si = x * 4;
                        int di = dstBase + x * 4;
                        if (si + 3 < row.Length)
                        {
                            xor[di + 0] = row[si + 0]; // B
                            xor[di + 1] = row[si + 1]; // G
                            xor[di + 2] = row[si + 2]; // R
                            xor[di + 3] = row[si + 3]; // A
                        }
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            // AND 掩码：32bpp 下靠 alpha，掩码全 0（1 位/像素，行按 4 字节对齐）
            int maskStride = ((w + 31) / 32) * 4;
            var and = new byte[maskStride * h];

            var result = new byte[header.Length + xor.Length + and.Length];
            Buffer.BlockCopy(header, 0, result, 0, header.Length);
            Buffer.BlockCopy(xor, 0, result, header.Length, xor.Length);
            Buffer.BlockCopy(and, 0, result, header.Length + xor.Length, and.Length);
            return result;
        }

        // ---------------------------------------------------------------- PNG 帧

        private static byte[] BuildPngFrame(Bitmap src, int size)
        {
            using var bmp = Resize(src, size);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }

        // ---------------------------------------------------------------- 缩放

        private static Bitmap Resize(Bitmap src, int size)
        {
            var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(dst);
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle(0, 0, size, size),
                        0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            return dst;
        }

        // ---------------------------------------------------------------- 写 ICO

        private static void WriteIco(string path, List<byte[]> frames, List<int> dims)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);

            // ICONDIR
            bw.Write((short)0);              // reserved
            bw.Write((short)1);              // type = 1 (icon)
            bw.Write((short)frames.Count);   // count

            int offset = 6 + 16 * frames.Count;

            // ICONDIRENTRY × N
            for (int i = 0; i < frames.Count; i++)
            {
                int size = dims[i];
                bw.Write((byte)(size >= 256 ? 0 : size)); // width  (0 表示 256)
                bw.Write((byte)(size >= 256 ? 0 : size)); // height
                bw.Write((byte)0);                        // colorCount
                bw.Write((byte)0);                        // reserved
                bw.Write((short)1);                       // planes
                bw.Write((short)32);                      // bitCount
                bw.Write(frames[i].Length);               // bytesInRes
                bw.Write(offset);                         // imageOffset
                offset += frames[i].Length;
            }

            foreach (var f in frames) bw.Write(f);
        }

        // ---------------------------------------------------------------- 辅助

        private static void WriteInt32(byte[] buf, int off, int value)
        {
            buf[off + 0] = (byte)(value & 0xFF);
            buf[off + 1] = (byte)((value >> 8) & 0xFF);
            buf[off + 2] = (byte)((value >> 16) & 0xFF);
            buf[off + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt16(byte[] buf, int off, short value)
        {
            buf[off + 0] = (byte)(value & 0xFF);
            buf[off + 1] = (byte)((value >> 8) & 0xFF);
        }

        // ---------------------------------------------------------------- 读取校验

        /// <summary>读 ICO 头，返回包含的尺寸列表。用于诊断"生成的对不对"。</summary>
        public static List<int> ReadIcoSizes(string icoPath)
        {
            var list = new List<int>();
            try
            {
                using var fs = File.OpenRead(icoPath);
                using var br = new BinaryReader(fs);
                br.ReadInt16();
                var type = br.ReadInt16();
                var count = br.ReadInt16();
                if (type != 1 || count <= 0) return list;

                for (int i = 0; i < count; i++)
                {
                    var w = br.ReadByte();
                    br.ReadByte();
                    br.ReadByte();
                    br.ReadByte();
                    br.ReadInt16();
                    br.ReadInt16();
                    br.ReadInt32();
                    br.ReadInt32();
                    list.Add(w == 0 ? 256 : w);
                }
            }
            catch { }
            return list;
        }
    }
}
