using System;
using System.Collections.Generic;
using System.Linq;
using Aether.Core.Protocols;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 权限词表与"指令 → 权限"映射。
    ///
    /// 设计取舍：
    ///   1. 权限是**能力**级，不是**菜单**级。一个协议能不能改壁纸由 manifest 声明，
    ///      用户在设置里看到的是"这个协议会换你的壁纸"，而不是一堆代码符号。
    ///   2. 映射只在指令层，不在能力方法里。这样拦截只有一个入口，
    ///      审计也只需要看一张表。
    ///   3. 少数指令的权限依赖参数（fs.delete 删哪个目录、reg.set 写哪个根），
    ///      这类走两段式：这里给基础权限，执行时由指令自己调 ctx.Permits 追加。
    /// </summary>
    public static class Permissions
    {
        // ---------------------------------------------------------------- 词表

        /// <summary>只允许在 ${DATA}/${CACHE}/${DOWNLOADS} 等工具箱自己的目录里写。</summary>
        public const string FsWriteData = "fs.write.data";

        /// <summary>允许写任意路径。高风险，安装类协议才需要。</summary>
        public const string FsWriteSystem = "fs.write.system";

        public const string RegistryRead = "registry.read";
        public const string RegistryWriteHkcu = "registry.write.hkcu";

        /// <summary>写 HKLM，隐含需要管理员。</summary>
        public const string RegistryWriteHklm = "registry.write.hklm";

        public const string ProcessKill = "process.kill";
        public const string ServiceStop = "service.stop";
        public const string ShellShortcut = "shell.shortcut";
        public const string ShellAssoc = "shell.assoc";
        public const string DesktopWallpaper = "desktop.wallpaper";
        public const string NetHttp = "net.http";

        /// <summary>需要提权。不是能力权限，而是执行前提。</summary>
        public const string Admin = "admin";

        /// <summary>通配：内置受信模块用。</summary>
        public const string Wildcard = "*";

        /// <summary>全部合法权限名。manifest 里写错名字（打错字）会被查出来。</summary>
        public static readonly IReadOnlyList<string> All = new[]
        {
            FsWriteData, FsWriteSystem, RegistryRead, RegistryWriteHkcu,
            RegistryWriteHklm, ProcessKill, ServiceStop, ShellShortcut,
            ShellAssoc, DesktopWallpaper, NetHttp, Admin
        };

        private static readonly HashSet<string> Known =
            new HashSet<string>(All.Concat(new[] { Wildcard }), StringComparer.OrdinalIgnoreCase);

        public static bool IsKnown(string name)
            => !string.IsNullOrWhiteSpace(name) && Known.Contains(name.Trim());

        /// <summary>给人看的中文说明，用于 UI 展示与拒绝信息。</summary>
        public static string Describe(string name)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "fs.write.data":      return "写入工具箱数据目录";
                case "fs.write.system":    return "写入系统任意位置";
                case "registry.read":      return "读取注册表";
                case "registry.write.hkcu": return "修改当前用户注册表";
                case "registry.write.hklm": return "修改系统注册表（需管理员）";
                case "process.kill":       return "结束进程";
                case "service.stop":       return "停止系统服务（需管理员）";
                case "shell.shortcut":     return "创建或修改桌面快捷方式";
                case "shell.assoc":        return "修改文件关联";
                case "desktop.wallpaper":  return "更换桌面壁纸";
                case "net.http":           return "访问网络";
                case "admin":              return "需要管理员权限";
                case "*":                  return "全部权限（内置受信模块）";
                default:                   return name;
            }
        }

        // ---------------------------------------------------------------- 指令映射

        private static readonly Dictionary<string, string[]> Map =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            // 文件系统
            ["fs.copy"]      = new[] { FsWriteData },
            ["fs.move"]      = new[] { FsWriteData },
            ["fs.delete"]    = new[] { FsWriteData },      // 越界删由 FileActions 追加 system
            ["fs.ensureDir"] = new[] { FsWriteData },
            ["fs.hash"]      = new string[0],

            // 网络
            ["http.get"]     = new[] { NetHttp },
            ["http.multi"]   = new[] { NetHttp },

            // 压缩
            ["archive.extract"] = new[] { FsWriteData },

            // 注册表
            ["reg.set"]         = new[] { RegistryWriteHkcu },   // HKLM 由 RegistryActions 追加
            ["reg.delete"]      = new[] { RegistryWriteHkcu },
            ["reg.read"]        = new[] { RegistryRead },
            ["assoc.set"]       = new[] { ShellAssoc, RegistryWriteHkcu },
            ["browser.default"] = new[] { RegistryWriteHkcu },
            ["env.set"]         = new[] { RegistryWriteHkcu },

            // 桌面
            ["shell.wallpaper"]         = new[] { DesktopWallpaper },
            ["shell.wallpaper.restore"] = new[] { DesktopWallpaper },
            ["shell.lnk.setIcon"]       = new[] { ShellShortcut },
            ["shell.lnk.setTarget"]     = new[] { ShellShortcut },
            ["shell.lnk.create"]        = new[] { ShellShortcut },
            ["shell.notify"]            = new string[0],
            ["icon.convert"]            = new[] { FsWriteData },

            // 图片
            ["image.convert"] = new[] { FsWriteData },

            // 进程 / 服务
            ["proc.kill"]    = new[] { ProcessKill },
            ["proc.wait"]    = new string[0],
            ["proc.list"]    = new string[0],
            ["service.stop"] = new[] { ServiceStop, Admin },

            // 诊断
            ["diag.snapshot"] = new[] { FsWriteData },
        };

        /// <summary>某条指令要求的基础权限。未知指令返回空（由指令表本身负责报"未知指令"）。</summary>
        public static IReadOnlyList<string> RequiredFor(string actionType)
        {
            if (string.IsNullOrWhiteSpace(actionType)) return Array.Empty<string>();
            return Map.TryGetValue(actionType.Trim(), out var p) ? p : Array.Empty<string>();
        }

        /// <summary>里氏：某条指令是否在表里（用来和 ActionRegistry 交叉校验，防止加指令忘了加权限）。</summary>
        public static bool HasMapping(string actionType)
            => !string.IsNullOrWhiteSpace(actionType) && Map.ContainsKey(actionType.Trim());

        /// <summary>表里登记了但指令表没注册的名字（应当为空）。</summary>
        public static IReadOnlyList<string> OrphanMappings(IEnumerable<string> registeredTypes)
        {
            var set = new HashSet<string>(registeredTypes ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            return Map.Keys.Where(k => !set.Contains(k)).OrderBy(k => k).ToList();
        }

        /// <summary>指令表里有但没登记权限的名字（应当为空）。</summary>
        public static IReadOnlyList<string> UnmappedActions(IEnumerable<string> registeredTypes)
        {
            return (registeredTypes ?? Enumerable.Empty<string>())
                .Where(t => !Map.ContainsKey(t))
                .OrderBy(t => t)
                .ToList();
        }

        // ---------------------------------------------------------------- 推导

        /// <summary>
        /// 从声明式动作序列推导所需权限。
        /// 这是"声明式模块偷偷多用"的堵口 —— 权限不再由作者自述，而是从动作里算。
        /// </summary>
        public static IReadOnlyCollection<string> DeriveFromActions(IEnumerable<ActionSpec> specs)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (specs != null)
            {
                foreach (var s in specs)
                {
                    if (s == null) continue;
                    foreach (var p in RequiredFor(s.Type)) set.Add(p);
                }
            }
            return set;
        }

        /// <summary>
        /// 校验并归一化 manifest 声明的权限：去掉空项、查错别字。
        /// 返回 false 表示有非法权限名，bad 里给出。
        /// </summary>
        public static bool Normalize(IEnumerable<string> declared,
                                     out IReadOnlyCollection<string> normalized,
                                     out IReadOnlyList<string> bad)
        {
            var ok = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var wrong = new List<string>();

            foreach (var raw in declared ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var name = raw.Trim().ToLowerInvariant();
                if (Known.Contains(name)) ok.Add(name);
                else wrong.Add(raw.Trim());
            }

            normalized = ok;
            bad = wrong;
            return wrong.Count == 0;
        }

        /// <summary>差集：需要但没授予的权限。</summary>
        public static IReadOnlyList<string> Missing(IReadOnlyCollection<string> required,
                                                    IReadOnlyCollection<string> granted)
        {
            if (required == null || required.Count == 0) return Array.Empty<string>();
            var g = new HashSet<string>(granted ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (g.Contains(Wildcard)) return Array.Empty<string>();
            return required.Where(r => !g.Contains(r)).OrderBy(r => r).ToList();
        }

        /// <summary>把权限列表转成一句中文，用于 UI 与日志。</summary>
        public static string Summarize(IEnumerable<string> permissions)
        {
            var list = (permissions ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(Describe)
                .Distinct()
                .ToList();
            return list.Count == 0 ? "无" : string.Join("、", list);
        }
    }
}
