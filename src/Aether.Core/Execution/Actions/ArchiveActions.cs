using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>压缩指令：archive.extract。</summary>
    internal static class ArchiveActions
    {
        public static Task<ActionResult> Extract(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var zip  = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "zip"), ctx, pid);
            var dest = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "dest"), ctx, pid);
            var filter = PathExpander.Arg(ctx, pid, a.Args, "filter");
            var strip = PathExpander.Bool(a.Args, "stripTopLevel", true);

            if (string.IsNullOrWhiteSpace(zip))  return Fail("archive.extract 缺少 zip");
            if (string.IsNullOrWhiteSpace(dest)) return Fail("archive.extract 缺少 dest");
            if (!File.Exists(zip)) return Fail($"压缩包不存在：{zip}");

            try
            {
                var n = ctx.Archive.ExtractZip(zip, dest, filter, strip);
                if (n <= 0)
                    return Fail($"解压出 0 个文件（过滤条件：{filter ?? "无"}）");

                return Done($"解压 {n} 个文件 → {dest}");
            }
            catch (Exception ex) { return Fail($"解压失败：{ex.Message}", ex); }
        }

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
