using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Config;
using Aether.Core.Logging;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>协议执行时能拿到的一切。原生模块只依赖这个接口，不依赖 WPF。</summary>
    public interface IContext
    {
        PathResolver Paths { get; }
        ConfigStore Config { get; }
        LogService Log { get; }
        bool IsElevated { get; }
        string SessionId { get; }

        /// <summary>渲染信息由 Shell 层注入，Core 不引用 WPF。</summary>
        IRenderInfo Render { get; }
    }

    /// <summary>渲染能力抽象。Shell 层实现，Core 只读。</summary>
    public interface IRenderInfo
    {
        int TierLevel { get; }          // 0 / 1 / 2
        int TierRaw { get; }
        bool DwmEnabled { get; }
        int MaxTextureSize { get; }
        string GpuName { get; }

        /// <summary>最终生效的 UI 档位：A / B / C / D</summary>
        char QualityTier { get; }
    }

    /// <summary>计划中的一个原子动作。</summary>
    public sealed class PlannedAction
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>动作类型，如 shell.wallpaper / reg.set。见 docs §7.3。</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>给人看的一句话描述。</summary>
        public string Description { get; set; } = string.Empty;

        public Dictionary<string, object> Args { get; set; } = new Dictionary<string, object>();

        /// <summary>失败是否中断整个计划。默认中断。</summary>
        public bool Optional { get; set; }

        /// <summary>条件表达式，空表示总是执行。</summary>
        public string When { get; set; }

        /// <summary>会改动系统的动作，UI 上要标红并要求二次确认。</summary>
        public bool IsRisky { get; set; }

        public override string ToString() => $"{Type}: {Description}";
    }

    /// <summary>
    /// 协议接口。实现放在 modules\&lt;id&gt;\ 下的 dll 里。
    /// 生命周期：Validate → Plan → (Execute × N) → Probe → 可选 Rollback。
    /// </summary>
    public interface IProtocol
    {
        ProtocolManifest Manifest { get; }

        /// <summary>环境体检：管理员、路径、依赖软件是否就位。</summary>
        Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct);

        /// <summary>生成计划。Dry-Run 和执行共用这一份。</summary>
        Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct);

        /// <summary>执行单步。引擎负责循环、日志、耗时统计。</summary>
        Task<ActionResult> ExecuteAsync(PlannedAction action, IContext ctx,
                                        IProgress<StepProgress> progress,
                                        CancellationToken ct);

        /// <summary>探测当前系统上这个协议是否已生效。</summary>
        Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct);

        /// <summary>回滚。不支持时返回 Ok=false + "not supported"。</summary>
        Task<RollbackResult> RollbackAsync(IContext ctx, CancellationToken ct);
    }

    /// <summary>协议基类：提供默认的 Probe / Rollback 实现，减少样板代码。</summary>
    public abstract class ProtocolBase : IProtocol
    {
        public abstract ProtocolManifest Manifest { get; }

        public virtual Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ValidateResult.Pass());

        public abstract Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct);

        public abstract Task<ActionResult> ExecuteAsync(PlannedAction action, IContext ctx,
                                                        IProgress<StepProgress> progress,
                                                        CancellationToken ct);

        public virtual Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ProtocolStateResult.Of(ProtocolState.Unknown, "未实现探测"));

        public virtual Task<RollbackResult> RollbackAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(new RollbackResult { Ok = false, Message = "该协议不支持回滚" });
    }
}
