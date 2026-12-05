using System;
using System.Collections.Generic;
using System.Linq;

namespace Aether.Core.Execution
{
    /// <summary>一条内置指令的元数据：分组、主要参数、说明。权限不在本类里另存，直接问 <see cref="Permissions"/>。</summary>
    public sealed class ActionDescriptor
    {
        public ActionDescriptor(string type, string group, string parameters, string summary)
        {
            Type = (type ?? string.Empty).Trim();
            Group = group ?? string.Empty;
            Parameters = parameters ?? string.Empty;
            Summary = summary ?? string.Empty;
            RequiredPermissions = Permissions.RequiredFor(Type);
        }

        public string Type { get; }
        public string Group { get; }

        /// <summary>主要参数，展示用（反引号已写好）。</summary>
        public string Parameters { get; }

        /// <summary>一句话说明。</summary>
        public string Summary { get; }

        /// <summary>来自 <see cref="Permissions.RequiredFor"/>，不另存一份，避免两边漂移。</summary>
        public IReadOnlyList<string> RequiredPermissions { get; }

        public override string ToString() => Type;
    }

    /// <summary>
    /// 指令目录：27 条内置指令的「分组 / 主要参数 / 说明」。
    ///
    /// 为什么要有这个类：W7 要求指令表由代码生成。权限与指令名本来就在
    /// <see cref="ActionRegistry"/> 与 <see cref="Permissions"/> 里，但分组和说明
    /// 原来只存在于 modules/README.md 的手写表格中 —— 那是唯一会漂移的地方。
    /// 现在把它们搬进代码，README 由 <see cref="ActionTableGenerator"/> 生成。
    ///
    /// 顺序 = 生成表格的顺序，同组连续。
    /// </summary>
    public static class ActionCatalog
    {
        public static readonly IReadOnlyList<ActionDescriptor> All = new[]
        {
            // ---- 文件系统 ----
            new ActionDescriptor("fs.copy", "文件系统",
                "`from` `to` `overwrite`", "复制文件或目录"),
            new ActionDescriptor("fs.move", "文件系统",
                "`from` `to` `overwrite`", "移动或重命名"),
            new ActionDescriptor("fs.delete", "文件系统",
                "`path` `recursive` `unsafe`", "只允许删工具箱、桌面、TEMP 之下，见安全说明"),
            new ActionDescriptor("fs.ensureDir", "文件系统",
                "`path`", "建目录，已存在则跳过"),
            new ActionDescriptor("fs.hash", "文件系统",
                "`path` `sha256?`", "算 SHA256；给了 sha256 就顺便校验"),

            // ---- 网络 ----
            new ActionDescriptor("http.get", "网络",
                "`url` `to` `sha256?` `retries` `mirror`", "镜像链 + 断点续传；已存在且校验通过则跳过"),
            new ActionDescriptor("http.multi", "网络",
                "`items[]`", "串行下多个"),

            // ---- 压缩 ----
            new ActionDescriptor("archive.extract", "压缩",
                "`zip` `dest` `filter?` `stripTopLevel`", "自动剥 GitHub 压缩包的顶层目录"),

            // ---- 注册表与关联 ----
            new ActionDescriptor("reg.set", "注册表与关联",
                "`hive` `key` `name?` `value` `type`", "type：string / expandString / dword / default"),
            new ActionDescriptor("reg.delete", "注册表与关联",
                "`hive` `key` `name?`", "不给 name 就删整项"),
            new ActionDescriptor("reg.read", "注册表与关联",
                "`hive` `key` `name?`", "结果进日志"),
            new ActionDescriptor("assoc.set", "注册表与关联",
                "`progId` `exe` `extensions[]` `args?` `cleanUserChoice`", "文件关联，自动清 UserChoice"),
            new ActionDescriptor("browser.default", "注册表与关联",
                "`exe` `schemes[]` `args?` `progId?`", "默认浏览器"),
            new ActionDescriptor("env.set", "注册表与关联",
                "`name` `value` `scope`", "写注册表后广播 WM_SETTINGCHANGE"),

            // ---- 桌面与图标 ----
            new ActionDescriptor("shell.wallpaper", "桌面与图标",
                "`path` `style`", "style：fill / fit / stretch / center / tile"),
            new ActionDescriptor("shell.wallpaper.restore", "桌面与图标",
                "`force?`", "还原成首次换壁纸之前的样子；force=true 重新记录当前壁纸为基准"),
            new ActionDescriptor("shell.lnk.setIcon", "桌面与图标",
                "`lnk` `icon` `index`", "PNG 会自动转 ICO"),
            new ActionDescriptor("shell.lnk.setTarget", "桌面与图标",
                "`lnk` `target` `args?` `workDir?`", "改快捷方式指向"),
            new ActionDescriptor("shell.lnk.create", "桌面与图标",
                "`lnk` `target` `args?` `icon?` `description?`", "新建快捷方式"),
            new ActionDescriptor("shell.notify", "桌面与图标",
                "`scope` `path?`", "scope：assoc / item / directory"),
            new ActionDescriptor("icon.convert", "桌面与图标",
                "`from` `to` `sizes[]`", "PNG 转多尺寸 ICO"),

            // ---- 图片 ----
            new ActionDescriptor("image.convert", "图片",
                "`from` `to` `quality?` `maxWidth?`", "PNG / JPG / BMP 互转，可缩放"),

            // ---- 进程与服务 ----
            new ActionDescriptor("proc.kill", "进程与服务",
                "`names[]` `retries`", "四级降级（Kill → taskkill /t → sc stop → 引导）"),
            new ActionDescriptor("proc.wait", "进程与服务",
                "`names[]` `timeoutMs`", "等进程退出，超时即失败"),
            new ActionDescriptor("proc.list", "进程与服务",
                "`names[]?`", "结果进日志"),
            new ActionDescriptor("service.stop", "进程与服务",
                "`names[]`", "需管理员"),

            // ---- 诊断 ----
            new ActionDescriptor("diag.snapshot", "诊断",
                "`out?`", "写一份环境快照 JSON"),
        };

        public static ActionDescriptor Find(string actionType)
        {
            if (string.IsNullOrWhiteSpace(actionType)) return null;
            foreach (var d in All)
            {
                if (string.Equals(d.Type, actionType.Trim(), StringComparison.OrdinalIgnoreCase)) return d;
            }
            return null;
        }

        /// <summary>指令表里注册了、但目录里没登记说明的（应当为空）。</summary>
        public static IReadOnlyList<string> MissingFromCatalog(IEnumerable<string> registeredTypes)
        {
            var known = new HashSet<string>(All.Select(a => a.Type), StringComparer.OrdinalIgnoreCase);
            return (registeredTypes ?? Enumerable.Empty<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t) && !known.Contains(t.Trim()))
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>目录里登记了、但指令表没注册的（应当为空）。</summary>
        public static IReadOnlyList<string> StaleInCatalog(IEnumerable<string> registeredTypes)
        {
            var set = new HashSet<string>(
                (registeredTypes ?? Enumerable.Empty<string>()).Select(t => (t ?? string.Empty).Trim()),
                StringComparer.OrdinalIgnoreCase);
            return All.Select(a => a.Type).Where(t => !set.Contains(t)).ToList();
        }

        /// <summary>按出现顺序去重的分组名。</summary>
        public static IReadOnlyList<string> Groups =>
            All.Select(a => a.Group).Distinct(StringComparer.Ordinal).ToList();
    }
}
