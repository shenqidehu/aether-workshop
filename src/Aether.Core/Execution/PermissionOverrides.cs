using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aether.Foundation;

namespace Aether.Core.Execution
{
    /// <summary>
    /// 用户授权覆盖表（<c>data\config\permissions.json</c>）。
    ///
    /// 解决的问题（docs/09 §9.5 第二条）：原来一个协议要什么权限完全由 manifest 决定，
    /// 用户不能拒绝它要 <c>net.http</c>。现在加一层覆盖：
    ///
    ///   实际授予集 = manifest 声明集 ∩ 用户覆盖集
    ///   覆盖表里**没有**这个协议 id 时 → 按 manifest 全授（向后兼容，老配置不受影响）
    ///
    /// 文件形如：
    /// <code>
    /// {
    ///   "desktop-beautify": ["fs.write.data", "net.http", "desktop.wallpaper"]
    /// }
    /// </code>
    ///
    /// 撤销后调用 <see cref="Aether.Core.Protocols.ProtocolManager.ReloadPermissions"/>，
    /// 下一次 <c>Validate</c> / <c>Execute</c> 立刻按新授予集判（不需要重启）。
    /// </summary>
    public static class PermissionOverrides
    {
        public static string FilePath => Path.Combine(AppPaths.Config, "permissions.json");

        // ---------------------------------------------------------------- 读

        /// <summary>读覆盖表。文件不存在或损坏都返回空表，不抛异常。</summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> Load()
        {
            var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var raw = Json.LoadFile<Dictionary<string, List<string>>>(FilePath);
                if (raw == null) return map;

                foreach (var kv in raw)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    var list = new List<string>();
                    if (kv.Value != null)
                    {
                        foreach (var p in kv.Value)
                        {
                            if (string.IsNullOrWhiteSpace(p)) continue;
                            list.Add(p.Trim().ToLowerInvariant());
                        }
                    }
                    map[kv.Key.Trim()] = list;
                }
            }
            catch { }

            return map;
        }

        /// <summary>某协议在覆盖表里有没有显式记录（没有就是"按 manifest 全授"）。</summary>
        public static bool HasEntry(string protocolId)
            => !string.IsNullOrWhiteSpace(protocolId) && Load().ContainsKey(protocolId.Trim());

        /// <summary>把只读视图拷成可改的字典（写操作用）。</summary>
        private static Dictionary<string, IReadOnlyList<string>> Clone()
        {
            var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Load()) map[kv.Key] = kv.Value;
            return map;
        }

        // ---------------------------------------------------------------- 合并

        /// <summary>
        /// 应用覆盖表。覆盖表缺该项 → 原样返回；有该项 → 取交集（"*" 视为全授）。
        /// </summary>
        public static IReadOnlyList<string> Effective(string protocolId, IReadOnlyCollection<string> declared)
        {
            var declaredList = (declared ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToList();

            if (string.IsNullOrWhiteSpace(protocolId)) return declaredList;

            var map = Load();
            if (!map.TryGetValue(protocolId.Trim(), out var allow) || allow == null)
                return declaredList;

            if (allow.Any(p => p == Permissions.Wildcard)) return declaredList;

            var keep = declaredList
                .Where(p => allow.Contains(p, StringComparer.OrdinalIgnoreCase))
                .ToList();

            return keep;
        }

        // ---------------------------------------------------------------- 写

        public static bool Save(IReadOnlyDictionary<string, IReadOnlyList<string>> map)
        {
            try
            {
                var raw = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in map ?? new Dictionary<string, IReadOnlyList<string>>())
                {
                    if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                    raw[kv.Key.Trim()] = (kv.Value ?? Array.Empty<string>())
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(p => p.Trim().ToLowerInvariant())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }

                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                return Json.SaveFile(FilePath, raw);
            }
            catch { return false; }
        }

        /// <summary>
        /// 显式设置某协议的授予集。
        /// <paramref name="declared"/> 传 manifest 声明集，用于首次落表时保留其余权限。
        /// </summary>
        public static bool Set(string protocolId, IEnumerable<string> permissions)
        {
            if (string.IsNullOrWhiteSpace(protocolId)) return false;

            var map = Clone();
            map[protocolId.Trim()] = (permissions ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToList();
            return Save(map);
        }

        /// <summary>撤销一项权限。首次撤销时把 <paramref name="declared"/> 整体写入表中作为基线。</summary>
        public static bool Revoke(string protocolId, string permission,
                                  IReadOnlyCollection<string> declared = null)
        {
            if (string.IsNullOrWhiteSpace(protocolId) || string.IsNullOrWhiteSpace(permission))
                return false;

            var map = Clone();
            var id = protocolId.Trim();

            if (!map.TryGetValue(id, out var current) || current == null)
                current = (declared ?? Array.Empty<string>()).Select(p => p.Trim()).ToList();

            var next = current
                .Where(p => !string.Equals(p, permission.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            map[id] = next;
            return Save(map);
        }

        /// <summary>恢复一项权限。表里没有该协议时按 <paramref name="declared"/> 基线处理。</summary>
        public static bool Grant(string protocolId, string permission,
                                 IReadOnlyCollection<string> declared = null)
        {
            if (string.IsNullOrWhiteSpace(protocolId) || string.IsNullOrWhiteSpace(permission))
                return false;

            var map = Clone();
            var id = protocolId.Trim();

            if (!map.TryGetValue(id, out var current) || current == null)
                current = (declared ?? Array.Empty<string>()).Select(p => p.Trim()).ToList();

            var next = new List<string>(current);
            if (!next.Any(p => string.Equals(p, permission.Trim(), StringComparison.OrdinalIgnoreCase)))
                next.Add(permission.Trim());

            map[id] = next;
            return Save(map);
        }

        /// <summary>删掉某协议在覆盖表里的记录 → 回到"按 manifest 全授"。</summary>
        public static bool Reset(string protocolId)
        {
            if (string.IsNullOrWhiteSpace(protocolId)) return false;

            var map = Clone();
            if (!map.Remove(protocolId.Trim())) return true;    // 本来就没有，算成功
            return Save(map);
        }

        /// <summary>一行中文描述，供日志与将来的权限管理页使用。</summary>
        public static string Describe(string protocolId, IReadOnlyCollection<string> declared)
        {
            var map = Load();
            if (string.IsNullOrWhiteSpace(protocolId) || !map.TryGetValue(protocolId.Trim(), out var allow))
                return "覆盖表未登记该协议，按 manifest 全授：" + Permissions.Summarize(declared);

            if (allow != null && allow.Any(p => p == Permissions.Wildcard))
                return "覆盖表标记为全授：*";

            var effective = Effective(protocolId, declared);
            var revoked = Permissions.Missing(
                (declared ?? Array.Empty<string>()).ToList(), allow);
            return revoked.Count == 0
                ? "已按覆盖表授予全部声明权限"
                : $"覆盖表撤销了 {revoked.Count} 项：{string.Join("、", revoked)}；" +
                  $"实际授予 {effective.Count} 项";
        }
    }
}
