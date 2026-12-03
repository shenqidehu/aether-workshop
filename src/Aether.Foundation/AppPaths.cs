using System;
using System.IO;

namespace Aether.Foundation
{
    /// <summary>
    /// 工具箱的标准路径集合。所有可写状态都必须落在 ToolboxRoot 下面
    /// —— 因为目标机的 D 盘不还原，C 盘会还原，%LOCALAPPDATA% 每次重启都会丢。
    /// </summary>
    public static class AppPaths
    {
        private static string _root;

        /// <summary>工具箱根目录（exe 所在目录）</summary>
        public static string Root
        {
            get
            {
                if (_root == null)
                {
                    _root = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                return _root;
            }
        }

        /// <summary>
        /// 覆盖工具箱根目录。
        /// 正常运行时是 exe 所在目录；自测工具和诊断场景下需要指向真正的部署根，
        /// 否则 modules\ 会解析到 bin\Debug\ 里去。
        /// </summary>
        public static void SetRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            _root = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        public static string Data       => Path.Combine(Root, "data");
        public static string Config     => Path.Combine(Data, "config");
        public static string Assets     => Path.Combine(Data, "assets");
        public static string Wallpapers => Path.Combine(Assets, "wallpapers");
        public static string Icons      => Path.Combine(Assets, "icons");
        public static string Cache      => Path.Combine(Data, "cache");
        public static string HttpCache  => Path.Combine(Cache, "http");
        public static string RepoCache  => Path.Combine(Cache, "repo");
        public static string ThumbCache => Path.Combine(Cache, "thumb");
        public static string Downloads  => Path.Combine(Data, "downloads");
        public static string Backup     => Path.Combine(Data, "backup");
        public static string Logs       => Path.Combine(Data, "logs");
        public static string Sessions   => Path.Combine(Logs, "sessions");
        public static string Crash      => Path.Combine(Logs, "crash");
        public static string State      => Path.Combine(Data, "state");
        public static string Modules    => Path.Combine(Root, "modules");
        public static string ThemeDir   => Path.Combine(Root, "assets", "theme");

        public static string LogFileToday =>
            Path.Combine(Logs, DateTime.Now.ToString("yyyyMMdd") + ".jsonl");

        public static string StartupLog => Path.Combine(Logs, "startup.jsonl");

        /// <summary>创建所有必需目录。幂等。</summary>
        public static void EnsureAll()
        {
            foreach (var d in new[]
            {
                Data, Config, Assets, Wallpapers, Icons,
                Cache, HttpCache, RepoCache, ThumbCache,
                Downloads, Backup, Logs, Sessions, Crash, State,
                Modules
            })
            {
                try { Directory.CreateDirectory(d); }
                catch { /* 目录创建失败不应阻断启动，诊断中心会报告 */ }
            }
        }

        /// <summary>把绝对路径转成相对于工具箱根的可读形式，用于日志。</summary>
        public static string Relativize(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            try
            {
                var root = Root;
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    return "." + path.Substring(root.Length);
                }
            }
            catch { }
            return path;
        }
    }
}
