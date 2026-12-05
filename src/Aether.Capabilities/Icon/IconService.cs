using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
            // 提取出来的原生帧本身就已经是目标尺寸，再插值一次只会白丢锐度
            if (src.Width == size && src.Height == size) return new Bitmap(src);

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

        // ---------------------------------------------------------------- 从文件提取
        // exe / dll / lnk 的图标不能靠 ConvertToIco —— 那要求源是「一张图」。
        // 这里直接问 shell 要图标句柄，四级回退逐级降：
        //   1 PrivateExtractIcons  逐尺寸调用 → 每个尺寸的原生帧（主路）
        //   2 ExtractIconEx        32 / 16
        //   3 SHGetImageList       SHIL_JUMBO(256) / SHIL_EXTRALARGE(48) / SHIL_LARGE(32)
        //   4 ExtractAssociatedIcon 32×32 兜底
        // 只要拿到 ≥3 个尺寸且其中有 ≥48 的帧就停，不再降级。

        /// <summary>一次图标提取的结果。</summary>
        public sealed class ExtractedIcon
        {
            public string SourcePath { get; set; } = string.Empty;
            public int IconIndex { get; set; }

            /// <summary>拿到的尺寸帧，升序去重（如 16/32/48/256）。</summary>
            public List<int> Frames { get; } = new List<int>();

            /// <summary>各级回退的执行记录，形如 "L1 PrivateExtractIcons → 16/32/48/256"。</summary>
            public List<string> Levels { get; } = new List<string>();

            /// <summary>原生帧组装出的多尺寸 ICO，导入图标时可直接复制。</summary>
            public string IcoPath { get; set; } = string.Empty;

            /// <summary>最大原生帧导出的 PNG，供 ConvertToIco 重新生成多尺寸 ICO。</summary>
            public string PngPath { get; set; } = string.Empty;

            /// <summary>最大帧的边长。</summary>
            public int Width { get; set; }
            public int Height { get; set; }

            public bool Ok => Frames.Count > 0 && !string.IsNullOrEmpty(IcoPath);

            public string FramesText => Frames.Count == 0 ? "(无)" : string.Join("/", Frames);

            public override string ToString()
                => $"{Path.GetFileName(SourcePath)}#{IconIndex} → {FramesText} via {string.Join(" | ", Levels)}";
        }

        /// <summary>
        /// 从 exe / dll 提取图标，走完整四级回退。
        /// sizes 默认 <see cref="DefaultSizes"/>；超出 16~256 的尺寸会被丢弃（ICO 上限）。
        /// </summary>
        public ExtractedIcon ExtractFromFile(string path, int[] sizes = null)
            => ExtractCore(path, 0, sizes, 0);

        /// <summary>
        /// 只跑指定的某一级（1~4），用于诊断「哪一级拿得到几个尺寸」。
        /// 正常调用传 0，走完整回退链。
        /// </summary>
        public ExtractedIcon ExtractFromFile(string path, int[] sizes, int onlyLevel)
            => ExtractCore(path, 0, sizes, onlyLevel);

        /// <summary>
        /// 从 .lnk 提取图标：先 IShellLink::GetIconLocation 拿目标 exe + 索引，
        /// 再走 <see cref="ExtractFromFile(string,int[])"/> 的四级回退。
        /// 取不到图标位置时退回「.lnk 自身的关联图标」。
        /// </summary>
        public ExtractedIcon ExtractFromLnk(string lnkPath, int[] sizes = null)
        {
            var result = new ExtractedIcon { SourcePath = lnkPath ?? string.Empty };
            if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            {
                _log.Warn($"快捷方式不存在：{lnkPath}");
                return result;
            }

            string iconPath = null;
            int iconIndex = 0;

            try
            {
                var link = (IconNative.IShellLink)new Aether.Capabilities.Shell.ShellLinkCoClass();
                try
                {
                    var file = (IconNative.IPersistFile)link;
                    file.Load(lnkPath, IconNative.STGM_READ);

                    var sb = new StringBuilder(1024);
                    link.GetIconLocation(sb, sb.Capacity, out iconIndex);
                    iconPath = sb.ToString();

                    if (string.IsNullOrWhiteSpace(iconPath))
                    {
                        sb.Clear();
                        link.GetPath(sb, sb.Capacity, IntPtr.Zero, IconNative.SLGP_RAWPATH);
                        iconPath = sb.ToString();
                        iconIndex = 0;
                    }
                }
                finally
                {
                    try { Marshal.ReleaseComObject(link); } catch { }
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"读取快捷方式图标位置失败 {Path.GetFileName(lnkPath)}: {ex.Message}");
            }

            if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
            {
                var r = ExtractCore(iconPath, iconIndex, sizes, 0);
                r.Levels.Insert(0,
                    $"lnk: {Path.GetFileName(lnkPath)} → {Path.GetFileName(iconPath)}#{iconIndex}");
                return r;
            }

            var fallback = ExtractCore(lnkPath, 0, sizes, 0);
            fallback.Levels.Insert(0,
                $"lnk: 未取到图标位置，按 .lnk 关联图标提取（{Path.GetFileName(lnkPath)}）");
            return fallback;
        }

        private ExtractedIcon ExtractCore(string path, int index, int[] sizes, int onlyLevel)
        {
            var result = new ExtractedIcon { SourcePath = path ?? string.Empty, IconIndex = index };

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                _log.Warn($"图标源不存在：{path}");
                return result;
            }

            var wanted = NormalizeSizes(sizes);
            var runAll = onlyLevel <= 0;
            var frames = new SortedDictionary<int, Bitmap>();

            try
            {
                if (runAll || onlyLevel == 1)
                {
                    Merge(result, frames, CollectPrivateExtract(path, index, wanted),
                          "L1 PrivateExtractIcons");
                }

                if (onlyLevel == 2 || (runAll && !Enough(frames)))
                {
                    Merge(result, frames, CollectExtractIconEx(path, index), "L2 ExtractIconEx");
                }

                if (onlyLevel == 3 || (runAll && !Enough(frames)))
                {
                    Merge(result, frames, CollectImageList(path), "L3 SHGetImageList");
                }

                if (onlyLevel == 4 || (runAll && !Enough(frames)))
                {
                    Merge(result, frames, CollectAssociated(path), "L4 ExtractAssociatedIcon");
                }

                if (frames.Count > 0) BuildOutputs(result, frames, path, index);
            }
            finally
            {
                foreach (var bmp in frames.Values)
                {
                    try { bmp.Dispose(); } catch { }
                }
            }

            if (!result.Ok)
            {
                _log.Warn($"提取图标失败：{Path.GetFileName(path)}（{string.Join(" | ", result.Levels)}）");
            }

            return result;
        }

        private static List<int> NormalizeSizes(int[] sizes)
        {
            var list = new List<int>();
            foreach (var s in sizes ?? DefaultSizes)
            {
                if (s < 16 || s > 256 || list.Contains(s)) continue;
                list.Add(s);
            }
            if (list.Count == 0)
            {
                foreach (var s in DefaultSizes) if (!list.Contains(s)) list.Add(s);
            }
            list.Sort();
            return list;
        }

        /// <summary>「拿到 ≥3 个尺寸且含 ≥48 的原生帧」才算够，否则继续降级。</summary>
        private static bool Enough(SortedDictionary<int, Bitmap> frames)
        {
            if (frames.Count < 3) return false;
            foreach (var k in frames.Keys) if (k >= 48) return true;
            return false;
        }

        private static void Merge(ExtractedIcon result, SortedDictionary<int, Bitmap> frames,
                                  Dictionary<int, Bitmap> got, string api)
        {
            var added = new List<int>();
            foreach (var kv in got)
            {
                if (frames.ContainsKey(kv.Key))
                {
                    try { kv.Value.Dispose(); } catch { }
                    continue;
                }
                frames[kv.Key] = kv.Value;
                added.Add(kv.Key);
            }
            added.Sort();
            result.Levels.Add($"{api} → {(added.Count == 0 ? "无" : string.Join("/", added))}");
        }

        // ---- 第 1 级：逐尺寸 PrivateExtractIcons ----

        private static Dictionary<int, Bitmap> CollectPrivateExtract(string path, int index, List<int> sizes)
        {
            var got = new Dictionary<int, Bitmap>();

            foreach (var size in sizes)
            {
                var h = new IntPtr[1];
                var ids = new uint[1];
                uint n;

                try
                {
                    n = IconNative.PrivateExtractIcons(path, index, size, size, h, ids, 1, 0);
                }
                catch (EntryPointNotFoundException) { break; }
                catch (DllNotFoundException) { break; }

                if (n == 0 || h[0] == IntPtr.Zero) continue;
                AddHIcon(got, h[0]);
            }

            return got;
        }

        // ---- 第 2 级：ExtractIconEx ----

        private static Dictionary<int, Bitmap> CollectExtractIconEx(string path, int index)
        {
            var got = new Dictionary<int, Bitmap>();
            var large = new IntPtr[1];
            var small = new IntPtr[1];
            uint n;

            try
            {
                n = IconNative.ExtractIconEx(path, index, large, small, 1);
            }
            catch (EntryPointNotFoundException) { return got; }
            catch (DllNotFoundException) { return got; }

            if (n > 0 && large[0] != IntPtr.Zero) AddHIcon(got, large[0]);
            if (n > 0 && small[0] != IntPtr.Zero) AddHIcon(got, small[0]);
            return got;
        }

        // ---- 第 3 级：SHGetFileInfo + SHGetImageList ----

        private static Dictionary<int, Bitmap> CollectImageList(string path)
        {
            var got = new Dictionary<int, Bitmap>();

            try
            {
                var sfi = new IconNative.SHFILEINFO();
                var cb = (uint)Marshal.SizeOf(typeof(IconNative.SHFILEINFO));
                var hr = IconNative.SHGetFileInfo(path, IconNative.FILE_ATTRIBUTE_NORMAL,
                                                  ref sfi, cb, IconNative.SHGFI_SYSICONINDEX);
                if (hr == IntPtr.Zero) return got;

                int sysIndex = sfi.iIcon;
                var shils = new[] { IconNative.SHIL_JUMBO, IconNative.SHIL_EXTRALARGE, IconNative.SHIL_LARGE };

                foreach (var shil in shils)
                {
                    IntPtr raw = IntPtr.Zero;
                    var iid = IconNative.IID_IImageList;
                    if (IconNative.SHGetImageList(shil, ref iid, out raw) != 0 || raw == IntPtr.Zero)
                    {
                        continue;
                    }

                    object obj = null;
                    try
                    {
                        obj = Marshal.GetObjectForIUnknown(raw);
                        var list = (IconNative.IImageList)obj;
                        IntPtr hicon;
                        if (list.GetIcon(sysIndex, IconNative.ILD_TRANSPARENT, out hicon) == 0
                            && hicon != IntPtr.Zero)
                        {
                            AddHIcon(got, hicon);
                        }
                    }
                    catch { }
                    finally
                    {
                        try { if (obj != null) Marshal.ReleaseComObject(obj); } catch { }
                        try { Marshal.Release(raw); } catch { }
                    }
                }
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }

            return got;
        }

        // ---- 第 4 级：ExtractAssociatedIcon 兜底 ----

        private static Dictionary<int, Bitmap> CollectAssociated(string path)
        {
            var got = new Dictionary<int, Bitmap>();
            try
            {
                // 本命名空间就叫 Aether.Capabilities.Icon，会遮蔽 System.Drawing.Icon，故用全名
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null)
                {
                    var bmp = ico.ToBitmap();
                    got[bmp.Width] = bmp;
                }
            }
            catch { }
            return got;
        }

        /// <summary>把 HICON 拷成自有 Bitmap（保留 alpha），然后立刻销毁原生句柄。</summary>
        private static void AddHIcon(Dictionary<int, Bitmap> got, IntPtr hIcon)
        {
            try
            {
                var bmp = Bitmap.FromHicon(hIcon);
                if (got.TryGetValue(bmp.Width, out var old))
                {
                    try { old.Dispose(); } catch { }
                }
                got[bmp.Width] = bmp;
            }
            catch { }
            finally
            {
                try { IconNative.DestroyIcon(hIcon); } catch { }
            }
        }

        // ---- 结果落盘 ----

        private void BuildOutputs(ExtractedIcon result, SortedDictionary<int, Bitmap> frames,
                                  string path, int index)
        {
            var blobs = new List<byte[]>();
            var dims = new List<int>();
            Bitmap biggest = null;

            foreach (var kv in frames)
            {
                biggest = kv.Value;
                if (kv.Key < 16) continue;

                int size = kv.Key > 256 ? 256 : kv.Key;
                try
                {
                    var frame = size >= PngFrameThreshold
                        ? BuildPngFrame(kv.Value, size)
                        : BuildBmpFrame(kv.Value, size);
                    if (frame == null || frame.Length == 0) continue;
                    blobs.Add(frame);
                    dims.Add(size);
                }
                catch (Exception ex)
                {
                    _log.Warn($"构造 {size}px 帧失败：{ex.Message}");
                }
            }

            if (blobs.Count == 0 || biggest == null) return;

            var dir = Path.Combine(AppPaths.Cache, "icon-extract");
            Directory.CreateDirectory(dir);
            var key = ShortHash(path.ToLowerInvariant() + "|" + index);

            var icoPath = Path.Combine(dir, "extract-" + key + ".ico");
            WriteIco(icoPath, blobs, dims);

            var pngPath = Path.Combine(dir, "extract-" + key + ".png");
            using (var ms = new MemoryStream())
            {
                biggest.Save(ms, ImageFormat.Png);
                File.WriteAllBytes(pngPath, ms.ToArray());
            }

            foreach (var d in dims) if (!result.Frames.Contains(d)) result.Frames.Add(d);
            result.Frames.Sort();
            result.IcoPath = icoPath;
            result.PngPath = pngPath;
            result.Width = dims[dims.Count - 1];
            result.Height = result.Width;
        }

        private static string ShortHash(string raw)
        {
            using var sha = System.Security.Cryptography.SHA1.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
