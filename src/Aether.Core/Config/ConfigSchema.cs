using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Aether.Core.Protocols;

namespace Aether.Core.Config
{
    /// <summary>
    /// 配置字段类型。JSON Schema 的 type 关键字只支持这 6 种（见 docs/09 §C-3）。
    /// 不支持 union type（"type": ["string","null"]）—— 配置界面没法为联合类型生成控件，
    /// 与其猜一个，不如在 schema 自检时直接拒绝。
    /// </summary>
    public enum ConfigFieldType
    {
        Unknown = 0,
        String,
        Number,
        Integer,
        Boolean,
        Object,
        Array
    }

    public static class ConfigFieldTypes
    {
        /// <summary>报错文案里用的固定枚举串。</summary>
        public const string Names = "string / number / integer / boolean / object / array";

        public static bool TryParse(string raw, out ConfigFieldType type)
        {
            type = ConfigFieldType.Unknown;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "string":  type = ConfigFieldType.String;  return true;
                case "number":  type = ConfigFieldType.Number;  return true;
                case "integer": type = ConfigFieldType.Integer; return true;
                case "boolean": type = ConfigFieldType.Boolean; return true;
                case "object":  type = ConfigFieldType.Object;  return true;
                case "array":   type = ConfigFieldType.Array;   return true;
                default: return false;
            }
        }

