using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Aether.Capabilities.Icon
{
    /// <summary>
    /// 图标提取相关的全部 P/Invoke 与 COM 声明。
    ///
    /// 可用性按 Win7 SP1 逐条核对过：
    ///   PrivateExtractIcons   user32.dll，2000+，Win7 有（四级回退的主路）
    ///   ExtractIconEx         shell32.dll，XP+，只给 32 / 16
    ///   SHGetFileInfo         shell32.dll，95+，拿系统图像列表索引
    ///   SHGetImageList        shell32.dll，Vista+（Win7 有），SHIL_JUMBO 才是 256×256 的来源
    ///   IShellLink/IPersistFile  CLSID_ShellLink，读 .lnk 的 GetIconLocation
    ///
    /// 为什么不用 Icon.ExtractAssociatedIcon 做主路：它恒定只给 32×32。
    /// 目标机是 1920×1080、桌面图标 48×48，32 放大到 48 必然糊。
    /// </summary>
    internal static class IconNative
    {
        // ================================================================ user32

        /// <summary>
        /// 按指定尺寸从 PE 资源里取图标句柄。逐尺寸调用可拿到每个尺寸的原生帧。
        /// 返回实际取到的数量；phicon / piconid 数组长度必须 >= nIcons。
        /// </summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint PrivateExtractIcons(
            string szFileName, int nIconIndex, int cxIcon, int cyIcon,
            IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        // ================================================================ shell32

        /// <summary>取大/小两枚图标。nIcons=1 时各数组长度必须为 1。</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ExtractIconEx(
            string lpszFile, int nIconIndex,
            IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(
            string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        /// <summary>取系统图像列表（SHIL_*）。Win7 上 JUMBO 与 EXTRALARGE 都可用。</summary>
        [DllImport("shell32.dll")]
        public static extern int SHGetImageList(int iImageList, ref Guid riid, out IntPtr ppv);

        // ---- SHGetFileInfo 标志 ----
        public const uint SHGFI_ICON = 0x000000100;
        public const uint SHGFI_LARGEICON = 0x000000000;
        public const uint SHGFI_SMALLICON = 0x000000001;
        public const uint SHGFI_SYSICONINDEX = 0x000004000;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

        // ---- 系统图像列表尺寸档位 ----
        public const int SHIL_LARGE = 0x0;        // 32×32
        public const int SHIL_SMALL = 0x1;        // 16×16
        public const int SHIL_EXTRALARGE = 0x2;   // 48×48（桌面图标实际用的就是这一档）
        public const int SHIL_JUMBO = 0x4;        // 256×256

        /// <summary>IImageList::Draw / GetIcon 的透明标志。</summary>
        public const int ILD_TRANSPARENT = 0x00000001;

        public static readonly Guid IID_IImageList =
            new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");

        /// <summary>
        /// IImageList 的最小定义。方法顺序必须与 commoncontrols.h 的 vtable 一致，
        /// GetIcon 是第 8 个方法，前面 7 个少一个就取到垃圾指针。
        /// </summary>
        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IImageList
        {
            [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
            [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            [PreserveSig] int Draw(IntPtr pimldp);
            [PreserveSig] int Remove(int i);
            [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
        }

        // ================================================================ ShellLink

        /// <summary>
        /// IShellLinkW 的完整 vtable。
        ///
        /// NameSpace 与 Shell/ShellLinkNative.cs 里的同名接口互不冲突：
        /// 那边是 internal，这里是图标提取专用的一份，各自只在本命名空间内使用。
        /// 只要方法顺序与 shobjidl_core.h 一致，CoCreateInstance 出来的
        /// CLSID_ShellLink 就能直接 QueryInterface 成这两张脸。
        /// </summary>
        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellLink
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
                         int cch, IntPtr pfd, uint fFlags);

            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);

            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);

            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);

            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
                                 int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);

            void Resolve(IntPtr hwnd, uint fFlags);

            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("0000010b-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName,
                      [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        /// <summary>STGM_READ，Load 用。</summary>
        public const uint STGM_READ = 0x00000000;

        /// <summary>SLGP_RAWPATH，GetPath 用。</summary>
        public const uint SLGP_RAWPATH = 0x4;
    }
}
