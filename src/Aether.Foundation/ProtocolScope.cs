using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Aether.Foundation
{
    /// <summary>
    /// 一帧协议作用域：现在是谁在调、它被授予了哪些权限。
    ///
    /// 存在的理由（docs/09 §9.5 / docs/12 §7.3）：
    /// 能力方法不知道 <c>protocolId</c>，给每个方法加参数侵入太大。
    /// 改成执行链把"当前协议 + 授予集"压进异步上下文，能力方法内部读它。
    /// **公开签名一个字都不用改。**
    /// </summary>
    public sealed class ProtocolScopeFrame
    {
        public ProtocolScopeFrame(string protocolId, IReadOnlyCollection<string> granted)
        {
            ProtocolId = (protocolId ?? string.Empty).Trim();
            Granted = granted;
        }

        public string ProtocolId { get; }

        /// <summary>该协议实际获得的权限集。<c>null</c> 表示宿主没登记（不受管辖）。</summary>
        public IReadOnlyCollection<string> Granted { get; }

        /// <summary>
        /// 是否处于管辖状态：有协议 id 且有授予集。
        /// 没有 scope、或 scope 里 Granted 为 null，一律视为"不受管辖"——
        /// 与 IContext.Permits 的历史语义一致（宿主内部调用、自测、独立工具放行）。
        /// </summary>
        public bool Governed => ProtocolId.Length > 0 && Granted != null;

        public bool Allows(string permission)
        {
            if (string.IsNullOrWhiteSpace(permission)) return true;
            if (!Governed) return true;

            var want = permission.Trim();
            foreach (var g in Granted)
            {
                if (string.IsNullOrWhiteSpace(g)) continue;
                var t = g.Trim();
                if (t == PermissionNames.Wildcard) return true;
                if (string.Equals(t, want, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public override string ToString()
            => Governed ? $"{ProtocolId}[{Granted.Count}]" : (ProtocolId + "(不受管辖)");
    }

    /// <summary>
    /// 当前协议作用域。用 <see cref="AsyncLocal{T}"/> 承载，跨 await 传播、不串线程。
    ///
    /// 用法（只在执行链里写，能力层只读）：
    /// <code>
    /// using (ProtocolScope.Enter(protocolId, granted))
    /// {
    ///     await protocol.ExecuteAsync(...);
    /// }
    /// </code>
    /// </summary>
    public static class ProtocolScope
    {
        private static readonly AsyncLocal<ProtocolScopeFrame> CurrentSlot =
            new AsyncLocal<ProtocolScopeFrame>();

        /// <summary>当前帧。没有正在执行的协议时为 null。</summary>
        public static ProtocolScopeFrame Current => CurrentSlot.Value;

        /// <summary>当前协议 id；不在协议里执行时为空串。</summary>
        public static string CurrentProtocolId => CurrentSlot.Value?.ProtocolId ?? string.Empty;

        /// <summary>当前授予集；不在管辖范围内时为 null。</summary>
        public static IReadOnlyCollection<string> CurrentGranted => CurrentSlot.Value?.Granted;

        /// <summary>是否处于管辖状态。</summary>
        public static bool IsGoverned => CurrentSlot.Value?.Governed == true;

        /// <summary>
        /// 压入一帧，返回可还原的租约。<c>granted</c> 传 null 表示"该协议不受管辖"。
        /// </summary>
        public static IDisposable Enter(string protocolId, IReadOnlyCollection<string> granted)
            => Enter(new ProtocolScopeFrame(protocolId, granted));

        public static IDisposable Enter(ProtocolScopeFrame frame)
        {
            var prior = CurrentSlot.Value;
            CurrentSlot.Value = frame;
            return new Lease(prior);
        }

        /// <summary>把当前帧换成"不受管辖"，用于框架自身的内部调用。</summary>
        public static IDisposable EnterUngoverned() => Enter(new ProtocolScopeFrame(string.Empty, null));

        private sealed class Lease : IDisposable
        {
            private readonly ProtocolScopeFrame _prior;
            private bool _disposed;

            public Lease(ProtocolScopeFrame prior) { _prior = prior; }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                CurrentSlot.Value = _prior;
            }
        }
    }

    /// <summary>
    /// 能力层权限断言。
    ///
    /// 三态判定：
    ///   1. 没有 scope（UI 直调 / 自测 / 独立工具）→ 放行
    ///   2. scope 存在但 Granted 为 null（宿主没登记这个协议）→ 放行
    ///   3. scope 存在且有授予集 → 按集判定
    ///
    /// 拒绝时**必须**说清缺哪一项权限：日志与返回值都带权限词 + 中文说明 + 协议 id。
    /// </summary>
    public static class PermissionGuard
    {
        /// <summary>当前调用是否被允许（静默判定）。</summary>
        public static bool Allows(string permission)
        {
            var frame = ProtocolScope.Current;
            return frame == null || !frame.Governed || frame.Allows(permission);
        }

        /// <summary>拒绝原因；允许时返回 null。</summary>
        public static string DeniedReason(string permission, string operation)
        {
            if (Allows(permission)) return null;

            var frame = ProtocolScope.Current;
            var who = frame == null || frame.ProtocolId.Length == 0 ? "未知协议" : frame.ProtocolId;
            var name = (permission ?? string.Empty).Trim();
            return $"权限不足，已拒绝{operation}：协议 {who} 未获授权 {name}（{PermissionNames.Describe(name)}）";
        }

        /// <summary>
        /// 能力方法入口用的一行断言：允许返回 true；
        /// 拒绝返回 false 并写一条 Warn（内容与返回值同源，不会两处措辞）。
        /// </summary>
        public static bool Allow(string permission, string operation, ILogSink log)
        {
            var reason = DeniedReason(permission, operation);
            if (reason == null) return true;
            try { log?.Warn(reason); } catch { }
            return false;
        }
    }
}
