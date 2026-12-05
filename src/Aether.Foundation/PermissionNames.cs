using System;
using System.Collections.Generic;
using System.Linq;

namespace Aether.Foundation
{
    /// <summary>
    /// 权限词表（12 个）—— 全项目的单一真源。
    ///
    /// 为什么放在 Foundation 而不是 Core：
    /// W7 要求能力层自己会判权限（读 <see cref="ProtocolScope"/>），
    /// 而 Aether.Capabilities 只引用 Aether.Foundation。词表放这里，
    /// 能力层与 Core 引用的是同一批 const 字符串，不会各写一份漂移。
    /// Core 的 <c>Permissions</c> 全部转发到这里，公开 API 一个没变。
    /// </summary>
    public static class PermissionNames
    {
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

        /// <summary>全部合法权限名（12 个）。manifest 里写错名字会被查出来。</summary>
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
                case "fs.write.data":       return "写入工具箱数据目录";
                case "fs.write.system":     return "写入系统任意位置";
                case "registry.read":       return "读取注册表";
                case "registry.write.hkcu": return "修改当前用户注册表";
                case "registry.write.hklm": return "修改系统注册表（需管理员）";
                case "process.kill":        return "结束进程";
                case "service.stop":        return "停止系统服务（需管理员）";
                case "shell.shortcut":      return "创建或修改桌面快捷方式";
                case "shell.assoc":         return "修改文件关联";
                case "desktop.wallpaper":   return "更换桌面壁纸";
                case "net.http":            return "访问网络";
                case "admin":               return "需要管理员权限";
                case "*":                   return "全部权限（内置受信模块）";
                default:                    return name;
            }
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
