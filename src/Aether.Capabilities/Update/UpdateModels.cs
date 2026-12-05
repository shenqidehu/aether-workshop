using System;
using System.Collections.Generic;
using Aether.Foundation;

namespace Aether.Capabilities.Update
{
    /// <summary>
    /// 仓库根的 updates.json（docs/11 §6.4）。发版时由 tools/publish.ps1 写入实际
    /// sha256 / size / 版本；协议条目与本体条目共用同一份清单。
    /// </summary>
    public sealed class UpdateManifest
    {
        public int Schema { get; set; } = 1;

        /// <summary>工具箱本体。缺失表示清单里没有本体更新信息。</summary>
        public ShellUpdateEntry Shell { get; set; }

        /// <summary>协议包列表。没列出的协议视为「不参与更新」。</summary>
        public List<ProtocolUpdateEntry> Protocols { get; set; } = new List<ProtocolUpdateEntry>();

        public static UpdateManifest Parse(string json) => Json.Deserialize<UpdateManifest>(json);
    }

    /// <summary>updates.json 的 shell 段。</summary>
    public sealed class ShellUpdateEntry
    {
        public string Latest { get; set; }
        public string MinOs { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>updates.json 的 protocols[] 元素。</summary>
    public sealed class ProtocolUpdateEntry
    {
        public string Id { get; set; }
        public string Latest { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
    }

    /// <summary>某个协议的比对结果。</summary>
    public sealed class ProtocolUpdateStatus
    {
        public string Id { get; set; }
        public string Current { get; set; }
        public string Latest { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public bool HasUpdate { get; set; }

        /// <summary>一句话说明，直接可以显示在协议卡片上。</summary>
        public string Summary => HasUpdate
            ? $"{Current} → {Latest}"
            : (string.IsNullOrWhiteSpace(Current) ? $"未安装（最新 {Latest}）" : $"已是最新 {Current}");

        public override string ToString() => $"{Id}: {Summary}";
    }

    /// <summary>一次版本比对的总结果。</summary>
    public sealed class UpdateCheckResult
    {
        public bool Ok { get; set; } = true;
        public string Message { get; set; } = string.Empty;

        /// <summary>当前本体版本（十进制三段）。</summary>
        public string CurrentShell { get; set; } = string.Empty;

        public string LatestShell { get; set; } = string.Empty;
        public bool HasShellUpdate { get; set; }

        /// <summary>已过 minOs 校验、可直接下载的本体包信息。</summary>
        public ShellUpdateEntry ShellPackage { get; set; }

        public List<ProtocolUpdateStatus> Protocols { get; set; } = new List<ProtocolUpdateStatus>();

        /// <summary>有更新的协议，界面只关心这一批。</summary>
        public List<ProtocolUpdateStatus> UpdatableProtocols
        {
            get
            {
                var list = new List<ProtocolUpdateStatus>();
                foreach (var p in Protocols)
                {
                    if (p != null && p.HasUpdate) list.Add(p);
                }
                return list;
            }
        }

        public bool HasAnyUpdate => HasShellUpdate || UpdatableProtocols.Count > 0;
    }

    /// <summary>包校验结果。sha256 与 size 任一不符即 Ok=false。</summary>
    public sealed class VerifyResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
        public string ActualSha256 { get; set; }
        public long ActualSize { get; set; }
        public string ExpectedSha256 { get; set; }
        public long ExpectedSize { get; set; }

        public override string ToString() => (Ok ? "OK " : "NG ") + Message;
    }

    /// <summary>
    /// 版本串比较。协议与本体都用两段 / 三段混写的版本号（6.1、0.6、0.6.0），
    /// 直接交给 Version.Parse 会抛异常，所以先补成三段。
    /// </summary>
    public static class UpdateVersions
    {
        /// <summary>把 "0.6" / "6.1" 补成 "0.6.0" / "6.1.0"；非法返回 null。</summary>
        public static Version Parse(string v)
        {
            var s = (v ?? string.Empty).Trim();
            if (s.Length == 0) return null;

            // 去掉可能带的 v 前缀与预发布后缀（0.6.0-beta.1 → 0.6.0）
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash > 0) s = s.Substring(0, dash);

            var parts = s.Split('.');
            if (parts.Length == 1) s += ".0.0";
            else if (parts.Length == 2) s += ".0";

            return Version.TryParse(s, out var parsed) ? parsed : null;
        }

        /// <summary>candidate 是否比 current 新。任一侧解析失败都返回 false（不提示更新）。</summary>
        public static bool IsNewer(string candidate, string current)
        {
            var c = Parse(candidate);
            var b = Parse(current);
            if (c == null || b == null) return false;
            return c > b;
        }

        /// <summary>比较结果：1 更新，0 相同，-1 更旧，null 无法比较。</summary>
        public static int? Compare(string a, string b)
        {
            var va = Parse(a);
            var vb = Parse(b);
            if (va == null || vb == null) return null;
            if (va > vb) return 1;
            if (va < vb) return -1;
            return 0;
        }
    }
}
