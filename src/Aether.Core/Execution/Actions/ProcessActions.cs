using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>进程 / 服务指令：proc.kill / proc.wait / proc.list / service.stop。</summary>
    internal static class ProcessActions
    {
        private static List<string> Names(IContext ctx, string pid,
                                          Dictionary<string, object> args, PlannedAction a)
        {
            var list = PathExpander.List(ctx, pid, args, "names");
            if (list.Count == 0)
            {
                var single = PathExpander.Arg(ctx, pid, args, "name");
                if (!string.IsNullOrWhiteSpace(single)) list.Add(single);
            }
            return list;
        }

        // ---------------------------------------------------------------- kill

        public static Task<ActionResult> Kill(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var names = Names(ctx, pid, a.Args, a);
            var retries = PathExpander.Int(a.Args, "retries", 2);

            if (names.Count == 0) return Fail("proc.kill 缺少 names 或 name");

            try
            {
                var results = ctx.Processes.KillAll(names, retries);
                int found = 0, killed = 0, remain = 0;
                var detail = new StringBuilder();

                foreach (var r in results)
                {
                    found += r.Found;
                    killed += r.Killed;
                    remain += r.Remaining;
                    if (r.Found > 0)
                        detail.Append($"{r.Name}:{r.Killed}/{r.Found}({r.Method}) ");
                }

                if (found == 0) return Skip($"全部未运行（{names.Count} 个进程名）");
                if (remain == 0) return Done($"结束 {killed}/{found} 个进程 · {detail.ToString().Trim()}");

                return Fail($"仍有 {remain} 个进程未结束 · {detail.ToString().Trim()}，" +
                            "可能开着自我保护；请关闭后重试");
            }
            catch (Exception ex) { return Fail($"结束进程失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- wait

        public static Task<ActionResult> Wait(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var names = Names(ctx, pid, a.Args, a);
            var timeout = PathExpander.Int(a.Args, "timeoutMs", 8000);

            if (names.Count == 0) return Fail("proc.wait 缺少 names 或 name");

            try
            {
                foreach (var n in names)
                {
                    ct.ThrowIfCancellationRequested();
                    ctx.Processes.WaitForExit(n, timeout);
                }
                return Done($"等待 {names.Count} 个进程退出（每个上限 {timeout} ms）");
            }
            catch (Exception ex) { return Fail($"等待失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- list

        public static Task<ActionResult> List(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var names = Names(ctx, pid, a.Args, a);
            try
            {
                if (names.Count == 0)
                {
                    // 不传名字就列出所有（只返回前 40 个，避免日志炸掉）
                    var all = new List<string>();
                    foreach (var p in System.Diagnostics.Process.GetProcesses())
                    {
                        try { all.Add(p.ProcessName); } catch { }
                        finally { p.Dispose(); }
                    }
                    all.Sort(StringComparer.OrdinalIgnoreCase);
                    var res0 = ActionResult.Success($"{all.Count} 个进程");
                    res0.Detail = all;
                    return Task.FromResult(res0);
                }

                var found = ctx.Processes.Find(names.ToArray());
                var lines = new List<string>();
                foreach (var f in found)
                    lines.Add($"{f.Name}({f.Id}) {f.WorkingSetMB} MB  {f.Path}");

                var r = ActionResult.Success(
                    found.Count == 0 ? "没有匹配的进程" : $"匹配 {found.Count} 个进程");
                r.Detail = lines;
                return Task.FromResult(r);
            }
            catch (Exception ex) { return Fail($"枚举进程失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- service.stop

        public static Task<ActionResult> StopService(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var names = Names(ctx, pid, a.Args, a);
            if (names.Count == 0) return Fail("service.stop 缺少 names 或 name");

            if (!ctx.IsElevated)
                return Fail("停止服务需要管理员权限，请以管理员身份重新启动工具箱");

            try
            {
                int ok = 0;
                var bad = new List<string>();

                foreach (var n in names)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = ctx.Processes.GetServiceState(n);
                    if (string.IsNullOrEmpty(before) || before == "NOT_FOUND")
                    {
                        bad.Add($"{n}(不存在)");
                        continue;
                    }
                    if (before == "STOPPED" || before == "STOP_PENDING")
                    {
                        ok++;
                        continue;
                    }

                    if (ctx.Processes.StopService(n)) ok++;
                    else bad.Add($"{n}({ctx.Processes.GetServiceState(n)})");
                }

                if (bad.Count == 0) return Done($"{ok} 个服务已停止");
                return Fail($"已停 {ok} 个；未成功：{string.Join("、", bad)}");
            }
            catch (Exception ex) { return Fail($"停止服务失败：{ex.Message}", ex); }
        }

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Skip(string msg) => Task.FromResult(ActionResult.Skip(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
