using System;
using System.Collections.Generic;
using System.Linq;
using Aether.Core.Execution;

namespace Aether.Sdk
{
    /// <summary>
    /// SDK 自身的版本与契约信息。
    ///
    /// 存在的理由：模块作者最容易犯的错是"指令名打错"——
    /// `shell.wallpaper` 写成 `shell.setWallpaper`，加载期能过（声明式会检查），
    /// 但 native 协议在 Plan 里塞进去就只有到执行期才炸。
    /// 有了这张表，协议可以在 Validate 阶段自查。
    /// </summary>
    public static class SdkInfo
    {
        /// <summary>SDK 版本，与 <c>Aether.Sdk.csproj</c> 的 Version 保持一致。</summary>
        public const string Version = "0.5.0";

        /// <summary>
        /// 本 SDK 对应的指令集版本。指令集是对外契约，加指令就要升这个版本。
        /// 值与宿主的 Aether.Core.HostInfo.ActionSetVersion 同源 —— protocol.json 的
        /// update.actionSet 就是拿宿主那个值比对的，两处各写一份迟早会不一致。
        /// </summary>
        public const string ActionSetVersion = Aether.Core.HostInfo.ActionSetVersion;

        private static readonly Lazy<IReadOnlyList<string>> _actionTypes =
            new Lazy<IReadOnlyList<string>>(() =>
                ActionRegistry.CreateDefault().Types.OrderBy(t => t, StringComparer.Ordinal).ToList());

        /// <summary>当前宿主支持的全部指令名（从真实的注册表读，不是抄文档）。</summary>
        public static IReadOnlyList<string> ActionTypes => _actionTypes.Value;

        /// <summary>指令是否受支持。</summary>
        public static bool SupportsAction(string type)
            => !string.IsNullOrWhiteSpace(type) &&
               _actionTypes.Value.Contains(type.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 自查一组动作类型名，返回不认识的。空列表表示全部合法。
        /// Validate 阶段调一次，把"打错字"变成加载期错误而不是运行期事故。
        /// </summary>
        public static IReadOnlyList<string> UnknownActions(IEnumerable<string> types)
        {
            var set = new HashSet<string>(ActionTypes, StringComparer.OrdinalIgnoreCase);
            return (types ?? Enumerable.Empty<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t) && !set.Contains(t.Trim()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>某条指令需要的权限（给自己做预检用）。</summary>
        public static IReadOnlyList<string> PermissionsFor(string actionType)
            => Permissions.RequiredFor(actionType);

        /// <summary>把一组权限翻成人话，直接可以塞进 ValidateResult 或日志。</summary>
        public static string DescribePermissions(IEnumerable<string> permissions)
            => Permissions.Summarize(permissions);

        /// <summary>运行环境摘要，一行。</summary>
        public static string EnvironmentLine =>
            $"SDK {Version} · 指令集 {ActionSetVersion}（{_actionTypes.Value.Count} 条） · " +
            $"CLR {Environment.Version} · OS {Environment.OSVersion.VersionString}";
    }
}
