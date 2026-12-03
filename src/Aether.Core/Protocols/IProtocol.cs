using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Archive;
using Aether.Capabilities.Http;
using Aether.Capabilities.Icon;
using Aether.Capabilities.Process;
using Aether.Capabilities.Registry;
using Aether.Capabilities.Shell;
using Aether.Capabilities.Wallpaper;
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

        /// <summary>
        /// 能力层与协议模块统一使用的日志接口。
        /// Core 的 LogService 是完整实现，但协议模块只需要写，不需要读，
        /// 所以这里暴露窄接口，避免模块被迫引用 Core 的日志实现细节。
        /// </summary>
        ILogSink LogSink { get; }

        /// <summary>渲染信息由 Shell 层注入，Core 不引用 WPF。</summary>
        IRenderInfo Render { get; }

        // ---- 能力层（M2） ----

        RegistryService Registry { get; }
        ShellService Shell { get; }
        IconService Icon { get; }
        WallpaperService Wallpaper { get; }
        ProcessService Processes { get; }
        HttpService Http { get; }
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

        Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct);
        Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct);
        Task<ActionResult> ExecuteAsync(PlannedAction action, IContext ctx,
                                        IProgress<StepProgress> progress,
                                        CancellationToken ct);
        Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct);
        Task<RollbackResult> RollbackAsync(IContext ctx, CancellationToken ct);
    }

    /// <summary>
    /// 协议自带界面。Core 不引用 WPF，所以这里只约束生命周期，
    /// 具体类型（UserControl）由 Shell 层判断。
    /// 模块 manifest 里写 "view": "命名空间.类型名" 即可被宿主加载。
    /// </summary>
    public interface IProtocolView
    {
        /// <summary>宿主创建视图后调用一次，注入上下文与协议实例。</summary>
        void Initialize(IContext ctx, IProtocol protocol);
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
