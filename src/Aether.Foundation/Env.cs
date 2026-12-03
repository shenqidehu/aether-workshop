using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Aether.Foundation
{
    /// <summary>环境探测。只读，无副作用。</summary>
    public static class Env
    {
        public static bool Is64BitOS      => Environment.Is64BitOperatingSystem;
        public static bool Is64BitProcess => Environment.Is64BitProcess;
        public static Version OSVersion   => Environment.OSVersion.Version;
        public static string OSVersionString => Environment.OSVersion.VersionString;
        public static string CLRVersion   => Environment.Version.ToString();
        public static string FrameworkDescription => RuntimeInformation.FrameworkDescription;
        public static string ProcessArchitecture => RuntimeInformation.ProcessArchitecture.ToString();

        public static string RuntimeDirectory
        {
            get
            {
                try { return RuntimeEnvironment.GetRuntimeDirectory(); }
                catch { return string.Empty; }
            }
        }

        /// <summary>Windows 7 = 6.1</summary>
        public static bool IsWindows7 =>
            OSVersion.Major == 6 && OSVersion.Minor == 1;

        public static bool IsWindows8OrLater =>
            OSVersion.Major > 6 || (OSVersion.Major == 6 && OSVersion.Minor >= 2);

        /// <summary>Windows 7 SP1 的内部版本号是 7601。</summary>
        public static bool IsWindows7Sp1 =>
            IsWindows7 && OSVersion.Build >= 7601;

        public static string MachineName => Environment.MachineName;
        public static string UserName    => Environment.UserName;

        public static long TotalPhysicalMemoryMB
        {
            get
            {
                try
                {
                    // 用 GC 的可用内存信息近似（不引 System.Management，减体积）
                    return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
                }
                catch { return 0; }
            }
        }

        /// <summary>工具箱所在盘的可用空间（MB）。</summary>
        public static long FreeSpaceMB(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return -1;
                var di = new DriveInfo(root);
                return di.AvailableFreeSpace / (1024 * 1024);
            }
            catch { return -1; }
        }

        /// <summary>路径里是否含中文或空格（可能引发兼容问题，诊断用）。</summary>
        public static bool HasNonAsciiOrSpace(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var c in path)
            {
                if (c > 0x7F || c == ' ') return true;
            }
            return false;
        }

        public static string NewSessionId() =>
            DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
    }
}
