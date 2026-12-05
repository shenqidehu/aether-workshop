using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>文件系统指令：fs.copy / fs.move / fs.delete / fs.ensureDir / fs.hash。</summary>
    internal static class FileActions
    {
        /// <summary>
        /// fs.delete 的路径白名单根。
        /// 声明式模块的 actions.json 可能来自仓库，不能让一句 "fs.delete" 把 C:\Windows 删了。
        /// 要删白名单外的路径，必须显式写 "unsafe": true。
        /// </summary>
        private static IEnumerable<string> SafeRoots(IContext ctx)
        {
            yield return ctx.Paths.Expand("${TOOLBOX}");
            yield return ctx.Paths.Expand("${DATA}");
            yield return ctx.Paths.Expand("${CACHE}");
            yield return ctx.Paths.Expand("${DOWNLOADS}");
            yield return ctx.Paths.Expand("${ASSETS}");
            yield return ctx.Paths.Expand("${DESKTOP}");
            yield return ctx.Paths.Expand("${PUBLIC_DESKTOP}");
            yield return ctx.Paths.Expand("${TEMP}");
        }

        private static bool IsUnderSafeRoot(string fullPath, IContext ctx)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            foreach (var root in SafeRoots(ctx))
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                var r = root.TrimEnd('\\') + "\\";
                if (fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(fullPath.TrimEnd('\\') + "\\", r, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- 越界闸门

        /// <summary>
        /// 越界写入/删除的权限闸门（第二把锁）。
        /// 第一把锁是路径白名单 —— 它能防手滑，但防不住"协议本来就想写系统目录"。
        /// 返回 null 表示放行。
        /// </summary>
        private static Task<ActionResult> CheckOutOfRoots(string actionName, string target,
                                                          IContext ctx, string pid)
        {
            if (IsUnderSafeRoot(target, ctx)) return null;
            if (ctx.Permits(pid, Permissions.FsWriteSystem)) return null;

            return Fail($"权限不足，已拒绝 {actionName} {target}：" +
                        $"需要 {Permissions.FsWriteSystem}（{Permissions.Describe(Permissions.FsWriteSystem)}）");
        }

        // ---------------------------------------------------------------- copy

        public static Task<ActionResult> Copy(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var from = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "from"), ctx, pid);
            var to   = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "to"), ctx, pid);
            var overwrite = PathExpander.Bool(a.Args, "overwrite", true);

            if (string.IsNullOrWhiteSpace(from)) return Fail("fs.copy 缺少 from");
            if (string.IsNullOrWhiteSpace(to))   return Fail("fs.copy 缺少 to");

            var gate = CheckOutOfRoots("复制到", to, ctx, pid);
            if (gate != null) return gate;

            try
            {
                if (Directory.Exists(from))
                {
                    Directory.CreateDirectory(to);
                    int n = 0;
                    foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(from, f);
                        var dst = Path.Combine(to, rel);
                        var d = Path.GetDirectoryName(dst);
                        if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
                        File.Copy(f, dst, overwrite);
                        n++;
                    }
                    return Done($"复制目录 {n} 个文件 → {to}");
                }

                if (!File.Exists(from)) return Fail($"源不存在：{from}");

                var dir = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(to) && !overwrite) return Skip($"目标已存在：{to}");
                File.Copy(from, to, overwrite);
                return Done($"{Path.GetFileName(from)} → {to}");
            }
            catch (Exception ex) { return Fail($"复制失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- move

        public static Task<ActionResult> Move(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var from = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "from"), ctx, pid);
            var to   = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "to"), ctx, pid);
            var overwrite = PathExpander.Bool(a.Args, "overwrite", true);

            if (string.IsNullOrWhiteSpace(from)) return Fail("fs.move 缺少 from");
            if (string.IsNullOrWhiteSpace(to))   return Fail("fs.move 缺少 to");

            var gate = CheckOutOfRoots("移动到", to, ctx, pid);
            if (gate != null) return gate;

            try
            {
                if (Directory.Exists(from))
                {
                    if (Directory.Exists(to) && overwrite) Directory.Delete(to, true);
                    var parent = Path.GetDirectoryName(to);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    Directory.Move(from, to);
                    return Done($"目录已移动 → {to}");
                }

                if (!File.Exists(from)) return Fail($"源不存在：{from}");

                var dir = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(to))
                {
                    if (!overwrite) return Skip($"目标已存在：{to}");
                    File.Delete(to);
                }
                File.Move(from, to);
                return Done($"{Path.GetFileName(from)} → {to}");
            }
            catch (Exception ex) { return Fail($"移动失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- delete

        public static Task<ActionResult> Delete(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var raw = PathExpander.Arg(ctx, pid, a.Args, "path");
            var path = PathExpander.ExpandFull(raw, ctx, pid);
            var recursive = PathExpander.Bool(a.Args, "recursive", true);
            var allowUnsafe = PathExpander.Bool(a.Args, "unsafe", false);

            if (string.IsNullOrWhiteSpace(path)) return Fail("fs.delete 缺少 path");

            // 空路径 / 根路径一律拒绝：手滑写 ${DATA}\.. 也会被这里挡住
            if (path.Length <= 3 && path.EndsWith(":\\", StringComparison.Ordinal))
                return Fail($"拒绝删除盘符根目录：{path}");

            if (!allowUnsafe && !IsUnderSafeRoot(path, ctx))
            {
                return Fail(
                    $"拒绝删除工具箱之外的路径：{path}。" +
                    "只允许 ${TOOLBOX} / ${DATA} / ${CACHE} / ${DOWNLOADS} / ${ASSETS} / " +
                    "桌面 / ${TEMP} 之下；确需删除请显式写 \"unsafe\": true");
            }

            // 越界删除是两把锁：路径白名单（防手滑）+ 权限（防越权）。
            // 只写 "unsafe": true 还不够，协议必须真的被授予 fs.write.system。
            var deleteGate = CheckOutOfRoots("删除", path, ctx, pid);
            if (deleteGate != null) return deleteGate;

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    return Done($"已删除文件 {path}");
                }

                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive);
                    return Done($"已删除目录 {path}");
                }

                return Skip($"不存在，无需删除：{path}");
            }
            catch (Exception ex) { return Fail($"删除失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- ensureDir

        public static Task<ActionResult> EnsureDir(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var path = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "path"), ctx, pid);
            if (string.IsNullOrWhiteSpace(path)) return Fail("fs.ensureDir 缺少 path");

            try
            {
                if (Directory.Exists(path)) return Skip($"目录已存在：{path}");
                Directory.CreateDirectory(path);
                return Done($"已创建目录 {path}");
            }
            catch (Exception ex) { return Fail($"创建目录失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- hash

        public static Task<ActionResult> Hash(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var path = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "path"), ctx, pid);
            var expect = PathExpander.Arg(ctx, pid, a.Args, "sha256");

            if (string.IsNullOrWhiteSpace(path)) return Fail("fs.hash 缺少 path");
            if (!File.Exists(path)) return Fail($"文件不存在：{path}");

            var hash = ctx.Crypto.Sha256File(path);
            if (string.IsNullOrEmpty(hash)) return Fail($"计算哈希失败：{path}");

            if (!string.IsNullOrWhiteSpace(expect))
            {
                var ok = string.Equals(hash, expect.Trim(), StringComparison.OrdinalIgnoreCase);
                var r = ok ? ActionResult.Success($"SHA256 匹配 {hash.Substring(0, 16)}…")
                           : ActionResult.Fail($"SHA256 不匹配\n期望 {expect.Trim()}\n实际 {hash}");
                r.Detail = hash;
                return Task.FromResult(r);
            }

            var res = ActionResult.Success("SHA256 " + hash);
            res.Detail = hash;
            return Task.FromResult(res);
        }

        // ---------------------------------------------------------------- helpers

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Skip(string msg) => Task.FromResult(ActionResult.Skip(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
