using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>图片指令：image.convert（PNG/JPG/BMP 互转，可缩放）。</summary>
    internal static class ImageActions
    {
        public static Task<ActionResult> Convert(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var from = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "from"), ctx, pid);
            var to   = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "to"), ctx, pid);
            var quality = PathExpander.Int(a.Args, "quality", 95);
            var maxWidth = PathExpander.Int(a.Args, "maxWidth", 0);

            if (string.IsNullOrWhiteSpace(from)) return Fail("image.convert 缺少 from");
            if (string.IsNullOrWhiteSpace(to))   return Fail("image.convert 缺少 to");
            if (!File.Exists(from)) return Fail($"源图不存在：{from}");

            // 源和目标同一个文件：先转临时再替换，否则会边读边写把图写坏
            var target = to;
            var temp = false;
            if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to),
                              StringComparison.OrdinalIgnoreCase))
            {
                target = to + ".conv";
                temp = true;
            }

            try
            {
                if (!ctx.Image.Convert(from, target, quality, maxWidth))
                    return Fail($"转换失败：{Path.GetFileName(from)} → {Path.GetFileName(to)}");

                if (temp)
                {
                    File.Delete(to);
                    File.Move(target, to);
                }

                var size = new FileInfo(to).Length;
                var dim = ctx.Image.TryGetSize(to, out var w, out var h) ? $"{w}×{h}" : "尺寸未知";
                return Done($"{Path.GetFileName(from)} → {Path.GetFileName(to)}（{dim}，" +
                            $"{size / 1024} KB）");
            }
            catch (Exception ex)
            {
                try { if (temp && File.Exists(target)) File.Delete(target); } catch { }
                return Fail($"转换失败：{ex.Message}", ex);
            }
        }

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
