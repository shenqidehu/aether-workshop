using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Aether.Core.Config
{
    /// <summary>
    /// 一次校验的完整结果。SchemaOk / DataOk 是两个独立维度：
    ///   · SchemaOk=false → schema 自身写坏了，这时候去校验数据没有意义（会一连串误报）
    ///   · SchemaOk=true, DataOk=false → schema 没问题，是配置里的值有问题
    /// </summary>
    public sealed class SchemaCheckResult
    {
        public bool SchemaOk { get; set; }
        public bool DataOk { get; set; } = true;

        public List<SchemaIssue> Issues { get; } = new List<SchemaIssue>();

        public bool Ok => SchemaOk && DataOk;

        public List<string> SchemaErrors => Issues
            .Where(i => i.Kind == SchemaIssueKind.SchemaInvalid)
            .Select(i => i.Describe()).ToList();

        public List<string> DataErrors => Issues
            .Where(i => i.Kind == SchemaIssueKind.DataInvalid)
            .Select(i => i.Describe()).ToList();

        public string Summary
        {
            get
            {
                if (Ok) return "schema 与数据均通过";
                if (!SchemaOk) return $"schema 本身非法 {SchemaErrors.Count} 处";
                return $"数据不符合 schema {DataErrors.Count} 处";
            }
        }
    }

    /// <summary>
    /// 手写的 JSON Schema 子集校验器（不引第三方库）。
    /// 支持：type / properties / required / enum / default / minimum / maximum / title / description / items。
    /// 不支持的关键字一律忽略 —— 宁可少校验一个约束，也不要因为不认识 $ref 就把整份配置判死。
    /// </summary>
    public static class SchemaValidator
    {
        // ================================================================ 总入口

        /// <summary>先自检 schema，schema 合法才校数据。</summary>
        public static SchemaCheckResult Check(ConfigSchema schema, JsonElement data)
        {
            var result = new SchemaCheckResult();

            if (schema?.Root == null)
            {
                result.SchemaOk = false;
                result.Issues.Add(SchemaIssue.Schema("config.schema",
                    "schema 未声明或解析为空", "object", "(空)"));
                return result;
            }

            ValidateSchema(schema.Root, result.Issues);
            result.SchemaOk = !result.Issues.Any(i => i.Kind == SchemaIssueKind.SchemaInvalid);

            if (result.SchemaOk)
            {
                result.Issues.AddRange(ValidateData(schema.Root, data));
                result.DataOk = !result.Issues.Any(i => i.Kind == SchemaIssueKind.DataInvalid);
            }

            return result;
        }

        // ================================================================ schema 自检

        /// <summary>schema 本身是否合法。报错路径指向 schema 文档内的位置。</summary>
        public static void ValidateSchema(ConfigField field, List<SchemaIssue> issues)
        {
            if (field == null || issues == null) return;

            var path = field.SchemaPath;

            // ---- type ----
            // 拼错的 type（"int"）在解析期已经报过一次，这里不再补一条"缺失" —— 
            // 同一个错报两遍只会让作者以为自己写了两处。
            if (field.Type == ConfigFieldType.Unknown && string.IsNullOrWhiteSpace(field.RawType))
            {
                issues.Add(SchemaIssue.Schema(path,
                    "type 缺失；每个字段都要显式声明类型（有 properties 时按 object 推断）",
                    ConfigFieldTypes.Names, "(未写)"));
            }

            // ---- enum ----
            if (field.Enum.Count > 0)
            {
                for (int i = 0; i < field.Enum.Count; i++)
                {
                    var item = field.Enum[i];
                    if (field.Type != ConfigFieldType.Unknown && !KindMatchesType(field.Type, item))
                    {
                        issues.Add(SchemaIssue.Schema($"{path}.enum[{i}]",
                            $"enum 取值与 type 冲突：期望 {ConfigFieldTypes.Name(field.Type)}",
                            ConfigFieldTypes.Name(field.Type), DescribeValue(item)));
                    }
                }
            }

            // ---- minimum / maximum ----
            if (field.Minimum.HasValue || field.Maximum.HasValue)
            {
                if (!field.IsNumeric)
                {
                    issues.Add(SchemaIssue.Schema(path,
                        "minimum / maximum 只能用于 number 或 integer",
                        "number / integer", ConfigFieldTypes.Name(field.Type)));
                }
                else if (field.Minimum.HasValue && field.Maximum.HasValue &&
                         field.Minimum.Value > field.Maximum.Value)
                {
                    issues.Add(SchemaIssue.Schema(path,
                        "minimum 大于 maximum，任何值都不可能通过",
                        $"minimum ≤ maximum",
                        $"{Num(field.Minimum.Value)} > {Num(field.Maximum.Value)}"));
                }
            }

            // ---- required ----
            if (field.Required.Count > 0)
            {
                if (field.Type != ConfigFieldType.Object)
                {
                    issues.Add(SchemaIssue.Schema(path,
                        "required 只能用于 object", "object", ConfigFieldTypes.Name(field.Type)));
                }
                else
                {
                    for (int i = 0; i < field.Required.Count; i++)
                    {
                        var name = field.Required[i];
                        if (field.Find(name) != null) continue;

                        var known = field.Properties.Count == 0
                            ? "(没有 properties)"
                            : "已有属性：" + string.Join("、", field.Properties.Select(p => p.Name));

                        issues.Add(SchemaIssue.Schema($"{path}.required[{i}]",
                            $"指向不存在的属性 \"{name}\"，{known}",
                            "properties 里存在的字段名", "\"" + name + "\""));
                    }
                }
            }

            // ---- properties / items 的适用范围 ----
            if (field.Properties.Count > 0 && field.Type != ConfigFieldType.Object)
            {
                issues.Add(SchemaIssue.Schema(path,
                    "properties 只能用于 object", "object", ConfigFieldTypes.Name(field.Type)));
            }

            if (field.Items != null && field.Type != ConfigFieldType.Array)
            {
                issues.Add(SchemaIssue.Schema(path,
                    "items 只能用于 array", "array", ConfigFieldTypes.Name(field.Type)));
            }

            // ---- default ----
            if (field.Default.HasValue && field.Type != ConfigFieldType.Unknown &&
                !KindMatchesType(field.Type, field.Default.Value))
            {
                issues.Add(SchemaIssue.Schema(path,
                    $"default 与 type 冲突：期望 {ConfigFieldTypes.Name(field.Type)}",
                    ConfigFieldTypes.Name(field.Type), DescribeValue(field.Default.Value)));
            }

            // ---- 递归 ----
            foreach (var child in field.Properties) ValidateSchema(child, issues);
            if (field.Items != null) ValidateSchema(field.Items, issues);
        }

        // ================================================================ 数据校验

        /// <summary>数据是否符合 schema。报错路径指向配置文件内的位置。</summary>
        public static List<SchemaIssue> ValidateData(ConfigField root, JsonElement data)
        {
            var issues = new List<SchemaIssue>();
            if (root == null) return issues;

            ValidateDataNode(root, data, root.DataPath, issues);
            return issues;
        }

        private static void ValidateDataNode(ConfigField field, JsonElement data,
                                             string path, List<SchemaIssue> issues)
        {
            if (field == null) return;

            // 缺失的字段交给父级的 required 报，这里不重复刷屏
            if (data.ValueKind == JsonValueKind.Undefined) return;

            // null 视为"没写"，与缺失同义
            if (data.ValueKind == JsonValueKind.Null) return;

            if (field.Type != ConfigFieldType.Unknown && !KindMatchesType(field.Type, data))
            {
                issues.Add(SchemaIssue.Data(path,
                    $"类型不符：期望 {ConfigFieldTypes.Name(field.Type)}，实际 {DescribeValue(data)}",
                    ConfigFieldTypes.Name(field.Type), DescribeValue(data)));
                return;   // 类型都不对，再往下钻只会产生噪音
            }

            // ---- enum ----
            if (field.Enum.Count > 0 && !field.Enum.Any(e => JsonEquals(e, data)))
            {
                issues.Add(SchemaIssue.Data(path,
                    $"取值不在枚举内：期望 {EnumList(field)} 之一，实际 {DescribeValue(data)}",
                    EnumList(field), DescribeValue(data)));
            }

            // ---- 数值范围 ----
            if (field.IsNumeric && data.ValueKind == JsonValueKind.Number)
            {
                var v = data.GetDouble();
                var range = RangeText(field);

                if (field.Minimum.HasValue && v < field.Minimum.Value)
                {
                    issues.Add(SchemaIssue.Data(path,
                        $"数值过小：期望 {range}，实际 {Num(v)}", range, Num(v)));
                }

                if (field.Maximum.HasValue && v > field.Maximum.Value)
                {
                    issues.Add(SchemaIssue.Data(path,
                        $"数值过大：期望 {range}，实际 {Num(v)}", range, Num(v)));
                }
            }

            // ---- object ----
            if (field.Type == ConfigFieldType.Object && data.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in field.Required)
                {
                    if (data.TryGetProperty(name, out var probe) &&
                        probe.ValueKind != JsonValueKind.Null) continue;

                    var child = field.Find(name);
                    var expect = child == null
                        ? "存在"
                        : $"{ConfigFieldTypes.Name(child.Type)}";

                    issues.Add(SchemaIssue.Data(
                        string.IsNullOrEmpty(path) || path == "(root)" ? name : path + "." + name,
                        $"缺必填字段：期望 {expect}", expect, "(缺失)"));
                }

                foreach (var child in field.Properties)
                {
                    if (!data.TryGetProperty(child.Name, out var sub)) continue;
                    ValidateDataNode(child, sub, child.DataPath, issues);
                }
            }

            // ---- array ----
            if (field.Type == ConfigFieldType.Array && data.ValueKind == JsonValueKind.Array && field.Items != null)
            {
                int i = 0;
                foreach (var item in data.EnumerateArray())
                {
                    var itemPath = (string.IsNullOrEmpty(path) ? "" : path) + "[" + i + "]";
                    ValidateDataNode(field.Items, item, itemPath, issues);
                    i++;
                }
            }
        }

        // ================================================================ 类型判定

        private static bool KindMatchesType(ConfigFieldType type, JsonElement value)
        {
            switch (type)
            {
                case ConfigFieldType.String:  return value.ValueKind == JsonValueKind.String;
                case ConfigFieldType.Boolean: return value.ValueKind == JsonValueKind.True ||
                                                     value.ValueKind == JsonValueKind.False;
                case ConfigFieldType.Object:  return value.ValueKind == JsonValueKind.Object;
                case ConfigFieldType.Array:   return value.ValueKind == JsonValueKind.Array;
                case ConfigFieldType.Number:  return value.ValueKind == JsonValueKind.Number;
                case ConfigFieldType.Integer:
                    if (value.ValueKind != JsonValueKind.Number) return false;
                    if (value.TryGetInt64(out _)) return true;
                    return Math.Abs(value.GetDouble() % 1) < double.Epsilon;
                default: return true;   // Unknown：不约束
            }
        }

        private static bool JsonEquals(JsonElement a, JsonElement b)
        {
            if (a.ValueKind != b.ValueKind) return false;
            switch (a.ValueKind)
            {
                case JsonValueKind.String:
                    return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);
                case JsonValueKind.Number:
                    return Math.Abs(a.GetDouble() - b.GetDouble()) < double.Epsilon;
                case JsonValueKind.True:
                case JsonValueKind.False:
                case JsonValueKind.Null:
                    return true;
                default:
                    return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
            }
        }

        // ================================================================ 文案

        private static string DescribeValue(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String:
                {
                    var s = e.GetString() ?? string.Empty;
                    return "\"" + (s.Length <= 40 ? s : s.Substring(0, 40) + "…") + "\"";
                }
                case JsonValueKind.Number: return e.GetRawText();
                case JsonValueKind.True:   return "true";
                case JsonValueKind.False:  return "false";
                case JsonValueKind.Null:   return "null";
                case JsonValueKind.Array:  return "array[" + e.GetArrayLength() + "]";
                case JsonValueKind.Object: return "object";
                default: return "(缺失)";
            }
        }

        private static string EnumList(ConfigField field)
        {
            return string.Join(" / ", field.Enum.Select(DescribeValue));
        }

        private static string RangeText(ConfigField field)
        {
            var n = ConfigFieldTypes.Name(field.Type);

            if (field.Minimum.HasValue && field.Maximum.HasValue)
                return $"{n}（{Num(field.Minimum.Value)}..{Num(field.Maximum.Value)}）";
            if (field.Minimum.HasValue)
                return $"{n}（≥{Num(field.Minimum.Value)}）";
            if (field.Maximum.HasValue)
                return $"{n}（≤{Num(field.Maximum.Value)}）";
            return n;
        }

        private static string Num(double v) =>
            v == Math.Floor(v) && Math.Abs(v) < 9e15
                ? ((long)v).ToString(CultureInfo.InvariantCulture)
                : v.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
