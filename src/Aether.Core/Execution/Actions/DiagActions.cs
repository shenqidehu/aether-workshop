using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>
    /// diag.snapshot：把当前环境写一份 JSON 快照。
    ///
    /// 和诊断中心（DiagnosticsProtocol）的区别：
    ///   诊断中心跑 22 项体检，产出给人看的报告包；
    ///   这里只做一个机读快照，目的是让后续指令能用 ${cfg.x} 之外的运行时值做判断，
    ///   或者在出问题时留一份"当时机器长什么样"的证据。
    /// </summary>
    internal static class DiagActions
    {
        public static Task<ActionResult> Snapshot(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            try
            {
                var outRaw = PathExpander.Arg(ctx, pid, a.Args, "out");
                var outPath = string.IsNullOrWhiteSpace(outRaw)
                    ? Path.Combine(ctx.Paths.Expand("${STATE}"),
                        "snapshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json")
                    : PathExpander.ExpandFull(outRaw, ctx, pid);

                var snap = new Dictionary<string, object>
                {
                    ["takenAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ["session"] = ctx.SessionId,
                    ["protocol"] = pid,
                    ["os"] = Env.OSVersionString,
                    ["osVersion"] = Env.OSVersion.ToString(),
                    ["isWin7Sp1"] = Env.IsWindows7Sp1,
                    ["is64BitOs"] = Env.Is64BitOS,
                    ["is64BitProcess"] = Env.Is64BitProcess,
                    ["clr"] = Env.CLRVersion,
                    ["framework"] = Env.FrameworkDescription,
                    ["processArch"] = Env.ProcessArchitecture,
                    ["machine"] = Env.MachineName,
                    ["user"] = Env.UserName,
                    ["elevated"] = ctx.IsElevated,
                    ["totalMemoryMB"] = Env.TotalPhysicalMemoryMB,
                    ["toolboxRoot"] = ctx.Paths.Expand("${TOOLBOX}"),
                    ["dataRoot"] = ctx.Paths.Expand("${DATA}"),
                    ["freeSpaceDataMB"] = Env.FreeSpaceMB(ctx.Paths.Expand("${DATA}")),
                    ["pathHasNonAscii"] = Env.HasNonAsciiOrSpace(ctx.Paths.Expand("${TOOLBOX}")),
                    ["renderTier"] = ctx.Render?.QualityTier.ToString(),
                    ["renderTierRaw"] = ctx.Render?.TierRaw ?? 0,
                    ["dwm"] = ctx.Render?.DwmEnabled ?? false,
                    ["gpu"] = ctx.Render?.GpuName,
                };

                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (!Json.SaveFile(outPath, snap))
                    return Fail($"写入快照失败：{outPath}");

                var r = ActionResult.Success($"环境快照 → {outPath}");
                r.Detail = snap;
                return Task.FromResult(r);
            }
            catch (Exception ex) { return Fail($"生成快照失败：{ex.Message}", ex); }
        }

        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
