using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Aether.Core.Protocols
{
    /// <summary>protocol.json 的映射。字段定义见 docs §7.2。</summary>
    public sealed class ProtocolManifest
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Version { get; set; } = "1.0.0";
        public string Author { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;

        /// <summary>主题强调色，如 #A855F7</summary>
        public string Accent { get; set; } = "#A855F7";

        public int Order { get; set; } = 100;

        /// <summary>"native" | "declarative"</summary>
        public string Type { get; set; } = "native";

        /// <summary>native 用：dll 文件名</summary>
        public string Entry { get; set; } = string.Empty;

        /// <summary>native 用：UserControl 的完整类型名</summary>
        public string View { get; set; } = string.Empty;

        /// <summary>declarative 用：动作序列文件名，相对本模块目录，默认 actions.json</summary>
        public string Actions { get; set; } = "actions.json";

        /// <summary>
        /// declarative 用：探针表达式。成立表示"已应用"，不成立表示"未应用"。
        /// 留空则状态永远是 Unknown —— 声明式协议没法自己推断，如实说不知道。
        /// </summary>
        public string ProbeWhen { get; set; } = string.Empty;

        public RequiresSpec Requires { get; set; } = new RequiresSpec();
        public List<string> Permissions { get; set; } = new List<string>();
        public ConfigSpec Config { get; set; } = new ConfigSpec();

        /// <summary>
        /// 更新段（docs/11 §7.2）。整个段缺失、或段落里 source 为空，
        /// 都表示这个模块不参与更新，只显示版本。
        /// 默认给一个空实例而不是 null —— 调用方不必到处判空。
        /// </summary>
        public UpdateSpec Update { get; set; } = new UpdateSpec();

        // ---------------- 运行时填充，不来自 json ----------------

        [JsonIgnore] public string Directory { get; set; } = string.Empty;
        [JsonIgnore] public string ManifestPath { get; set; } = string.Empty;
        [JsonIgnore] public bool LoadError { get; set; }
        [JsonIgnore] public string LoadErrorText { get; set; }

        /// <summary>
        /// 运行时算出的实际权限集。native 取 manifest 声明；
        /// declarative 取"从动作推导"与"manifest 声明"的交集 —— 声明了没用到不算数，
        /// 用到了没声明会被削掉。
        /// </summary>
        [JsonIgnore] public IReadOnlyCollection<string> EffectivePermissions { get; set; } =
            Array.Empty<string>();

        /// <summary>声明式协议：从 actions.json 推导出的权限（用于展示与差异提示）。</summary>
        [JsonIgnore] public IReadOnlyCollection<string> DerivedPermissions { get; set; } =
            Array.Empty<string>();

        /// <summary>
        /// 依赖预检是否通过（管理员 / 最低系统版本 / .NET 版本 / 依赖路径）。
        /// false 时模块在界面上置灰并显示 <see cref="UnavailableReason"/>，而不是等用户点进去才炸。
        /// </summary>
        [JsonIgnore] public bool Usable { get; set; } = true;

        /// <summary>不可用原因，给用户看的一句话。</summary>
        [JsonIgnore] public string UnavailableReason { get; set; } = string.Empty;

        public override string ToString() => $"{Id} v{Version} ({Type})";
    }

    public sealed class RequiresSpec
    {
        public bool Admin { get; set; }
        public string MinOs { get; set; } = "6.1";
        public string Dotnet { get; set; } = "6.0";
        public List<string> Paths { get; set; } = new List<string>();
    }

    /// <summary>
    /// protocol.json 的 <c>update</c> 段。字段全部可选、缺失一律为 null，
    /// 因此旧模块（没有这个段）的解析结果与 v0.5.1 完全一致。
    /// 各字段缺失时的语义见 docs/11 §7.2：
    ///   channel   缺失 → stable
    ///   source    缺失 → 不参与更新，只显示版本
    ///   minShell  缺失 → 不校验
    ///   actionSet 缺失 → 不校验
    ///   sha256    缺失 → 跳过校验（只 Warn，不拦截）
    ///   changelog 缺失 → 空
    /// </summary>
    public sealed class UpdateSpec
    {
        /// <summary>stable / beta</summary>
        public string Channel { get; set; }

        /// <summary>更新来源，形如 github:owner/repo/modules/&lt;id&gt; 或 url:https://…</summary>
        public string Source { get; set; }

        /// <summary>要求的最低宿主（Shell）版本，缺失不校验。</summary>
        public string MinShell { get; set; }

        /// <summary>要求的指令集版本，低于宿主时只告警，不置灰。</summary>
        public string ActionSet { get; set; }

        /// <summary>更新包 sha256，缺失时跳过校验。</summary>
        public string Sha256 { get; set; }

        /// <summary>变更说明，缺失视为空。</summary>
        public string Changelog { get; set; }

        /// <summary>channel 的生效值：缺失即 stable。</summary>
        [JsonIgnore]
        public string EffectiveChannel =>
            string.IsNullOrWhiteSpace(Channel) ? "stable" : Channel.Trim();

        /// <summary>
        /// 这个模块是否参与更新。source 是唯一开关 ——
        /// docs/11 §7.2 明确：source 缺失即「不参与更新，只显示版本」。
        /// </summary>
        [JsonIgnore]
        public bool IsConfigured => !string.IsNullOrWhiteSpace(Source);

        public override string ToString() =>
            IsConfigured ? $"{EffectiveChannel}:{Source}" : "(不参与更新)";
    }

    public sealed class ConfigSpec
    {
        public string Schema { get; set; } = string.Empty;

        /// <summary>默认配置，以 JSON 原文保存，避免类型推断问题。</summary>
        public System.Text.Json.JsonElement Default { get; set; }
    }
}
