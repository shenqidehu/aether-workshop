using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Http;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>网络指令：http.get / http.multi。都走 HttpService 的镜像链 + 断点续传 + 校验。</summary>
    internal static class NetActions
    {
        public static async Task<ActionResult> Get(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var url = PathExpander.Arg(ctx, pid, a.Args, "url");
            var to  = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "to"), ctx, pid);
            var sha = PathExpander.Arg(ctx, pid, a.Args, "sha256");
            var mirror = PathExpander.Arg(ctx, pid, a.Args, "mirror", MirrorService.ModeAuto);

            if (string.IsNullOrWhiteSpace(url)) return ActionResult.Fail("http.get 缺少 url");
            if (string.IsNullOrWhiteSpace(to))  return ActionResult.Fail("http.get 缺少 to");

            // 目标已存在且校验通过 → 跳过，这是幂等的关键
            if (File.Exists(to) && !string.IsNullOrWhiteSpace(sha) && ctx.Crypto.VerifyFile(to, sha))
                return ActionResult.Skip($"已下载且校验通过：{Path.GetFileName(to)}");

            var opts = new DownloadOptions
            {
                ExpectedSha256 = sha,
                Resume = PathExpander.Bool(a.Args, "resume", true),
                MaxRetries = PathExpander.Int(a.Args, "retries", 3),
                Concurrency = PathExpander.Int(a.Args, "concurrency", 4),
                MirrorMode = mirror
            };

            var r = await ctx.Http.DownloadAsync(url, to, opts, null, ct).ConfigureAwait(false);

            if (r == null) return ActionResult.Fail("下载返回空结果");
            if (r.Ok)
                return ActionResult.Success(
                    $"{Path.GetFileName(to)}（{FormatSize(r.Bytes)}，{r.ElapsedMs} ms，" +
                    $"共 {r.Attempts} 次尝试）");

            return ActionResult.Fail(r.Message ?? "下载失败");
        }

        /// <summary>
        /// http.multi：一次下多个。
        /// args.items 是数组，每项 { url, to, sha256? }。
        /// 串行执行而不是并行：教室网络带宽有限，并行只会让每个都变慢且更难排错。
        /// </summary>
        public static async Task<ActionResult> Multi(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var items = ReadItems(a.Args, "items");
            if (items.Count == 0) return ActionResult.Fail("http.multi 的 items 为空");

            int ok = 0, skipped = 0, failedCount = 0;
            var failures = new List<string>();

            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();

                var url = PathExpander.Expand(Str(it, "url"), ctx, pid);
                var to  = PathExpander.ExpandFull(Str(it, "to"), ctx, pid);
                var sha = Str(it, "sha256");

                if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(to))
                {
                    failedCount++;
                    failures.Add("(缺少 url 或 to)");
                    continue;
                }

                if (File.Exists(to) && !string.IsNullOrWhiteSpace(sha) && ctx.Crypto.VerifyFile(to, sha))
                {
                    skipped++;
                    continue;
                }

                var opts = new DownloadOptions
                {
                    ExpectedSha256 = string.IsNullOrWhiteSpace(sha) ? null : sha,
                    MaxRetries = PathExpander.Int(a.Args, "retries", 3),
                    MirrorMode = PathExpander.Arg(ctx, pid, a.Args, "mirror", MirrorService.ModeAuto)
                };

                try
                {
                    var r = await ctx.Http.DownloadAsync(url, to, opts, null, ct).ConfigureAwait(false);
                    if (r != null && r.Ok) ok++;
                    else
                    {
                        failedCount++;
                        failures.Add($"{Path.GetFileName(to)}: {r?.Message ?? "失败"}");
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failedCount++;
                    failures.Add($"{Path.GetFileName(to)}: {ex.Message}");
                }
            }

            var summary = $"下载 {ok} 个 · 跳过 {skipped} 个 · 失败 {failedCount} 个";
            if (failedCount == 0)
                return ActionResult.Success(summary);

            return ActionResult.Fail(summary + "；" + string.Join("；", failures));
        }

        // ---------------------------------------------------------------- 内部

        private static string Str(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.TryGetValue(key, out var v) || v == null) return null;
            if (v is JsonElement je)
                return je.ValueKind == JsonValueKind.String ? je.GetString() : null;
            return v.ToString();
        }

        private static List<Dictionary<string, object>> ReadItems(
            Dictionary<string, object> args, string key)
        {
            var list = new List<Dictionary<string, object>>();
            if (args == null || !args.TryGetValue(key, out var v) || v == null) return list;

            if (v is JsonElement je && je.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in je.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in e.EnumerateObject())
                    {
                        d[p.Name] = p.Value.ValueKind == JsonValueKind.String
                            ? (object)p.Value.GetString()
                            : p.Value.GetRawText();
                    }
                    list.Add(d);
                }
            }
            return list;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("F2") + " MB";
        }
    }
}
