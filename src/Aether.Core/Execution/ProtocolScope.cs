using System;
using System.Collections.Generic;
using Aether.Foundation;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 协议作用域（Core 侧门面）。
    ///
    /// 真正的状态（<c>AsyncLocal</c> 槽位）在 <see cref="Aether.Foundation.ProtocolScope"/> ——
    /// 因为能力层 <c>Aether.Capabilities</c> 只引用 <c>Aether.Foundation</c>，
    /// 状态必须放在那里，能力方法才读得到同一份。
    ///
    /// 这里只转发，不存任何状态：Core 侧的调用方（ExecutionEngine / ActionRegistry）
    /// 看到的 <see cref="Current"/> 与能力层看到的是同一个对象。
    /// 自测里的 <c>PermScope</c> 断言会显式验证这两个入口同源。
    /// </summary>
    public static class ProtocolScope
    {
        /// <summary>当前帧。没有正在执行的协议时为 null。</summary>
        public static ProtocolScopeFrame Current => Aether.Foundation.ProtocolScope.Current;

        /// <summary>当前协议 id；不在协议里执行时为空串。</summary>
        public static string CurrentProtocolId => Aether.Foundation.ProtocolScope.CurrentProtocolId;

        /// <summary>当前授予集；不在管辖范围内时为 null。</summary>
        public static IReadOnlyCollection<string> CurrentGranted
            => Aether.Foundation.ProtocolScope.CurrentGranted;

        /// <summary>是否处于管辖状态。</summary>
        public static bool IsGoverned => Aether.Foundation.ProtocolScope.IsGoverned;

        /// <summary>压入一帧。<paramref name="granted"/> 传 null 表示该协议不受管辖。</summary>
        public static IDisposable Enter(string protocolId, IReadOnlyCollection<string> granted)
            => Aether.Foundation.ProtocolScope.Enter(protocolId, granted);

        public static IDisposable Enter(ProtocolScopeFrame frame)
            => Aether.Foundation.ProtocolScope.Enter(frame);

        /// <summary>临时压一个"不受管辖"的帧，用于框架自身的内部调用。</summary>
        public static IDisposable EnterUngoverned()
            => Aether.Foundation.ProtocolScope.EnterUngoverned();
    }
}
