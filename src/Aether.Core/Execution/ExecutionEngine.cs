using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Logging;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution
{
    /// <summary>单步执行记录。</summary>
    public sealed class ActionRecord
    {
        public int Index { get; set; }
        public PlannedAction Action { get; set; }
        public ActionResult Result { get; set; }
        public override string ToString() => $"{Index}. {Action?.Description} -> {Result}";
    }

    /// <summary>一次完整执行的报告。</summary>
    public sealed class ExecutionReport
    {
        public string ProtocolId { get; set; } = string.Empty;
        public string SessionId { get; set; } = string.Empty;
        public bool DryRun { get; set; }
        public long ElapsedMs { get; set; }
        public List<ActionRecord> Records { get; } = new List<ActionRecord>();

        public int Total => Records.Count;
        public int OkCount { get { int n = 0; foreach (var r in Records) if (r.Result != null && r.Result.Ok) n++; return n; } }
        public int SkipCount { get { int n = 0; foreach (var r in Records) if (r.Result != null && r.Result.Skipped) n++; return n; } }
        public int FailCount { get { int n = 0; foreach (var r in Records) if (r.Result != null && r.Result.Failed) n++; return n; } }
        public bool AllOk => FailCount == 0;

        /// <summary>
        /// 环境体检没通过时的原因。非空表示压根没进入执行阶段。
        ///
        /// 这个字段存在的理由：体检失败时一步都没跑，统计全是 0，
        /// 只显示"成功 0 · 跳过 0 · 失败 0"会让人以为什么都没发生，
        /// 而实际上是被挡在门外了。
        /// </summary>
        public string ValidationMessage { get; set; } = string.Empty;

        public bool ValidationFailed => !string.IsNullOrEmpty(ValidationMessage);

        public string SummaryText =>
            ValidationFailed
                ? $"校验未通过：{ValidationMessage}"
                : DryRun
                    ? $"预演：{Total} 步"
                    : $"成功 {OkCount} · 跳过 {SkipCount} · 失败 {FailCount} · {ElapsedMs} ms";
    }

    /// <summary>
    /// 执行流水线：Plan → (Dry-Run) → Execute → 汇总。
    /// 引擎负责循环、日志、耗时、取消；协议只管单步怎么做。
    /// </summary>
    public sealed class ExecutionEngine
    {
        private readonly LogService _log;

        public ExecutionEngine(LogService log)
        {
            _log = log;
        }

        /// <summary>
        /// 取某协议当前的授予集，供 <see cref="ProtocolScope"/> 使用。
        /// 返回 null = 不受管辖（没注入权限解析器、或该协议没登记）。
        /// </summary>
        private static IReadOnlyCollection<string> ResolveGranted(IContext ctx, string protocolId)
            => ctx is AetherContext ac ? ac.GrantedFor(protocolId) : null;

        public async Task<ExecutionReport> RunAsync(
            IProtocol protocol,
            IContext ctx,
            bool dryRun,
            IProgress<StepProgress> progress,
            CancellationToken ct)
        {
            var report = new ExecutionReport
            {
                ProtocolId = protocol?.Manifest?.Id ?? "?",
                SessionId = ctx?.SessionId ?? string.Empty,
                DryRun = dryRun
            };

            if (protocol == null)
            {
                _log.Error("执行失败：协议为 null");
                return report;
            }

            var sw = Stopwatch.StartNew();
            var pid = protocol.Manifest.Id;

            // ---- 1. 体检 ----
            ValidateResult v;
            try
            {
                v = await protocol.ValidateAsync(ctx, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error("环境体检异常", pid, "validate", ex);
                v = ValidateResult.Reject("环境体检异常：" + ex.Message);
            }

            if (v != null && !v.Ok)
            {
                _log.Warn($"环境体检未通过：{v.Message}", pid, "validate");
                foreach (var p in v.Problems) _log.Warn("  · " + p, pid, "validate");
                report.ValidationMessage = v.Message ?? "环境体检未通过";
                report.ElapsedMs = sw.ElapsedMilliseconds;
                return report;
            }

            // ---- 2. 计划 ----
            IReadOnlyList<PlannedAction> plan;
            try
            {
                plan = await protocol.PlanAsync(ctx, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error("生成计划失败", pid, "plan", ex);
                report.ElapsedMs = sw.ElapsedMilliseconds;
                return report;
            }

            if (plan == null || plan.Count == 0)
            {
                _log.Info("没有需要执行的动作（可能已经全部应用）", pid, "plan");
                report.ElapsedMs = sw.ElapsedMilliseconds;
                return report;
            }

            _log.Info($"计划 {plan.Count} 步{(dryRun ? "（预演模式，不会改动系统）" : "")}", pid, "plan");

            // ---- 3. 执行 ----
            _log.BeginSession(pid);

            for (int i = 0; i < plan.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    _log.Warn("用户取消", pid, "execute");
                    break;
                }

                var action = plan[i];
                var step = new StepProgress
                {
                    Index = i + 1,
                    Total = plan.Count,
                    ActionId = action.Type,
                    Description = action.Description
                };
                try { progress?.Report(step); } catch { }

                var rec = new ActionRecord { Index = i + 1, Action = action };

                if (dryRun)
                {
                    _log.Info($"[预演] {action.Type} — {action.Description}", pid, action.Type, i + 1);
                    rec.Result = ActionResult.Success("dry-run");
                    report.Records.Add(rec);
                    continue;
                }

                var stepSw = Stopwatch.StartNew();
                ActionResult ar;
                try
                {
                    // W7：把「当前协议 + 授予集」压进异步上下文。
                    // 能力层的高风险方法（壁纸 / 注册表写 / 进程结束 / 快捷方式）
                    // 靠它判定权限，从而让 native 协议的私有动作也受管辖 ——
                    // 这些动作不走指令表，原来的闸门拦不到。
                    var granted = ResolveGranted(ctx, pid);
                    using (ProtocolScope.Enter(pid, granted))
                    {
                        ar = await protocol.ExecuteAsync(action, ctx, progress, ct).ConfigureAwait(false);
                    }
                    if (ar == null) ar = ActionResult.Success();
                }
                catch (OperationCanceledException)
                {
                    ar = ActionResult.Cancel();
                }
                catch (Exception ex)
                {
                    ar = ActionResult.Fail(ex.Message, ex);
                }
                stepSw.Stop();
                ar.ElapsedMs = stepSw.ElapsedMilliseconds;

                rec.Result = ar;
                report.Records.Add(rec);

                switch (ar.Status)
                {
                    case ResultStatus.Ok:
                        _log.Info($"{action.Description} — {ar.Message}", pid, action.Type, i + 1, ar.ElapsedMs);
                        break;
                    case ResultStatus.Skipped:
                        _log.Info($"{action.Description} — 跳过：{ar.Message}", pid, action.Type, i + 1, ar.ElapsedMs);
                        break;
                    case ResultStatus.Cancelled:
                        _log.Warn($"{action.Description} — 已取消", pid, action.Type, i + 1, ar.ElapsedMs);
                        break;
                    default:
                        _log.Write(LogLevel.Error,
                            $"{action.Description} — 失败：{ar.Message}",
                            pid, action.Type, i + 1, ar.ElapsedMs,
                            ar.Error?.ToString());
                        if (!action.Optional)
                        {
                            _log.Error("该步不可跳过，中止后续执行", pid, action.Type);
                            _log.EndSession(pid);
                            report.ElapsedMs = sw.ElapsedMilliseconds;
                            return report;
                        }
                        break;
                }
            }

            _log.EndSession(pid);
            sw.Stop();
            report.ElapsedMs = sw.ElapsedMilliseconds;
            _log.Info($"执行结束：{report.SummaryText}", pid, "done", 0, report.ElapsedMs);
            return report;
        }
    }
}
