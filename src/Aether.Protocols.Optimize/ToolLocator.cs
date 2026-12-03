using System;
using System.Collections.Generic;
using System.IO;
using Aether.Capabilities.Registry;

namespace Aether.Protocols.Optimize
{
    /// <summary>
    /// 外部程序定位。
    ///
    /// 目标机上 Firefox 和 VLC 的安装位置不固定（有人装 C:\Program Files，
    /// 有人装在 D 盘根目录），所以不能写死路径。
    /// 顺序：配置里手填 → 注册表安装信息 → 常见路径 → PATH 环境变量。
    /// </summary>
    public static class ToolLocator
    {
        /// <summary>找 firefox.exe。</summary>
        public static string FindFirefox(RegistryService reg)
        {
            // 1. 注册表：HKLM\SOFTWARE\Mozilla\Mozilla Firefox\<版本>\Main\PathToExe
            foreach (var view in new[] { "SOFTWARE\\Mozilla\\Mozilla Firefox", "SOFTWARE\\WOW6432Node\\Mozilla\\Mozilla Firefox" })
            {
                try
                {
                    if (reg == null) break;
                    var versions = reg.GetString(Hive.HKLM, view, "CurrentVersion");
                    if (string.IsNullOrWhiteSpace(versions)) continue;

                    var main = view + "\\" + versions + "\\Main";
                    var exe = reg.GetString(Hive.HKLM, main, "PathToExe");
                    if (IsExe(exe)) return exe;
                }
                catch { }
            }

            // 2. 常见安装路径
            foreach (var p in CommonFirefoxPaths())
            {
                if (IsExe(p)) return p;
            }

            // 3. PATH
            return FindOnPath("firefox.exe");
        }

        /// <summary>找 vlc.exe。</summary>
        public static string FindVlc(RegistryService reg)
        {
            // 1. 注册表安装目录
            foreach (var key in new[] { "SOFTWARE\\VideoLAN\\VLC", "SOFTWARE\\WOW6432Node\\VideoLAN\\VLC" })
            {
                try
                {
                    if (reg == null) break;
                    var dir = reg.GetString(Hive.HKLM, key, "InstallDir");
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        var exe = Path.Combine(dir.TrimEnd('\\'), "vlc.exe");
                        if (IsExe(exe)) return exe;
                    }
                }
                catch { }
            }

            // 2. 常见安装路径
            foreach (var p in CommonVlcPaths())
            {
                if (IsExe(p)) return p;
            }

            // 3. PATH
            return FindOnPath("vlc.exe");
        }

        public static IEnumerable<string> CommonFirefoxPaths()
        {
            var roots = new[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                @"D:\Program Files",
                @"D:\Program Files (x86)",
                @"D:\Tools",
                @"D:\Soft"
            };

            foreach (var r in roots)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                yield return Path.Combine(r, "Mozilla Firefox", "firefox.exe");
                yield return Path.Combine(r, "Firefox", "firefox.exe");
                yield return Path.Combine(r, "firefox", "firefox.exe");
            }
        }

        public static IEnumerable<string> CommonVlcPaths()
        {
            var roots = new[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                @"D:\Program Files",
                @"D:\Program Files (x86)",
                @"D:\Tools",
                @"D:\Soft"
            };

            foreach (var r in roots)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                yield return Path.Combine(r, "VideoLAN", "VLC", "vlc.exe");
                yield return Path.Combine(r, "VLC", "vlc.exe");
                yield return Path.Combine(r, "vlc", "vlc.exe");
            }
        }

        /// <summary>在 PATH 里找可执行文件。</summary>
        public static string FindOnPath(string fileName)
        {
            try
            {
                var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (var dir in path.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        var full = Path.Combine(dir.Trim('"'), fileName);
                        if (IsExe(full)) return full;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        /// <summary>判断路径是否指向一个真实存在的 exe。</summary>
        public static bool IsExe(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return File.Exists(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
    }
}
