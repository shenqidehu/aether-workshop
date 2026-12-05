using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Aether.Foundation;
using Microsoft.Win32;

namespace Aether.Capabilities.Registry
{
    public enum Hive
    {
        HKCU,
        HKLM,
        HKCR,
        HKU,
        HKCC
    }

    /// <summary>一次注册表写入前的快照。用于回滚。</summary>
    public sealed class RegistrySnapshot
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string TakenAt { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        public string Hive { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public bool Existed { get; set; }
        public bool KeyExisted { get; set; }
        public string ValueKind { get; set; }
        public string Value { get; set; }

        /// <summary>写回文件时的路径。</summary>
        public string FilePath { get; set; }
    }

    /// <summary>
    /// 注册表读写。所有写入前自动快照到 data\backup\registry\，支持回滚。
    ///
    /// 这是唯一允许触碰注册表的地方 —— 而且属于「功能性写入」（改关联、改默认程序），
    /// 不是工具箱自身的依赖。见 docs §2.3。
    /// </summary>
    public sealed class RegistryService
    {
        private readonly ILogSink _log;

        public RegistryService(ILogSink log = null)
        {
            _log = log;
        }

        // ---------------------------------------------------------------- 权限（W7）

        /// <summary>
        /// Hive → 写权限词。HKLM / HKCR 需要 <c>registry.write.hklm</c>，其余按当前用户判。
        /// </summary>
        private static string WritePermissionFor(Hive hive)
        {
            switch (hive)
            {
                case Hive.HKLM:
                case Hive.HKCR:
                    return PermissionNames.RegistryWriteHklm;
                default:
                    return PermissionNames.RegistryWriteHkcu;
            }
        }

        // ---------------------------------------------------------------- 读

        public string GetString(Hive hive, string key, string name, string fallback = null)
        {
            var v = Read(hive, key, name);
            return v == null ? fallback : Convert.ToString(v);
        }

        public int GetInt(Hive hive, string key, string name, int fallback = 0)
        {
            var v = Read(hive, key, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v); } catch { return fallback; }
        }

        public bool GetBool(Hive hive, string key, string name, bool fallback = false)
        {
            var v = Read(hive, key, name);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v) != 0; } catch { return fallback; }
        }

        public object Read(Hive hive, string key, string name)
        {
            try
            {
                using var root = OpenHive(hive);
                if (root == null) return null;
                using var k = root.OpenSubKey(key, false);
                return k?.GetValue(name, null);
            }
            catch (Exception ex)
            {
                _log?.Warn($"注册表读取失败 {hive}\\{key}\\{name}: {ex.Message}");
                return null;
            }
        }

        public bool KeyExists(Hive hive, string key)
        {
            try
            {
                using var root = OpenHive(hive);
                if (root == null) return false;
                using var k = root.OpenSubKey(key, false);
                return k != null;
            }
            catch { return false; }
        }

        public bool ValueExists(Hive hive, string key, string name)
        {
            try
            {
                using var root = OpenHive(hive);
                if (root == null) return false;
                using var k = root.OpenSubKey(key, false);
                if (k == null) return false;
                return k.GetValue(name, null) != null;
            }
            catch { return false; }
        }

        /// <summary>读键的默认值（显示名，如 .mp4 的 ProgId）。</summary>
        public string GetDefault(Hive hive, string key, string fallback = null)
            => GetString(hive, key, null, fallback);

        /// <summary>
        /// 列出某键下的所有值名。
        /// 清理开机启动项时需要先枚举再逐个判断，不能盲删。
        /// </summary>
        public List<string> GetValueNames(Hive hive, string key)
        {
            var list = new List<string>();
            try
            {
                using var root = OpenHive(hive);
                if (root == null) return list;
                using var k = root.OpenSubKey(key, false);
                if (k == null) return list;
                foreach (var n in k.GetValueNames()) list.Add(n);
            }
            catch (Exception ex)
            {
                _log?.Warn($"枚举注册表值失败 {hive}\\{key}: {ex.Message}");
            }
            return list;
        }

        /// <summary>列出某键下的所有子键名。</summary>
        public List<string> GetSubKeyNames(Hive hive, string key)
        {
            var list = new List<string>();
            try
            {
                using var root = OpenHive(hive);
                if (root == null) return list;
                using var k = root.OpenSubKey(key, false);
                if (k == null) return list;
                foreach (var n in k.GetSubKeyNames()) list.Add(n);
            }
            catch (Exception ex)
            {
                _log?.Warn($"枚举注册表子键失败 {hive}\\{key}: {ex.Message}");
            }
            return list;
        }

        // ---------------------------------------------------------------- 写

        public bool SetString(Hive hive, string key, string name, string value, bool backup = true)
            => Set(hive, key, name, value, RegistryValueKind.String, backup);

        public bool SetExpandString(Hive hive, string key, string name, string value, bool backup = true)
            => Set(hive, key, name, value, RegistryValueKind.ExpandString, backup);

        public bool SetInt(Hive hive, string key, string name, int value, bool backup = true)
            => Set(hive, key, name, value, RegistryValueKind.DWord, backup);

        public bool SetDefault(Hive hive, string key, string value, bool backup = true)
            => Set(hive, key, null, value, RegistryValueKind.String, backup);

        public bool Set(Hive hive, string key, string name, object value,
                        RegistryValueKind kind, bool backup = true)
        {
            // W7：能力层权限断言（native 私有动作不经指令表，靠这里兜底）。
            if (!PermissionGuard.Allow(WritePermissionFor(hive),
                    $"写注册表 {hive}\\{key}\\{name ?? "(默认值)"}", _log))
                return false;

            try
            {
                if (backup) TakeSnapshot(hive, key, name);

                using var root = OpenHive(hive, true);
                if (root == null) return false;
                using var k = root.CreateSubKey(key, true);
                if (k == null) return false;
                k.SetValue(name ?? string.Empty, value ?? string.Empty, kind);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"注册表写入失败 {hive}\\{key}\\{name}: {ex.Message}", ex);
                return false;
            }
        }

        public bool DeleteValue(Hive hive, string key, string name, bool backup = true)
        {
            if (!PermissionGuard.Allow(WritePermissionFor(hive),
                    $"删除注册表值 {hive}\\{key}\\{name ?? "(默认值)"}", _log))
                return false;

            try
            {
                if (backup) TakeSnapshot(hive, key, name);
                using var root = OpenHive(hive, true);
                if (root == null) return false;
                using var k = root.OpenSubKey(key, true);
                if (k == null) return true; // 本来就没有
                k.DeleteValue(name ?? string.Empty, false);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"注册表删除值失败 {hive}\\{key}\\{name}: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>删整个子键。Win7 的 FileExts\UserChoice 必须整个删掉才生效。</summary>
        public bool DeleteKey(Hive hive, string key, bool backup = true)
        {
            if (!PermissionGuard.Allow(WritePermissionFor(hive),
                    $"删除注册表键 {hive}\\{key}", _log))
                return false;

            try
            {
                if (backup) TakeSnapshot(hive, key, "__KEY__");
                using var root = OpenHive(hive, true);
                if (root == null) return false;
                root.DeleteSubKeyTree(key, false);
                return true;
            }
            catch (Exception ex)
            {
                _log?.Error($"注册表删除键失败 {hive}\\{key}: {ex.Message}", ex);
                return false;
            }
        }

        public bool EnsureKey(Hive hive, string key)
        {
            if (!PermissionGuard.Allow(WritePermissionFor(hive),
                    $"创建注册表键 {hive}\\{key}", _log))
                return false;

            try
            {
                using var root = OpenHive(hive, true);
                if (root == null) return false;
                using var k = root.CreateSubKey(key, true);
                return k != null;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 快照

        public RegistrySnapshot TakeSnapshot(Hive hive, string key, string name)
        {
            var snap = new RegistrySnapshot
            {
                Hive = hive.ToString(),
                Key = key,
                Name = name ?? string.Empty
            };

            try
            {
                using var root = OpenHive(hive, false);
                if (root != null)
                {
                    using var k = root.OpenSubKey(key, false);
                    snap.KeyExisted = k != null;
                    if (k != null && name != "__KEY__")
                    {
                        var v = k.GetValue(name ?? string.Empty, null);
                        snap.Existed = v != null;
                        if (v != null)
                        {
                            snap.ValueKind = k.GetValueKind(name ?? string.Empty).ToString();
                            snap.Value = v as string ?? Convert.ToString(v);
                        }
                    }
                }
            }
            catch { }

            try
            {
                var dir = Path.Combine(AppPaths.Backup, "registry");
                Directory.CreateDirectory(dir);
                snap.FilePath = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + snap.Id + ".json");
                Json.SaveFile(snap.FilePath, snap);
            }
            catch { }

            return snap;
        }

        public bool Restore(RegistrySnapshot snap)
        {
            if (snap == null) return false;
            try
            {
                var hive = (Hive)Enum.Parse(typeof(Hive), snap.Hive);

                if (snap.Name == "__KEY__")
                {
                    if (!snap.KeyExisted) return DeleteKey(hive, snap.Key, false);
                    return true;
                }

                if (!snap.Existed)
                {
                    return DeleteValue(hive, snap.Key, snap.Name, false);
                }

                var kind = string.IsNullOrEmpty(snap.ValueKind)
                    ? RegistryValueKind.String
                    : (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), snap.ValueKind);

                object val = snap.Value;
                if (kind == RegistryValueKind.DWord)
                {
                    if (int.TryParse(snap.Value, out var i)) val = i;
                }
                else if (kind == RegistryValueKind.QWord)
                {
                    if (long.TryParse(snap.Value, out var l)) val = l;
                }

                return Set(hive, snap.Key, snap.Name, val, kind, false);
            }
            catch (Exception ex)
            {
                _log?.Error($"注册表回滚失败 {snap.Hive}\\{snap.Key}\\{snap.Name}: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>回滚某一天的全部快照（按文件时间倒序）。</summary>
        public int RestoreAll(DateTime? since = null)
        {
            var dir = Path.Combine(AppPaths.Backup, "registry");
            if (!Directory.Exists(dir)) return 0;

            int n = 0;
            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files);
            Array.Reverse(files); // 新的先回滚

            foreach (var f in files)
            {
                try
                {
                    if (since.HasValue && File.GetLastWriteTime(f) < since.Value) continue;
                    var snap = Json.LoadFile<RegistrySnapshot>(f);
                    if (snap != null && Restore(snap)) n++;
                }
                catch { }
            }
            return n;
        }

        // ---------------------------------------------------------------- 内部

        private static RegistryKey OpenHive(Hive hive, bool writable = false)
        {
            return hive switch
            {
                Hive.HKCU => Microsoft.Win32.Registry.CurrentUser,
                Hive.HKLM => Microsoft.Win32.Registry.LocalMachine,
                Hive.HKCR => Microsoft.Win32.Registry.ClassesRoot,
                Hive.HKU  => Microsoft.Win32.Registry.Users,
                Hive.HKCC => Microsoft.Win32.Registry.CurrentConfig,
                _ => null
            };
        }
    }
}
