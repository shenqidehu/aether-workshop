using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Aether.Foundation;

namespace Aether.Core.Config
{
    /// <summary>
    /// 每个协议一份 JSON 配置，存在 data\config\&lt;id&gt;.json。
    /// 配置必须跨重启存活（D 盘），所以绝不写 %LOCALAPPDATA%。
    /// </summary>
    public sealed class ConfigStore
    {
        private readonly Dictionary<string, object> _cache =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private readonly object _lock = new object();

        public string PathFor(string protocolId)
        {
            var safe = Sanitize(protocolId);
            return Path.Combine(AppPaths.Config, safe + ".json");
        }

        public T Get<T>(string protocolId, T fallback = default)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(protocolId, out var cached) && cached is T t) return t;

                var path = PathFor(protocolId);
                var v = Json.LoadFile<T>(path, fallback);
                if (v != null) _cache[protocolId] = v;
                return v;
            }
        }

        public bool Set<T>(string protocolId, T value)
        {
            lock (_lock)
            {
                _cache[protocolId] = value;
                return Json.SaveFile(PathFor(protocolId), value);
            }
        }

        /// <summary>读取原始 JSON（声明式协议用）。</summary>
        public JsonElement GetRaw(string protocolId)
        {
            try
            {
                var path = PathFor(protocolId);
                if (!File.Exists(path)) return default;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.Clone();
            }
            catch { return default; }
        }

        public bool Exists(string protocolId) => File.Exists(PathFor(protocolId));

        public IReadOnlyList<string> ListConfigured()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(AppPaths.Config)) return list;
                foreach (var f in Directory.GetFiles(AppPaths.Config, "*.json"))
                {
                    list.Add(Path.GetFileNameWithoutExtension(f));
                }
            }
            catch { }
            return list;
        }

        private static string Sanitize(string id)
        {
            if (string.IsNullOrEmpty(id)) return "_";
            var chars = id.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                var c = chars[i];
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.'))
                    chars[i] = '_';
            }
            return new string(chars);
        }
    }

    /// <summary>全局设置，存 data\config\app.json。</summary>
    public sealed class AppConfig
    {
        public string Theme { get; set; } = "aether-dark";
        public string Language { get; set; } = "zh-Hans";

        /// <summary>动画总开关。Tier C 时会被强制关闭。</summary>
        public bool EnableAnimations { get; set; } = true;

        /// <summary>演示模式：隐藏危险按钮，防止教室环境误触。</summary>
        public bool DemoMode { get; set; }

        public bool AutoElevate { get; set; } = true;

        /// <summary>资源仓库（默认用本项目仓库）</summary>
        public string ResourceRepo { get; set; } = "shenqidehu/aether-workshop";
        public string ResourceBranch { get; set; } = "main";
        public string ResourcePath { get; set; } = "resources";

        /// <summary>镜像策略：auto | direct | ghfast | ghproxy | custom</summary>
        public string MirrorMode { get; set; } = "auto";
        public string CustomMirror { get; set; } = string.Empty;

        /// <summary>GitHub Token（可选，把 API 配额从 60/h 提到 5000/h）</summary>
        public string GitHubToken { get; set; } = string.Empty;

        public double WindowWidth { get; set; } = 1280;
        public double WindowHeight { get; set; } = 800;
        public bool WindowMaximized { get; set; }

        public string LogLevel { get; set; } = "Info";
    }
}
