using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aether.Foundation
{
    /// <summary>
    /// JSON 读写封装。用框架自带的 System.Text.Json（不引第三方库）。
    /// 中文不转义，方便人工查看配置和日志。
    /// </summary>
    public static class Json
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true
        };

        public static readonly JsonSerializerOptions Compact = new JsonSerializerOptions(Options)
        {
            WriteIndented = false
        };

        public static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return default;
            return JsonSerializer.Deserialize<T>(json, Options);
        }

        public static object Deserialize(string json, Type type)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize(json, type, Options);
        }

        public static string Serialize(object value, bool indented = true)
        {
            return JsonSerializer.Serialize(value, indented ? Options : Compact);
        }

        /// <summary>读文件；文件不存在或解析失败都返回 fallback，不抛异常。</summary>
        public static T LoadFile<T>(string path, T fallback = default)
        {
            try
            {
                if (!File.Exists(path)) return fallback;
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text)) return fallback;
                var v = Deserialize<T>(text);
                return v == null ? fallback : v;
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>原子写入：先写 .tmp 再替换，避免写一半断电导致配置损坏。</summary>
        public static bool SaveFile(string path, object value, bool indented = true)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var text = Serialize(value, indented);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, text, new UTF8Encoding(false));

                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryParse(string json, out JsonDocument doc)
        {
            try
            {
                doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                return true;
            }
            catch
            {
                doc = null;
                return false;
            }
        }
    }
}
