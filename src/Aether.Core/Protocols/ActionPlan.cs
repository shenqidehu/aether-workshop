using System;
using System.Collections.Generic;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>
    /// 声明式协议的动作序列（actions.json）模型。
    ///
    /// 与 PlannedAction 的关系：ActionSpec 是磁盘上的静态描述，
    /// DeclarativeProtocol 在 PlanAsync 阶段把它转成 PlannedAction 交给执行引擎。
    /// </summary>
    public sealed class ActionPlanFile
    {
        /// <summary>结构版本。将来指令语义变化时用来做兼容判断。</summary>
        public int Version { get; set; } = 1;

        public List<ActionSpec> Actions { get; set; } = new List<ActionSpec>();
    }

    public sealed class ActionSpec
    {
        /// <summary>步骤 id，日志里用。留空则自动编号。</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>指令名，必须是 ActionRegistry 认识的（如 fs.copy / reg.set）。</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>给人看的一句话。别名 description 也接受。</summary>
        public string Desc { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public Dictionary<string, object> Args { get; set; }
            = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>条件表达式，空表示总是执行。见 ExprEval。</summary>
        public string When { get; set; } = string.Empty;

        /// <summary>失败是否中断整个计划。默认中断。</summary>
        public bool Optional { get; set; }

        /// <summary>会改系统的动作，UI 标红。</summary>
        public bool Risky { get; set; }

        public string DisplayText =>
            !string.IsNullOrWhiteSpace(Desc) ? Desc
            : !string.IsNullOrWhiteSpace(Description) ? Description
            : Type;
    }

    /// <summary>声明式协议的加载与语法检查。</summary>
    public static class ActionPlanLoader
    {
        /// <summary>
        /// 读 actions.json。解析失败返回 null 并给出原因。
        /// 不抛异常：模块写坏了只应该在导航栏标红，不能拖垮主程序。
        /// </summary>
        public static ActionPlanFile Load(string path, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
                {
                    error = "找不到动作文件：" + path;
                    return null;
                }

                var plan = Json.LoadFile<ActionPlanFile>(path, null);
                if (plan == null)
                {
                    error = "actions.json 解析为空或格式错误";
                    return null;
                }

                if (plan.Actions == null || plan.Actions.Count == 0)
                {
                    error = "actions.json 里没有动作";
                    return null;
                }

                for (int i = 0; i < plan.Actions.Count; i++)
                {
                    var s = plan.Actions[i];
                    if (s == null) { error = $"第 {i + 1} 个动作为空"; return null; }
                    if (string.IsNullOrWhiteSpace(s.Type))
                    {
                        error = $"第 {i + 1} 个动作缺少 type";
                        return null;
                    }
                    if (string.IsNullOrWhiteSpace(s.Id)) s.Id = "step-" + (i + 1);
                    if (s.Args == null)
                        s.Args = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                }

                return plan;
            }
            catch (Exception ex)
            {
                error = "actions.json 解析失败：" + ex.Message;
                return null;
            }
        }
    }
}