        public static string Name(ConfigFieldType type)
        {
            switch (type)
            {
                case ConfigFieldType.String:  return "string";
                case ConfigFieldType.Number:  return "number";
                case ConfigFieldType.Integer: return "integer";
                case ConfigFieldType.Boolean: return "boolean";
                case ConfigFieldType.Object:  return "object";
                case ConfigFieldType.Array:   return "array";
                default: return "(未声明)";
            }
        }
    }

    /// <summary>
    /// 两类错误必须分开：「schema 本身非法」是模块作者写错了，
    /// 「数据不符合 schema」是配置文件被改坏了。修法完全不同，所以不能糊成一句。
    /// </summary>
    public enum SchemaIssueKind
    {
        SchemaInvalid = 0,
        DataInvalid = 1
    }

    /// <summary>一条字段级错误：说清哪个字段、期望什么、实际是什么。</summary>
    public sealed class SchemaIssue
    {
        public SchemaIssue(SchemaIssueKind kind, string path, string message,
                           string expected = null, string actual = null)
        {
            Kind = kind;
            Path = path ?? string.Empty;
            Message = message ?? string.Empty;
            Expected = expected ?? string.Empty;
            Actual = actual ?? string.Empty;
        }

        public SchemaIssueKind Kind { get; }
        public string Path { get; }
        public string Message { get; }
        public string Expected { get; }
        public string Actual { get; }

        public static SchemaIssue Schema(string path, string message,
                                         string expected = null, string actual = null) =>
            new SchemaIssue(SchemaIssueKind.SchemaInvalid, path, message, expected, actual);

        public static SchemaIssue Data(string path, string message,
                                       string expected = null, string actual = null) =>
            new SchemaIssue(SchemaIssueKind.DataInvalid, path, message, expected, actual);

        /// <summary>一行可读输出，直接拼进 ValidateResult.Problems。</summary>
        public string Describe()
        {
            var head = string.IsNullOrEmpty(Path) ? "(根)" : Path;
            return head + "：" + Message;
        }

        public override string ToString() => Describe();
    }

    /// <summary>
    /// schema 里的一个字段。同时带两条路径：
    ///   SchemaPath —— 报「schema 写错了」时指向 schema 文档内的位置（config.schema.properties.x）
    ///   DataPath   —— 报「数据不符合」时指向配置文件里的位置（x / wallpaper.style）
    /// 混用这两条会让用户拿着报错找不到地方改。
    /// </summary>
    public sealed class ConfigField
    {
        public string Name { get; set; } = string.Empty;
        public string SchemaPath { get; set; } = string.Empty;
        public string DataPath { get; set; } = string.Empty;

        public ConfigFieldType Type { get; set; }
        public string RawType { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        /// <summary>enum 取值，按原样保留 JSON 值（字符串/数字/布尔都可能）。</summary>
        public List<JsonElement> Enum { get; } = new List<JsonElement>();

        public JsonElement? Default { get; set; }
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }

        /// <summary>object 才有：必填的子字段名。</summary>
        public List<string> Required { get; } = new List<string>();

        /// <summary>object 才有：子字段定义。</summary>
        public List<ConfigField> Properties { get; } = new List<ConfigField>();

        /// <summary>array 才有：元素定义（可空 = 元素不限类型）。</summary>
        public ConfigField Items { get; set; }

        public bool IsObject => Type == ConfigFieldType.Object;
        public bool IsArray => Type == ConfigFieldType.Array;
        public bool IsNumeric => Type == ConfigFieldType.Number || Type == ConfigFieldType.Integer;
        public bool HasRange => Minimum.HasValue || Maximum.HasValue;

        /// <summary>界面标签：title 优先，缺了退回字段名。</summary>
        public string Label => string.IsNullOrWhiteSpace(Title) ? Name : Title.Trim();

        public ConfigField Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            return Properties.FirstOrDefault(p =>
                string.Equals(p.Name, name, StringComparison.Ordinal));
        }

        public override string ToString() => $"{DataPath}<{ConfigFieldTypes.Name(Type)}>";
    }

    /// <summary>
    /// protocol.json 的 config.schema。两种写法都支持：
    ///   1) 内联 JSON 文本：  "schema": "{ \"type\": \"object\", ... }"
    ///   2) 模块目录下的相对文件："schema": "config.schema.json"
    /// 第二种更适合真实模块 —— 内联写法在 JSON 里要整段转义，肉眼看不出结构。
    ///
    /// 本类只做解析与默认值，校验在 <see cref="SchemaValidator"/>。
    /// </summary>
    public sealed class ConfigSchema
    {
        private ConfigSchema(ConfigField root, string source)
        {
            Root = root;
            Source = source ?? string.Empty;
        }

        public ConfigField Root { get; }

        /// <summary>schema 来源（内联 / 具体文件路径），给报错与界面提示用。</summary>
        public string Source { get; }

        public bool IsObjectRoot => Root != null && Root.Type == ConfigFieldType.Object;

        /// <summary>
        /// 读取并解析 schema。
        /// 返回值语义：
        ///   true  → 声明了且解析出结构（结构合法性还要再过 <see cref="SchemaValidator"/>）
        ///   false → 没声明 schema（issues 为空，属于正常情况）或声明了但读/解析失败（issues 非空）
        /// </summary>
        public static bool TryLoad(ConfigSpec spec, string moduleDir,
                                   out ConfigSchema schema, out List<SchemaIssue> issues)
        {
            schema = null;
            issues = new List<SchemaIssue>();

            var raw = spec?.Schema;
            if (string.IsNullOrWhiteSpace(raw)) return false;   // 未声明，不是错误

            var trimmed = raw.Trim();
            string json;
            string source;

            if (trimmed.StartsWith("{", StringComparison.Ordinal) ||
                trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                json = trimmed;
                source = "protocol.json#config.schema";
            }
            else
            {
                string path;
                try
                {
                    path = Path.IsPathRooted(trimmed)
                        ? trimmed
                        : Path.Combine(moduleDir ?? string.Empty, trimmed);
                }
                catch (Exception ex)
                {
                    issues.Add(SchemaIssue.Schema("config.schema",
                        "schema 路径无法解析：" + ex.Message, "内联 JSON 或相对路径", trimmed));
                    return false;
                }

                source = path;
                if (!File.Exists(path))
                {
                    issues.Add(SchemaIssue.Schema("config.schema",
                        "schema 文件不存在", "模块目录下的相对路径", path));
                    return false;
                }

                try
                {
                    json = File.ReadAllText(path);
                }
                catch (Exception ex)
                {
                    issues.Add(SchemaIssue.Schema("config.schema",
                        "schema 文件读取失败：" + ex.Message, "可读的 JSON 文件", path));
                    return false;
                }
            }

            return Parse(json, source, out schema, out issues);
        }

        /// <summary>解析 schema 文本。JSON 语法错误也归到「schema 本身非法」。</summary>
        public static bool Parse(string json, string source,
                                 out ConfigSchema schema, out List<SchemaIssue> issues)
        {
            schema = null;
            issues = new List<SchemaIssue>();

            if (string.IsNullOrWhiteSpace(json))
            {
                issues.Add(SchemaIssue.Schema("config.schema", "schema 内容为空",
                    "非空 JSON 对象", "(空)"));
                return false;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
            }
            catch (JsonException ex)
            {
                issues.Add(SchemaIssue.Schema("config.schema",
                    "JSON 语法错误：" + ex.Message, "合法 JSON",
                    json.Length > 60 ? json.Substring(0, 60) + "…" : json));
                return false;
            }

            using (doc)
            {
                var rootElement = doc.RootElement;
                if (rootElement.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(SchemaIssue.Schema("config.schema",
                        "schema 根必须是 JSON 对象", "object", DescribeKind(rootElement)));
                    return false;
                }

                var root = ReadField(rootElement, "(root)", "config.schema", "(root)", issues);
                schema = new ConfigSchema(root, source);

                // 结构自检放在 Parse 末尾，调用方拿到的 schema 已经能区分好坏
                SchemaValidator.ValidateSchema(root, issues);
                return issues.Count == 0;
            }
        }

        // ---------------------------------------------------------------- 解析

        private static ConfigField ReadField(JsonElement e, string name, string schemaPath,
                                             string dataPath, List<SchemaIssue> issues)
        {
            var f = new ConfigField
            {
                Name = name,
                SchemaPath = schemaPath,
                DataPath = dataPath
            };

            // true / false 作为 schema（"任意允许"）本子集不支持：沉默的宽松会让界面无从生成
            if (e.ValueKind != JsonValueKind.Object)
            {
                issues.Add(SchemaIssue.Schema(schemaPath,
                    "字段定义必须是 JSON 对象", "object", DescribeKind(e)));
                return f;
            }

            if (e.TryGetProperty("type", out var typeEl))
            {
                if (typeEl.ValueKind != JsonValueKind.String)
                {
                    issues.Add(SchemaIssue.Schema(schemaPath + ".type",
                        "type 写错", ConfigFieldTypes.Names, DescribeKind(typeEl)));
                }
                else
                {
                    f.RawType = typeEl.GetString() ?? string.Empty;
                    if (!ConfigFieldTypes.TryParse(f.RawType, out var t))
                    {
                        issues.Add(SchemaIssue.Schema(schemaPath + ".type",
                            "type 写错", ConfigFieldTypes.Names, "\"" + f.RawType + "\""));
                    }
                    else
                    {
                        f.Type = t;
                    }
                }
            }

            f.Title = ReadString(e, "title");
            f.Description = ReadString(e, "description");

            if (e.TryGetProperty("default", out var def) && def.ValueKind != JsonValueKind.Null)
                f.Default = def.Clone();

            if (e.TryGetProperty("minimum", out var min))
            {
                if (min.ValueKind == JsonValueKind.Number) f.Minimum = min.GetDouble();
                else issues.Add(SchemaIssue.Schema(schemaPath + ".minimum",
                    "minimum 必须是数字", "number", DescribeKind(min)));
            }

            if (e.TryGetProperty("maximum", out var max))
            {
                if (max.ValueKind == JsonValueKind.Number) f.Maximum = max.GetDouble();
                else issues.Add(SchemaIssue.Schema(schemaPath + ".maximum",
                    "maximum 必须是数字", "number", DescribeKind(max)));
            }

            if (e.TryGetProperty("enum", out var en))
            {
                if (en.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(SchemaIssue.Schema(schemaPath + ".enum",
                        "enum 必须是数组", "array", DescribeKind(en)));
                }
                else
                {
                    foreach (var item in en.EnumerateArray()) f.Enum.Add(item.Clone());
                    if (f.Enum.Count == 0)
                        issues.Add(SchemaIssue.Schema(schemaPath + ".enum",
                            "enum 不能为空数组", "至少 1 个取值", "0 个"));
                }
            }

            if (e.TryGetProperty("required", out var req))
            {
                if (req.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(SchemaIssue.Schema(schemaPath + ".required",
                        "required 必须是字符串数组", "array", DescribeKind(req)));
                }
                else
                {
                    int i = 0;
                    foreach (var item in req.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                        {
                            issues.Add(SchemaIssue.Schema($"{schemaPath}.required[{i}]",
                                "required 的元素必须是字符串", "string", DescribeKind(item)));
                        }
                        else
                        {
                            f.Required.Add(item.GetString() ?? string.Empty);
                        }
                        i++;
                    }
                }
            }

            if (e.TryGetProperty("properties", out var props))
            {
                if (props.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(SchemaIssue.Schema(schemaPath + ".properties",
                        "properties 必须是对象", "object", DescribeKind(props)));
                }
                else
                {
                    foreach (var p in props.EnumerateObject())
                    {
                        var child = ReadField(p.Value, p.Name,
                            $"{schemaPath}.properties.{p.Name}",
                            string.IsNullOrEmpty(dataPath) || dataPath == "(root)"
                                ? p.Name
                                : dataPath + "." + p.Name,
                            issues);
                        f.Properties.Add(child);
                    }
                }
            }

            if (e.TryGetProperty("items", out var items))
            {
                f.Items = ReadField(items, "[]", schemaPath + ".items", dataPath + "[]", issues);
            }

            // type 缺失时按 properties 推断 object：这是社区里常见的省略写法，
            // 但只对"有 properties"的情况宽容，纯空的字段定义仍然算写错。
            if (f.Type == ConfigFieldType.Unknown && f.Properties.Count > 0)
                f.Type = ConfigFieldType.Object;

            return f;
        }

        private static string ReadString(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return string.Empty;
            return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? string.Empty) : string.Empty;
        }

        private static string DescribeKind(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Array: return "array[" + e.GetArrayLength() + "]";
                case JsonValueKind.Object: return "object";
                case JsonValueKind.String: return "\"" + Shorten(e.GetString()) + "\"";
                case JsonValueKind.Number: return e.GetRawText();
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Null: return "null";
                default: return "(缺失)";
            }
        }

        private static string Shorten(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= 32 ? s : s.Substring(0, 32) + "…";
        }

        // ---------------------------------------------------------------- 默认值

        /// <summary>
        /// 按 schema 的 default 生成一份完整配置。没有 default 的字段按类型给零值，
        /// 这样界面一打开就有东西可显示、${cfg.x} 也不会展开成空串。
        /// </summary>
        public JsonElement BuildDefaults()
        {
            if (Root == null) return JsonSerializer.SerializeToElement(new Dictionary<string, object>());
            var node = BuildNode(Root);
            return JsonSerializer.SerializeToElement(node ?? new Dictionary<string, object>());
        }

        /// <summary>
        /// 把用户已有配置与 schema 默认值合并：已有值优先，缺的字段补 default，
        /// schema 没定义的额外字段原样保留（不能因为一次保存把用户手写的键吞掉）。
        /// </summary>
        public JsonElement MergeDefaults(JsonElement data)
        {
            var node = MergeNode(Root, data);
            return JsonSerializer.SerializeToElement(node ?? new Dictionary<string, object>());
        }

        private static object BuildNode(ConfigField f)
        {
            if (f == null) return null;
            if (f.Default.HasValue) return ToClr(f.Default.Value);

            switch (f.Type)
            {
                case ConfigFieldType.Object:
                {
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var c in f.Properties)
                    {
                        var v = BuildNode(c);
                        if (v != null) d[c.Name] = v;
                    }
                    return d;
                }
                case ConfigFieldType.Array:
                    return new List<object>();
                case ConfigFieldType.String:
                    return string.Empty;
                case ConfigFieldType.Integer:
                    return (long)Math.Ceiling(f.Minimum ?? 0);
                case ConfigFieldType.Number:
                    return f.Minimum ?? 0d;
                case ConfigFieldType.Boolean:
                    return false;
                default:
                    return null;
            }
        }

        private static object MergeNode(ConfigField f, JsonElement data)
        {
            if (f == null) return null;

            if (data.ValueKind == JsonValueKind.Undefined || data.ValueKind == JsonValueKind.Null)
                return BuildNode(f);

            if (f.Type == ConfigFieldType.Object && data.ValueKind == JsonValueKind.Object)
            {
                var d = new Dictionary<string, object>(StringComparer.Ordinal);

                foreach (var c in f.Properties)
                {
                    var v = data.TryGetProperty(c.Name, out var sub)
                        ? MergeNode(c, sub)
                        : BuildNode(c);
                    if (v != null) d[c.Name] = v;
                }

                foreach (var p in data.EnumerateObject())
                {
                    if (d.ContainsKey(p.Name)) continue;   // schema 定义过的已经处理
                    d[p.Name] = ToClr(p.Value);
                }

                return d;
            }

            return ToClr(data);
        }

        private static object ToClr(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: return e.GetString();
                case JsonValueKind.Number:
                    if (e.TryGetInt64(out var l)) return l;
                    return e.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Array:
                {
                    var list = new List<object>();
                    foreach (var item in e.EnumerateArray()) list.Add(ToClr(item));
                    return list;
                }
                case JsonValueKind.Object:
                {
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var p in e.EnumerateObject()) d[p.Name] = ToClr(p.Value);
                    return d;
                }
                default: return null;
            }
        }
    }
}
