using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Aether.Foundation;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 指令表生成器。数据源只有一个：<see cref="ActionRegistry"/>（有哪些指令）+
    /// <see cref="Permissions"/>（要什么权限）+ <see cref="ActionCatalog"/>（分组 / 参数 / 说明）。
    ///
    /// 产出物两处：
    ///   1. <c>modules/README.md</c> 的「内置指令」表（标记之间替换）
    ///   2. 自测的 <c>ActionTable</c> 断言：把文件里的表与这里现生成的逐行比对
    ///
    /// 手工表从此不存在 —— 想改表就改 <see cref="ActionCatalog"/>。
    /// </summary>
    public static class ActionTableGenerator
    {
        /// <summary>README 里标记表段的开始。替换只动这两个标记之间的内容。</summary>
        public const string BeginMarker = "<!-- BEGIN:action-table （由 ActionTableGenerator 生成，不要手改） -->";

        public const string EndMarker = "<!-- END:action-table -->";

        /// <summary>生成 Markdown 表体（不含标记）。行尾统一用 <c>\n</c>，与仓库里的 md 一致。</summary>
        public static string BuildMarkdown(IEnumerable<ActionDescriptor> items = null)
        {
            var list = (items ?? ActionCatalog.All).ToList();
            var sb = new StringBuilder();

            sb.Append("| 指令 | 主要参数 | 权限 | 分组 | 说明 |").Append('\n');
            sb.Append("|---|---|---|---|---|").Append('\n');

            foreach (var d in list)
            {
                var perms = d.RequiredPermissions == null || d.RequiredPermissions.Count == 0
                    ? "—"
                    : string.Join(" ", d.RequiredPermissions.Select(p => "`" + p + "`"));

                sb.Append("| `").Append(d.Type).Append("` | ")
                  .Append(string.IsNullOrWhiteSpace(d.Parameters) ? "—" : d.Parameters).Append(" | ")
                  .Append(perms).Append(" | ")
                  .Append(d.Group).Append(" | ")
                  .Append(string.IsNullOrWhiteSpace(d.Summary) ? "—" : d.Summary).Append(" |")
                  .Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>带标记的整段（可直接粘进 README）。</summary>
        public static string BuildMarked(IEnumerable<ActionDescriptor> items = null)
            => BeginMarker + "\n" + BuildMarkdown(items).TrimEnd('\n') + "\n" + EndMarker;

        /// <summary>从文本里取出标记之间的内容；没有标记返回 null。</summary>
        public static string ExtractMarked(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            var begin = text.IndexOf(BeginMarker, StringComparison.Ordinal);
            if (begin < 0) return null;
            begin += BeginMarker.Length;

            var end = text.IndexOf(EndMarker, begin, StringComparison.Ordinal);
            if (end < 0) return null;

            return text.Substring(begin, end - begin).Trim('\r', '\n', ' ', '\t');
        }

        /// <summary>把标记之间的内容换成现生成的表。返回 false 表示文件里没有标记。</summary>
        public static bool ReplaceInText(string text, out string result, out string error)
        {
            result = text;
            error = null;

            if (string.IsNullOrEmpty(text))
            {
                error = "文本为空";
                return false;
            }

            var begin = text.IndexOf(BeginMarker, StringComparison.Ordinal);
            if (begin < 0)
            {
                error = "缺少开始标记：" + BeginMarker;
                return false;
            }

            var end = text.IndexOf(EndMarker, begin, StringComparison.Ordinal);
            if (end < 0)
            {
                error = "缺少结束标记：" + EndMarker;
                return false;
            }

            end += EndMarker.Length;
            var table = BuildMarkdown().TrimEnd('\n');
            result = text.Substring(0, begin) + BeginMarker + "\n" + table + "\n" + EndMarker +
                     text.Substring(end);
            return true;
        }

        /// <summary>就地替换文件里的表段。编码保持原样（UTF-8 无 BOM）。</summary>
        public static bool TryWriteToFile(string path, out string error)
        {
            error = null;
            try
            {
                if (!File.Exists(path))
                {
                    error = "文件不存在：" + path;
                    return false;
                }

                var text = File.ReadAllText(path, Encoding.UTF8);
                if (!ReplaceInText(text, out var replaced, out error)) return false;

                File.WriteAllText(path, replaced, new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 比对：文件里的表是否与现生成的一致。自测的 <c>ActionTable</c> 断言用它。
        /// 不一致时 <paramref name="error"/> 给出第一处差异所在的行号。
        /// </summary>
        public static bool Check(string path, out string error)
        {
            error = null;
            try
            {
                if (!File.Exists(path))
                {
                    error = "文件不存在：" + path;
                    return false;
                }

                var current = ExtractMarked(File.ReadAllText(path, Encoding.UTF8));
                if (current == null)
                {
                    error = "文件里没有 action-table 标记";
                    return false;
                }

                var expected = BuildMarkdown().Trim('\r', '\n');
                if (string.Equals(current.Trim('\r', '\n'), expected, StringComparison.Ordinal))
                    return true;

                var a = current.Split('\n');
                var b = expected.Split('\n');
                var last = Math.Max(a.Length, b.Length);
                for (int i = 0; i < last; i++)
                {
                    var x = i < a.Length ? a[i].TrimEnd('\r') : "<缺行>";
                    var y = i < b.Length ? b[i].TrimEnd('\r') : "<缺行>";
                    if (string.Equals(x, y, StringComparison.Ordinal)) continue;
                    error = $"第 {i + 1} 行不一致：文件 [{x}] / 生成 [{y}]";
                    return false;
                }

                error = "表内容不一致（原因未知）";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>默认要处理的文件：<c>&lt;工具箱根&gt;\modules\README.md</c>。</summary>
        public static string DefaultReadmePath => Path.Combine(AppPaths.Modules, "README.md");
    }
}
