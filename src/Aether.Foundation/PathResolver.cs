using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Aether.Foundation
{
    /// <summary>
    /// ${VAR} 路径变量展开。
    /// 支持的变量见 docs/03-总体设计方案-v3.md §7.5。
    /// </summary>
    public sealed class PathResolver
    {
        private readonly Dictionary<string, Func<string>> _dynamic =
            new Dictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _static =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public PathResolver()
        {
            // ---- 工具箱自身 ----
            Set("TOOLBOX",   AppPaths.Root);
            Set("DATA",      AppPaths.Data);
            Set("CONFIG",    AppPaths.Config);
            Set("ASSETS",    AppPaths.Assets);
            Set("CACHE",     AppPaths.Cache);
            Set("DOWNLOADS", AppPaths.Downloads);
            Set("BACKUP",    AppPaths.Backup);
            Set("LOGS",      AppPaths.Logs);
            Set("STATE",     AppPaths.State);
            Set("MODULES",   AppPaths.Modules);

            // ---- 系统路径 ----
            Set("WINDIR",    Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows");
            Set("SYSTEM32",  Path.Combine(Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows", "System32"));
            Set("USERPROFILE", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            Set("TEMP",      Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));

            // ---- 动态路径（桌面可能被重定向，必须每次现查） ----
            Dynamic("DESKTOP",        () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            Dynamic("PUBLIC_DESKTOP", () => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            Dynamic("STARTMENU",      () => Environment.GetFolderPath(Environment.SpecialFolder.Programs));
            Dynamic("APPDATA",        () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            Dynamic("LOCALAPPDATA",   () => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        public void Set(string name, string value)
        {
            if (string.IsNullOrEmpty(name)) return;
            _static[name] = value ?? string.Empty;
        }

        public void Dynamic(string name, Func<string> getter)
        {
            if (string.IsNullOrEmpty(name) || getter == null) return;
            _dynamic[name] = getter;
        }

        /// <summary>展开字符串里的所有 ${VAR}。未知变量原样保留。</summary>
        public string Expand(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            if (input.IndexOf("${", StringComparison.Ordinal) < 0) return input;

            var sb = new StringBuilder(input.Length + 32);
            int i = 0;
            while (i < input.Length)
            {
                int start = input.IndexOf("${", i, StringComparison.Ordinal);
                if (start < 0)
                {
                    sb.Append(input, i, input.Length - i);
                    break;
                }
                sb.Append(input, i, start - i);

                int end = input.IndexOf('}', start + 2);
                if (end < 0)
                {
                    sb.Append(input, start, input.Length - start);
                    break;
                }

                string name = input.Substring(start + 2, end - start - 2).Trim();
                sb.Append(ResolveOne(name));
                i = end + 1;
            }
            return sb.ToString();
        }

        private string ResolveOne(string name)
        {
            if (name.StartsWith("env.", StringComparison.OrdinalIgnoreCase))
            {
                var v = Environment.GetEnvironmentVariable(name.Substring(4));
                return v ?? string.Empty;
            }

            if (_static.TryGetValue(name, out var s)) return s ?? string.Empty;

            if (_dynamic.TryGetValue(name, out var f))
            {
                try { return f() ?? string.Empty; }
                catch { return string.Empty; }
            }

            // 未知变量原样保留，方便诊断
            return "${" + name + "}";
        }

        /// <summary>展开并转成绝对路径。</summary>
        public string ExpandFull(string input)
        {
            var p = Expand(input);
            if (string.IsNullOrEmpty(p)) return p;
            try { return Path.GetFullPath(p); }
            catch { return p; }
        }

        public IReadOnlyDictionary<string, string> Snapshot()
        {
            var d = new Dictionary<string, string>(_static, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _dynamic)
            {
                try { d[kv.Key] = kv.Value() ?? string.Empty; } catch { d[kv.Key] = ""; }
            }
            return d;
        }
    }
}
