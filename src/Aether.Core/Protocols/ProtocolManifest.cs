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

        public RequiresSpec Requires { get; set; } = new RequiresSpec();
        public List<string> Permissions { get; set; } = new List<string>();
        public ConfigSpec Config { get; set; } = new ConfigSpec();

        // ---------------- 运行时填充，不来自 json ----------------

        [JsonIgnore] public string Directory { get; set; } = string.Empty;
        [JsonIgnore] public string ManifestPath { get; set; } = string.Empty;
        [JsonIgnore] public bool LoadError { get; set; }
        [JsonIgnore] public string LoadErrorText { get; set; }

        public override string ToString() => $"{Id} v{Version} ({Type})";
    }

    public sealed class RequiresSpec
    {
        public bool Admin { get; set; }
        public string MinOs { get; set; } = "6.1";
        public string Dotnet { get; set; } = "6.0";
        public List<string> Paths { get; set; } = new List<string>();
    }

    public sealed class ConfigSpec
    {
        public string Schema { get; set; } = string.Empty;

        /// <summary>默认配置，以 JSON 原文保存，避免类型推断问题。</summary>
        public System.Text.Json.JsonElement Default { get; set; }
    }
}
