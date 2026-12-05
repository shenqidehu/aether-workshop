using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Icon;
using Aether.Capabilities.Shell;
using Aether.Capabilities.Wallpaper;
using WStyle = Aether.Capabilities.Wallpaper.WallpaperService.WallpaperStyle;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>
    /// 桌面 / 快捷方式 / 图标指令。
    /// shell.wallpaper / shell.lnk.setIcon / shell.lnk.setTarget / shell.lnk.create
    /// shell.notify / icon.convert
    /// </summary>
    internal static class ShellActions
    {
        // ---------------------------------------------------------------- wallpaper

        public static Task<ActionResult> Wallpaper(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var raw = PathExpander.Arg(ctx, pid, a.Args, "path");
            var styleText = PathExpander.Arg(ctx, pid, a.Args, "style", "fill");

            if (string.IsNullOrWhiteSpace(raw)) return Fail("shell.wallpaper 缺少 path");

            try
            {
                // Win7 对 PNG 兼容差，统一转成 JPG 再设置
                var src = PathExpander.ExpandFull(raw, ctx, pid);
                if (!File.Exists(src)) return Fail($"壁纸不存在：{src}");

                string usePath = src;
                var ext = Path.GetExtension(src).ToLowerInvariant();
                if (ext != ".jpg" && ext != ".jpeg" && ext != ".bmp")
                {
                    var jpg = Path.Combine(ctx.Paths.Expand("${CACHE}"),
                        "wallpaper", Path.GetFileNameWithoutExtension(src) + ".jpg");
                    if (!ctx.Image.Convert(src, jpg, 95))
                        return Fail($"转换成 JPG 失败：{src}");
                    usePath = jpg;
                }

                var style = ParseStyle(styleText);
                var applied = ctx.Wallpaper.Apply(usePath, style);

                // Apply 返回实际生效的图片路径，null 表示失败
                if (string.IsNullOrEmpty(applied))
                    return Fail($"设置壁纸失败：{Path.GetFileName(usePath)}");

                return Done($"壁纸已应用：{Path.GetFileName(applied)}（{style}）");
            }
            catch (Exception ex) { return Fail($"设置壁纸失败：{ex.Message}", ex); }
        }

        private static WStyle ParseStyle(string s)
        {
            switch ((s ?? "fill").Trim().ToLowerInvariant())
            {
                case "fit":     return WStyle.Fit;
                case "stretch": return WStyle.Stretch;
                case "center":  return WStyle.Center;
                case "tile":    return WStyle.Tile;
                default:        return WStyle.Fill;
            }
        }

        /// <summary>
        /// 把壁纸还原成首次换壁纸之前的样子。
        /// args.force=true 表示强制重新备份当前壁纸（用户手动换过之后要重新定基准时用）。
        /// </summary>
        public static Task<ActionResult> RestoreWallpaper(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            try
            {
                var force = PathExpander.Bool(a.Args, "force", false);
                if (force)
                {
                    ctx.Wallpaper.BackupOriginal(true);
                    return Done("已重新记录当前壁纸为还原基准");
                }

                if (!ctx.Wallpaper.HasBackup)
                    return Fail("没有原壁纸备份记录，无法还原");

                var before = ctx.Wallpaper.Current;
                if (!ctx.Wallpaper.Restore())
                    return Fail("还原壁纸失败，详见日志");

                var after = ctx.Wallpaper.Current;
                if (string.IsNullOrEmpty(after)) return Done("壁纸已还原为纯色背景");
                if (string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
                    return Done($"壁纸已是原样，无需改动：{Path.GetFileName(after)}");
                return Done($"壁纸已还原：{Path.GetFileName(after)}");
            }
            catch (Exception ex) { return Fail($"还原壁纸失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- lnk.setIcon

        public static Task<ActionResult> LnkSetIcon(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var lnk = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "lnk"), ctx, pid);
            var iconRaw = PathExpander.Arg(ctx, pid, a.Args, "icon");
            var index = PathExpander.Int(a.Args, "index", 0);

            if (string.IsNullOrWhiteSpace(lnk)) return Fail("shell.lnk.setIcon 缺少 lnk");
            if (!File.Exists(lnk)) return Skip($"快捷方式不存在：{lnk}");
            if (string.IsNullOrWhiteSpace(iconRaw)) return Fail("shell.lnk.setIcon 缺少 icon");

            try
            {
                var icon = PathExpander.ExpandFull(iconRaw, ctx, pid);

                // SetIconLocation 不吃 PNG，先转 ICO
                if (Path.GetExtension(icon).Equals(".png", StringComparison.OrdinalIgnoreCase))
                {
                    var ico = Path.Combine(ctx.Paths.Expand("${CACHE}"), "icons",
                        Path.GetFileNameWithoutExtension(icon) + ".ico");
                    var made = ctx.Icon.ConvertToIco(icon, ico, null);
                    if (string.IsNullOrEmpty(made))
                        return Fail($"PNG → ICO 转换失败：{icon}");
                    icon = made;
                }

                if (!File.Exists(icon)) return Fail($"图标不存在：{icon}");

                if (!ctx.Shell.SetIcon(lnk, icon, index))
                    return Fail($"设置图标失败：{lnk}");

                return Done($"{Path.GetFileName(lnk)} → {Path.GetFileName(icon)}");
            }
            catch (Exception ex) { return Fail($"设置图标失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- lnk.setTarget

        public static Task<ActionResult> LnkSetTarget(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var lnk = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "lnk"), ctx, pid);
            var target = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "target"), ctx, pid);
            var cmdArgs = PathExpander.Arg(ctx, pid, a.Args, "args");
            var workDir = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "workDir"), ctx, pid);

            if (string.IsNullOrWhiteSpace(lnk)) return Fail("shell.lnk.setTarget 缺少 lnk");
            if (string.IsNullOrWhiteSpace(target)) return Fail("shell.lnk.setTarget 缺少 target");
            if (!File.Exists(lnk)) return Skip($"快捷方式不存在：{lnk}");

            try
            {
                using var link = ShellLink.Load(lnk);
                if (link == null) return Fail($"读取快捷方式失败：{lnk}");

                link.SetTarget(target, cmdArgs, workDir);
                if (!link.Save()) return Fail($"保存失败：{lnk}");

                ctx.Shell.NotifyItem(lnk);
                return Done($"{Path.GetFileName(lnk)} → {target}");
            }
            catch (Exception ex) { return Fail($"改快捷方式失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- lnk.create

        public static Task<ActionResult> LnkCreate(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var lnk = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "lnk"), ctx, pid);
            var target = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "target"), ctx, pid);
            var cmdArgs = PathExpander.Arg(ctx, pid, a.Args, "args");
            var workDir = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "workDir"), ctx, pid);
            var icon = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "icon"), ctx, pid);
            var iconIndex = PathExpander.Int(a.Args, "index", 0);
            var description = PathExpander.Arg(ctx, pid, a.Args, "description");
            var overwrite = PathExpander.Bool(a.Args, "overwrite", true);

            if (string.IsNullOrWhiteSpace(lnk)) return Fail("shell.lnk.create 缺少 lnk");
            if (string.IsNullOrWhiteSpace(target)) return Fail("shell.lnk.create 缺少 target");
            if (!File.Exists(target)) return Fail($"目标不存在：{target}");
            if (File.Exists(lnk) && !overwrite) return Skip($"快捷方式已存在：{lnk}");

            try
            {
                if (!ctx.Shell.CreateShortcut(lnk, target, cmdArgs, workDir, icon, iconIndex))
                    return Fail($"创建快捷方式失败：{lnk}");

                // 描述要用 ShellLink 单独设：CreateShortcut 不处理
                if (!string.IsNullOrWhiteSpace(description))
                {
                    try
                    {
                        using var link = ShellLink.Load(lnk);
                        if (link != null) { link.SetDescription(description); link.Save(); }
                    }
                    catch { }
                }

                ctx.Shell.NotifyDirectory(Path.GetDirectoryName(lnk) ?? string.Empty);
                return Done($"已创建 {Path.GetFileName(lnk)} → {Path.GetFileName(target)}");
            }
            catch (Exception ex) { return Fail($"创建快捷方式失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- notify

        /// <summary>
        /// shell.notify。args.scope：
        ///   assoc（默认）— 全量通知，改完关联/图标必须调
        ///   item          — 只通知某个 lnk，需要 path
        ///   directory     — 只通知某个目录，需要 path
        /// </summary>
        public static Task<ActionResult> Notify(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var scope = (PathExpander.Arg(ctx, pid, a.Args, "scope", "assoc") ?? "assoc").ToLowerInvariant();
            var path = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "path"), ctx, pid);

            try
            {
                switch (scope)
                {
                    case "item":
                        if (string.IsNullOrWhiteSpace(path)) return Fail("scope=item 需要 path");
                        ctx.Shell.NotifyItem(path);
                        return Done($"已通知 item：{Path.GetFileName(path)}");

                    case "directory":
                        if (string.IsNullOrWhiteSpace(path)) return Fail("scope=directory 需要 path");
                        ctx.Shell.NotifyDirectory(path);
                        return Done($"已通知目录：{path}");

                    default:
                        ctx.Shell.NotifyChanged();
                        return Done("已广播 SHCNE_ASSOCCHANGED");
                }
            }
            catch (Exception ex) { return Fail($"通知失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- icon.convert

        public static Task<ActionResult> IconConvert(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var from = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "from"), ctx, pid);
            var to   = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "to"), ctx, pid);
            var sizes = PathExpander.List(ctx, pid, a.Args, "sizes");

            if (string.IsNullOrWhiteSpace(from)) return Fail("icon.convert 缺少 from");
            if (string.IsNullOrWhiteSpace(to))   return Fail("icon.convert 缺少 to");
            if (!File.Exists(from)) return Fail($"源图不存在：{from}");

            try
            {
                int[] arr = null;
                if (sizes.Count > 0)
                {
                    var list = new List<int>();
                    foreach (var s in sizes)
                        if (int.TryParse(s, out var n) && n >= 16 && n <= 512) list.Add(n);
                    if (list.Count > 0) arr = list.ToArray();
                }

                var made = ctx.Icon.ConvertToIco(from, to, arr);
                if (string.IsNullOrEmpty(made)) return Fail($"ICO 生成失败：{from}");

                var readBack = IconService.ReadIcoSizes(made);
                return Done($"{Path.GetFileName(from)} → {Path.GetFileName(made)}（" +
                            $"{readBack.Count} 帧：{string.Join("/", readBack)}）");
            }
            catch (Exception ex) { return Fail($"ICO 生成失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- helpers

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Skip(string msg) => Task.FromResult(ActionResult.Skip(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
