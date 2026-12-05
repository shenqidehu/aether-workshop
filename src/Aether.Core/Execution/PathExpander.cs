using System;
using System.IO;
using System.Text.Json;
using Aether.Core.Config;
using Aether.Core.Protocols;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 在 PathResolver 的基础上，补声明式轨道需要的三个变量族：
    ///   ${FONTS}      系统字体目录
    ///   ${cfg.a.b}    当前协议的配置值（读 data\config\&lt;id&gt;.json，支持点路径）
    ///   ${repo.raw}   资源仓库 raw 根地址；${repo.file} 同源，用于拼素材 URL
    ///
    /// 先展开这三类，再把剩下的 ${...} 交给 ctx.Paths（那里有 TOOLBOX/DATA/CACHE 等）。
    /// 顺序不能反：ctx.Paths 遇到不认识的变量会原样保留，先跑它不会报错但也不会处理 cfg。
    /// </summary>
    public static class PathExpander
    {
        public static string Expand(string raw, IContext ctx, string protocolId = null)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            if (raw.IndexOf("${", StringComparison.Ordinal) < 0) return raw;

            var s = raw;

            // ---- ${FONTS} ----
            if (s.IndexOf("${FONTS}", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var fonts = Path.Combine(
                    Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows", "Fonts");
                s = Replace(s, "FONTS", fonts);
            }

            // ---- ${repo.raw} / ${repo.file} ----
            if (s.IndexOf("${repo.", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var rawBase = ResolveRepoRaw(ctx);
                s = Replace(s, "repo.raw", rawBase);
                s = Replace(s, "repo.file", rawBase);
            }

            // ---- ${cfg.xxx} ----
            if (s.IndexOf("${cfg.", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                s = ExpandConfig(s, ctx, protocolId);
            }

            // ---- 其余交给 PathResolver ----
            return ctx.Paths.Expand(s);
        }

        public static string ExpandFull(string raw, IContext ctx, string protocolId = null)
        {
            var p = Expand(raw, ctx, protocolId);
            if (string.IsNullOrEmpty(p)) return p;
            if (p.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return p;  // URL 不能过 GetFullPath
            try { return Path.GetFullPath(p); }
            catch { return p; }
        }

        /// <summary>从 args 里取字符串参数并展开。键不存在返回 null。</summary>
        public static string Arg(IContext ctx, string protocolId,
                                 System.Collections.Generic.IDictionary<string, object> args,
                                 string key, string fallback = null)
        {
            if (args == null) return fallback;
            if (!args.TryGetValue(key, out var v) || v == null) return fallback;
            var s = v as string ?? v.ToString();
            return s == null ? fallback : Expand(s, ctx, protocolId);
        }

        /// <summary>取布尔参数。</summary>
        public static bool Bool(System.Collections.Generic.IDictionary<string, object> args,
                                string key, bool fallback = false)
        {
            if (args == null || !args.TryGetValue(key, out var v) || v == null) return fallback;
            if (v is bool b) return b;
            if (v is JsonElement je)
            {
                if (je.ValueKind == JsonValueKind.True) return true;
                if (je.ValueKind == JsonValueKind.False) return false;
                if (je.ValueKind == JsonValueKind.String &&
                    bool.TryParse(je.GetString(), out var jb)) return jb;
                return fallback;
            }
            var s = v.ToString();
            return bool.TryParse(s, out var r) ? r : fallback;
        }

        /// <summary>取整数参数。</summary>
        public static int Int(System.Collections.Generic.IDictionary<string, object> args,
                              string key, int fallback = 0)
        {
            if (args == null || !args.TryGetValue(key, out var v) || v == null) return fallback;
            switch (v)
            {
                case int i: return i;
                case long l: return (int)l;
                case double d: return (int)d;
                case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji):
                    return ji;
                default:
                    return int.TryParse(v.ToString(), out var r) ? r : fallback;
            }
        }

        /// <summary>取字符串列表参数（数组）。</summary>
        public static System.Collections.Generic.List<string> List(IContext ctx, string protocolId,
                              System.Collections.Generic.IDictionary<string, object> args, string key)
        {
            var outList = new System.Collections.Generic.List<string>();
            if (args == null || !args.TryGetValue(key, out var v) || v == null) return outList;

            if (v is JsonElement je && je.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in je.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.String)
                        outList.Add(Expand(e.GetString(), ctx, protocolId));
                }
                return outList;
            }

            if (v is System.Collections.IEnumerable en && !(v is string))
            {
                foreach (var o in en)
                {
                    if (o == null) continue;
                    outList.Add(Expand(o.ToString(), ctx, protocolId));
                }
                return outList;
            }

            // 逗号分隔也接受，写 JSON 时省事
            foreach (var part in (v.ToString() ?? string.Empty).Split(','))
            {
                var t = part.Trim();
                if (t.Length > 0) outList.Add(Expand(t, ctx, protocolId));
            }
            return outList;
        }

        // ---------------------------------------------------------------- 内部

        private static string ResolveRepoRaw(IContext ctx)
        {
            try
            {
                var cfg = ctx.Config?.Get<AppConfig>("app") ?? new AppConfig();
                var repo = string.IsNullOrWhiteSpace(cfg.ResourceRepo)
                    ? "shenqidehu/aether-workshop" : cfg.ResourceRepo.Trim();
                var branch = string.IsNullOrWhiteSpace(cfg.ResourceBranch) ? "main" : cfg.ResourceBranch.Trim();
                return $"https://raw.githubusercontent.com/{repo}/{branch}";
            }
            catch
            {
                return "https://raw.githubusercontent.com/shenqidehu/aether-workshop/main";
            }
        }

        private static string ExpandConfig(string s, IContext ctx, string protocolId)
        {
            if (string.IsNullOrWhiteSpace(protocolId)) return s;

            JsonElement root;
            try { root = ctx.Config.GetRaw(protocolId); }
            catch { return s; }
            if (root.ValueKind != JsonValueKind.Object) return s;

            int guard = 0;
            while (guard++ < 32)
            {
                int start = s.IndexOf("${cfg.", StringComparison.OrdinalIgnoreCase);
                if (start < 0) break;
                int end = s.IndexOf('}', start + 2);
                if (end < 0) break;

                var path = s.Substring(start + 6, end - start - 6).Trim();
                var value = ReadJsonPath(root, path);
                s = s.Substring(0, start) + value + s.Substring(end + 1);
            }
            return s;
        }

        /// <summary>按 a.b.c 取值，数字段按数组下标处理。</summary>
        private static string ReadJsonPath(JsonElement root, string path)
        {
            var cur = root;
            foreach (var seg in path.Split('.'))
            {
                if (seg.Length == 0) continue;

                if (cur.ValueKind == JsonValueKind.Array)
                {
                    if (!int.TryParse(seg, out var idx)) return string.Empty;
                    if (idx < 0 || idx >= cur.GetArrayLength()) return string.Empty;
                    cur = cur[idx];
                    continue;
                }

                if (cur.ValueKind != JsonValueKind.Object) return string.Empty;
                if (!cur.TryGetProperty(seg, out var next)) return string.Empty;
                cur = next;
            }

            switch (cur.ValueKind)
            {
                case JsonValueKind.String: return cur.GetString() ?? string.Empty;
                case JsonValueKind.Number: return cur.GetRawText();
                case JsonValueKind.True:   return "true";
                case JsonValueKind.False:  return "false";
                case JsonValueKind.Null:   return string.Empty;
                default: return cur.GetRawText();
            }
        }

        private static string Replace(string s, string name, string value)
        {
            return s.Replace("${" + name + "}", value ?? string.Empty,
                             StringComparison.OrdinalIgnoreCase);
        }
    }
}
