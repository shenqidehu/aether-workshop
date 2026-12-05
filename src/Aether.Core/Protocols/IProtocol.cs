using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Archive;
using Aether.Capabilities.Crypto;
using Aether.Capabilities.Http;
using Aether.Capabilities.Icon;
using Aether.Capabilities.Image;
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

        /// <summary>
        /// 某协议是否被授予某个权限（词表见 <see cref="Aether.Core.Execution.Permissions"/>）。
        ///
        /// 语义：
        ///   · 宿主登记过该协议 → 严格按登记的权限集判定；
        ///   · 宿主没登记（自测、诊断中心、内置调用）→ 放行。
        ///     因为模块必须经 ProtocolManager 加载才会出现在界面上，
        ///     "不在册"不构成绕过途径，反而能避免把工具自己的内部调用锁死。
        /// </summary>
        bool Permits(string protocolId, string permission);

        // ---- 能力层（M2） ----

        RegistryService Registry { get; }
        ShellService Shell { get; }
        IconService Icon { get; }
        WallpaperService Wallpaper { get; }
        ProcessService Processes { get; }
        HttpService Http { get; }

        // ---- 能力层扩充（v0.5.0） ----
        // 声明式轨道的 archive.extract / fs.hash / image.convert 指令要用这些；
        // M6 资源下载协议也依赖它们，所以不再藏在 HttpService 内部。

        /// <summary>zip 解压与打包。</summary>
        ArchiveService Archive { get; }

        /// <summary>SHA256 文件指纹。</summary>
        CryptoService Crypto { get; }

        /// <summary>镜像候选解析。HttpService 内部已有一份，这里直接暴露给协议自己拼 URL。</summary>
        MirrorService Mirror { get; }

        /// <summary>图片格式互转（PNG/JPG/BMP），壁纸落盘与 image.convert 用。</summary>
        ImageService Image { get; }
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

        /// <summary>
        /// 产出该动作的协议 id。声明式协议用它展开 ${cfg.x}。
        /// native 协议可以不管；执行引擎也不读它。
        /// </summary>
        public string Owner { get; set; } = string.Empty;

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
