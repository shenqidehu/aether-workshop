using System;
using System.Reflection;

namespace Aether.Core
{
    /// <summary>
    /// 宿主契约版本。protocol.json 的 <c>update.minShell</c> / <c>update.actionSet</c>
    /// 拿这里比对（docs/11 §7.2）。
    ///
    /// 为什么不直接读 exe 的程序集版本：Core 与 Shell 同包发布，但开发期
    /// <c>Aether.Shell.csproj</c> 的 &lt;Version&gt; 往往落后于契约（现在还是 0.4.2）。
    /// 直接比会把四个模块全部置灰。所以取「本文件登记的契约版本」与
    /// 「入口程序集版本」的较大者：发版时两者都会升，开发期不会被旧 csproj 拖累。
    /// </summary>
    public static class HostInfo
    {
        /// <summary>
        /// 当前宿主契约版本。等于本次发版目标 v0.6.0；
        /// 每次把模块要求的最低 Shell 提高时，这里要同步升。
        /// </summary>
        public const string ContractVersion = "0.6.0";

        /// <summary>
        /// 本宿主支持的指令集版本。指令集是对外契约，加指令就要升这个版本。
        /// 与 Aether.Sdk.SdkInfo.ActionSetVersion 是同一个值（那边引用这里，避免两处写死）。
        /// </summary>
        public const string ActionSetVersion = "1.1.0";

        private static readonly Lazy<Version> _shellVersion = new Lazy<Version>(ResolveShellVersion);

        /// <summary>当前宿主版本，用于和 update.minShell 比对。</summary>
        public static Version ShellVersion => _shellVersion.Value;

        /// <summary>三段式文本，日志与界面用，如 0.6.0。</summary>
        public static string ShellVersionText => ShellVersion.ToString(3);

        /// <summary>
        /// 模块声明的 minShell 是否高于当前宿主。留空 / 解析不出 / 不高于，一律返回 false
        /// —— 缺失即不校验，这是 docs/11 §7.2 的约定。
        /// </summary>
        public static bool IsShellOlderThan(string minShell)
        {
            var req = ParseVersion(minShell);
            return req != null && ShellVersion < req;
        }

        /// <summary>
        /// 模块声明的 actionSet 是否高于当前宿主。只用于告警，不参与置灰。
        /// </summary>
        public static bool IsActionSetOlderThan(string required)
        {
            var req = ParseVersion(required);
            return req != null && ParseVersion(ActionSetVersion) < req;
        }

        /// <summary>"0.6" / "6.1" 这类两段式补成三段，Version.TryParse 才认。</summary>
        public static Version ParseVersion(string v)
        {
            var s = (v ?? string.Empty).Trim();
            if (s.Length == 0) return null;

            var parts = s.Split('.');
            if (parts.Length == 1) s = s + ".0.0";
            else if (parts.Length == 2) s = s + ".0";

            return Version.TryParse(s, out var parsed) ? parsed : null;
        }

        private static Version ResolveShellVersion()
        {
            var best = ParseVersion(ContractVersion) ?? new Version(0, 0, 0);

            // 已发布的 exe 版本可能比契约常量新（例如 0.6.1 修 bug 时不改契约），取较大者。
            // 上限判一下 Major：开发期用 pwsh / SelfTest 宿主跑时入口程序集可能是
            // 7.x / 8.x，那种版本号跟本产品无关，取进来会把 minShell 判定弄歪。
            try
            {
                var entryVersion = Assembly.GetEntryAssembly()?.GetName().Version;
                if (entryVersion != null && entryVersion.Major <= 1 && entryVersion > best)
                {
                    best = entryVersion;
                }
            }
            catch
            {
                // 无入口程序集（自测宿主 / 设计器）时就用契约常量，不影响判定
            }

            return best;
        }
    }
}
