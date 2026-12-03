using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Aether.Foundation;

namespace Aether.Capabilities.Http
{
    /// <summary>
    /// 镜像解析。
    ///
    /// 2026-12 实测能用的只剩 ghfast.top（主）+ ghproxy.net / gh-proxy.com（备）+ codeload 直连。
    /// kkgithub / bgithub / gitmirror / ghp.ci 全部已死，代码里不出现。
    /// 名单做成配置，因为这类域名腐烂很快。见 docs §8.5。
    /// </summary>
    public sealed class MirrorService
    {
        public const string ModeAuto = "auto";
        public const string ModeDirect = "direct";

        private readonly ILogSink _log;

        /// <summary>前缀型镜像：把原始 URL 拼在后面。</summary>
        private static readonly string[] PrefixMirrors =
        {
            "https://ghfast.top/",
            "https://ghproxy.net/",
            "https://gh-proxy.com/"
        };

        /// <summary>jsDelivr：只支持 raw 文件，单文件硬限 20 MB，不支持 release。</summary>
        private const string JsDelivrPrefix = "https://cdn.jsdelivr.net/gh/";

        /// <summary>探测结果缓存：域名 -> (可用, 到期时间)</summary>
        private readonly Dictionary<string, (bool ok, DateTime expire)> _probeCache
            = new Dictionary<string, (bool, DateTime)>(StringComparer.OrdinalIgnoreCase);

        private readonly object _lock = new object();

        public MirrorService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        public IReadOnlyList<string> Mirrors => PrefixMirrors;

        // ---------------------------------------------------------------- 解析

        /// <summary>按策略给出候选 URL 列表（按优先级排序）。</summary>
        public List<string> ResolveCandidates(string url, string mode = ModeAuto)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(url)) return list;

            if (string.Equals(mode, ModeDirect, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(url);
                return list;
            }

            // 非 GitHub 域名不加镜像
            if (!IsGitHubUrl(url))
            {
                list.Add(url);
                return list;
            }

            // 自定义前缀
            if (!string.IsNullOrWhiteSpace(mode) &&
                mode.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(Combine(mode, url));
                list.Add(url);
                return list;
            }

            // 直连优先（能通就不用镜像，省一跳）
            list.Add(url);
            foreach (var m in PrefixMirrors)
            {
                list.Add(Combine(m, url));
            }
            return list;
        }

        /// <summary>jsDelivr 转换（只对 raw 文件有效，且 < 20 MB）。</summary>
        public string ToJsDelivr(string rawUrl)
        {
            // https://raw.githubusercontent.com/{o}/{r}/{branch}/{path}
            const string marker = "raw.githubusercontent.com/";
            int i = rawUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;

            var rest = rawUrl.Substring(i + marker.Length);
            var parts = rest.Split(new[] { '/' }, 4);
            if (parts.Length < 4) return null;

            return $"{JsDelivrPrefix}{parts[0]}/{parts[1]}@{parts[2]}/{parts[3]}";
        }

        /// <summary>把 raw.githubusercontent.com 的 URL 转成 codeload 整仓下载地址（仅当需要整仓时）。</summary>
        public static string ToCodeloadZip(string owner, string repo, string branch)
            => $"https://codeload.github.com/{owner}/{repo}/zip/refs/heads/{branch}";

        private static bool IsGitHubUrl(string url)
        {
            return url.IndexOf("github.com", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("githubusercontent.com", StringComparison.OrdinalIgnoreCase) >= 0
                || url.IndexOf("codeload.github.com", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string Combine(string prefix, string url)
        {
            if (!prefix.EndsWith("/")) prefix += "/";
            return prefix + url;
        }

        // ---------------------------------------------------------------- 探测

        /// <summary>记忆某域名在 24 小时内是否可用，避免每次下载都重新试错。</summary>
        public bool IsKnownBad(string url)
        {
            var host = HostOf(url);
            if (host == null) return false;
            lock (_lock)
            {
                if (_probeCache.TryGetValue(host, out var v))
                {
                    if (DateTime.Now < v.expire) return !v.ok;
                }
            }
            return false;
        }

        public void Remember(string url, bool ok)
        {
            var host = HostOf(url);
            if (host == null) return;

            bool changed;
            lock (_lock)
            {
                changed = !_probeCache.TryGetValue(host, out var old) || old.ok != ok;
                _probeCache[host] = (ok, DateTime.Now.AddHours(24));
            }

            // 只在状态翻转时记一条，否则每下载一个文件都刷屏
            if (changed)
            {
                _log.Info($"镜像探测结果：{host} {(ok ? "可用" : "不可用")}（记忆 24h）");
            }
        }

        private static string HostOf(string url)
        {
            try { return new Uri(url).Host; } catch { return null; }
        }
    }
}
