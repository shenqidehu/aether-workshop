using System;
using System.Collections.Generic;
using Aether.Core.Protocols;

namespace Aether.Sdk
{
    /// <summary>
    /// PlannedAction 的链式构造器。
    ///
    /// 原生协议的 PlanAsync 里最常见的就是一长串对象初始化，
    /// 每加一步要 6 行、容易漏 Owner 或漏 Optional。这里把它压成一条链：
    ///
    /// <code>
    /// yield return Plan.Make("shell.wallpaper", "beautify.wallpaper", Owner)
    ///                    .Desc("更换壁纸")
    ///                    .Arg("path", wallpaperPath)
    ///                    .Risky()
    ///                    .Build();
    /// </code>
    /// </summary>
    public sealed class ActionPlanBuilder
    {
        private readonly PlannedAction _action;

        internal ActionPlanBuilder(PlannedAction action)
        {
            _action = action ?? throw new ArgumentNullException(nameof(action));
        }

        /// <summary>给人看的一句话。日志、界面、诊断报告都会用它。</summary>
        public ActionPlanBuilder Desc(string description)
        {
            _action.Description = description ?? string.Empty;
            return this;
        }

        /// <summary>加一个参数。声明式协议里对应 actions.json 的 args。</summary>
        public ActionPlanBuilder Arg(string key, object value)
        {
            if (string.IsNullOrWhiteSpace(key)) return this;
            _action.Args[key] = value;
            return this;
        }

        /// <summary>条件表达式，写法和 actions.json 的 when 完全一致。</summary>
        public ActionPlanBuilder When(string expr)
        {
            _action.When = string.IsNullOrWhiteSpace(expr) ? null : expr;
            return this;
        }

        /// <summary>失败不中断后续步骤。</summary>
        public ActionPlanBuilder Optional(bool optional = true)
        {
            _action.Optional = optional;
            return this;
        }

        /// <summary>会改动系统：界面上标红并要求二次确认。</summary>
        public ActionPlanBuilder Risky(bool risky = true)
        {
            _action.IsRisky = risky;
            return this;
        }

        public PlannedAction Build() => _action;
    }

    /// <summary>Plan 构造入口。</summary>
    public static class Plan
    {
        /// <summary>
        /// 建一步动作。
        /// protocolId 一定要传 —— 声明式与原生协议都靠它展开 ${cfg.x} 并做权限归属判定；
        /// 传空会让这一步脱离协议上下文，权限闸门会当它不存在。
        /// </summary>
        public static ActionPlanBuilder Make(string type, string id, string protocolId)
        {
            if (string.IsNullOrWhiteSpace(type))
                throw new ArgumentException("动作类型不能为空", nameof(type));

            return new ActionPlanBuilder(new PlannedAction
            {
                Type = type.Trim(),
                Id = string.IsNullOrWhiteSpace(id) ? type.Trim() : id.Trim(),
                Owner = protocolId ?? string.Empty
            });
        }

        /// <summary>id 省略时用 type 充当 id。</summary>
        public static ActionPlanBuilder Make(string type, string protocolId)
            => Make(type, null, protocolId);

        /// <summary>把一组动作一次性做指令名自查，返回不认识的。</summary>
        public static IReadOnlyList<string> UnknownActions(IEnumerable<PlannedAction> actions)
        {
            var types = new List<string>();
            if (actions != null)
            {
                foreach (var a in actions)
                    if (a != null) types.Add(a.Type);
            }
            return SdkInfo.UnknownActions(types);
        }
    }
}
