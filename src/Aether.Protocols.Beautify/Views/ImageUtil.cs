using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aether.Protocols.Beautify.Views
{
    /// <summary>
    /// 图片加载辅助。
    ///
    /// 两个硬要求：
    ///   1. 不能锁文件 —— 壁纸/图标随时可能被替换
    ///   2. 必须限解码尺寸 —— 4 GB 内存的机器上解码 1080p 原图会卡
    /// 做法统一是 CacheOption.OnLoad + Freeze。
    /// </summary>
    public static class ImageUtil
    {
        /// <summary>加载普通位图。decodeWidth 用于限制解码后宽度。</summary>
        public static BitmapImage Load(string path, int decodeWidth = 0)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>
        /// 加载 ICO，取尺寸最大的那一帧。
        /// 直接用 BitmapImage 读 ICO 只会拿到第一帧（16×16），放大后是糊的。
        /// </summary>
        public static ImageSource LoadIcon(string path, int decodeWidth = 0)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

                var decoder = new IconBitmapDecoder(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.IgnoreImageCache,
                    BitmapCacheOption.OnLoad);

                BitmapFrame best = null;
                foreach (var f in decoder.Frames)
                {
                    if (best == null || f.PixelWidth > best.PixelWidth) best = f;
                }
                if (best == null) return null;

                if (decodeWidth <= 0 || best.PixelWidth <= decodeWidth)
                {
                    best.Freeze();
                    return best;
                }

                var scaled = new TransformedBitmap(best,
                    new ScaleTransform((double)decodeWidth / best.PixelWidth,
                                       (double)decodeWidth / best.PixelWidth));
                scaled.Freeze();
                return scaled;
            }
            catch { return null; }
        }

        /// <summary>
        /// 取任意文件（.lnk / .exe）的关联图标，用于桌面快捷方式列表。
        /// 走 shell 的图标提取，拿到的是"当前生效"的图标，改完立刻能看到变化。
        /// </summary>
        public static ImageSource LoadShellIcon(string path, bool large = false)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

                var flags = large
                    ? ShellIconNative.SHGFI_ICON | ShellIconNative.SHGFI_LARGEICON
                    : ShellIconNative.SHGFI_ICON | ShellIconNative.SHGFI_SMALLICON;

                var info = new ShellIconNative.SHFILEINFO();
                var ok = ShellIconNative.SHGetFileInfo(path, 0, ref info,
                    (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), flags);

                if (ok == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(
                        info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally
                {
                    ShellIconNative.DestroyIcon(info.hIcon);
                }
            }
            catch { return null; }
        }
    }

    /// <summary>SHGetFileInfo 的最小 P/Invoke，只用来取图标。</summary>
    internal static class ShellIconNative
    {
        public const uint SHGFI_ICON = 0x000000100;
        public const uint SHGFI_LARGEICON = 0x000000000;
        public const uint SHGFI_SMALLICON = 0x000000001;

        [System.Runtime.InteropServices.StructLayout(
            System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;

            [System.Runtime.InteropServices.MarshalAs(
                System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;

            [System.Runtime.InteropServices.MarshalAs(
                System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
