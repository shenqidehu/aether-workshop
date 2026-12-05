using System;
using System.Collections.Generic;
using System.Linq;
using Aether.Core.Protocols;
using Aether.Foundation;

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
        //
        // W7：词表本体已下移到 Aether.Foundation.PermissionNames。
        // 原因是能力层（Aether.Capabilities）只引用 Foundation，而能力方法现在
        // 要自己判权限（读 ProtocolScope），必须能引用同一批字符串常量。
        // 这里全部转发，公开 API 一个没变 —— 自测的「12 个权限词」断言照旧成立。

        /// <summary>只允许在 ${DATA}/${CACHE}/${DOWNLOADS} 等工具箱自己的目录里写。</summary>
        public const string FsWriteData = PermissionNames.FsWriteData;

        /// <summary>允许写任意路径。高风险，安装类协议才需要。</summary>
        public const string FsWriteSystem = PermissionNames.FsWriteSystem;

        public const string RegistryRead = PermissionNames.RegistryRead;
        public const string RegistryWriteHkcu = PermissionNames.RegistryWriteHkcu;

        /// <summary>写 HKLM，隐含需要管理员。</summary>
        public const string RegistryWriteHklm = PermissionNames.RegistryWriteHklm;

        public const string ProcessKill = PermissionNames.ProcessKill;
        public const string ServiceStop = PermissionNames.ServiceStop;
        public const string ShellShortcut = PermissionNames.ShellShortcut;
        public const string ShellAssoc = PermissionNames.ShellAssoc;
        public const string DesktopWallpaper = PermissionNames.DesktopWallpaper;
        public const string NetHttp = PermissionNames.NetHttp;

        /// <summary>需要提权。不是能力权限，而是执行前提。</summary>
        public const string Admin = PermissionNames.Admin;

        /// <summary>通配：内置受信模块用。</summary>
        public const string Wildcard = PermissionNames.Wildcard;

        /// <summary>全部合法权限名。manifest 里写错名字（打错字）会被查出来。</summary>
        public static readonly IReadOnlyList<string> All = PermissionNames.All;

        public static bool IsKnown(string name) => PermissionNames.IsKnown(name);

        /// <summary>给人看的中文说明，用于 UI 展示与拒绝信息。</summary>
        public static string Describe(string name) => PermissionNames.Describe(name);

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
            // 换壁纸除了调 SystemParametersInfo，还要写 HKCU\Control Panel\Desktop 的样式值，
            // 所以 W7 起如实要求 registry.write.hkcu（能力层也会独立再判一次）。
            ["shell.wallpaper"]         = new[] { DesktopWallpaper, RegistryWriteHkcu },
            ["shell.wallpaper.restore"] = new[] { DesktopWallpaper, RegistryWriteHkcu },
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
                if (PermissionNames.IsKnown(name)) ok.Add(name);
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
            => PermissionNames.Summarize(permissions);
    }
}
