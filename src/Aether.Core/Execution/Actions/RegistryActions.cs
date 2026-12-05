using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Registry;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution.Actions
{
    /// <summary>
    /// 注册表 / 文件关联 / 环境变量指令。
    /// reg.set / reg.delete / reg.read / assoc.set / browser.default / env.set
    /// </summary>
    internal static class RegistryActions
    {
        // ---------------------------------------------------------------- 权限闸门

        /// <summary>
        /// 写 HKLM 的闸门。指令映射表只给了 registry.write.hkcu（HKCU 写），
        /// 写到机器级根必须再要一份 registry.write.hklm —— 那是全局影响。
        /// </summary>
        private static Task<ActionResult> CheckHiveWrite(Hive hive, IContext ctx, string pid, string actionName)
        {
            if (hive != Hive.HKLM) return null;
            if (ctx.Permits(pid, Permissions.RegistryWriteHklm)) return null;

            return Fail($"权限不足，已拒绝 {actionName} HKLM：" +
                        $"需要 {Permissions.RegistryWriteHklm}（{Permissions.Describe(Permissions.RegistryWriteHklm)}）");
        }

        // ---------------------------------------------------------------- reg.set

        public static Task<ActionResult> Set(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var hive = ArgHive(ctx, pid, a.Args, "hive");
            var key  = PathExpander.Arg(ctx, pid, a.Args, "key");
            var name = PathExpander.Arg(ctx, pid, a.Args, "name");
            var value = PathExpander.Arg(ctx, pid, a.Args, "value");
            var type = PathExpander.Arg(ctx, pid, a.Args, "type", "string");

            if (string.IsNullOrWhiteSpace(key)) return Fail("reg.set 缺少 key");

            var hiveGate = CheckHiveWrite(hive, ctx, pid, "写入");
            if (hiveGate != null) return hiveGate;

            try
            {
                ctx.Registry.EnsureKey(hive, key);
                bool ok;

                switch ((type ?? "string").ToLowerInvariant())
                {
                    case "dword":
                    case "int":
                        ok = int.TryParse(value, out var i)
                            ? ctx.Registry.SetInt(hive, key, name, i)
                            : throw new ArgumentException($"value 不是整数：{value}");
                        break;

                    case "expandstring":
                    case "expand":
                        ok = ctx.Registry.SetExpandString(hive, key, name, value ?? string.Empty);
                        break;

                    case "default":
                        ok = ctx.Registry.SetDefault(hive, key, value ?? string.Empty);
                        break;

                    default:
                        ok = string.IsNullOrEmpty(name)
                            ? ctx.Registry.SetDefault(hive, key, value ?? string.Empty)
                            : ctx.Registry.SetString(hive, key, name, value ?? string.Empty);
                        break;
                }

                if (!ok) return Fail($"写入失败：{hive}\\{key}\\{name ?? "(默认)"}");

                var shown = value == null ? "(空)" : (value.Length > 80 ? value.Substring(0, 80) + "…" : value);
                return Done($"{hive}\\{key}\\{name ?? "(默认)"} = {shown}");
            }
            catch (Exception ex) { return Fail($"写入注册表失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- reg.delete

        public static Task<ActionResult> Delete(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var hive = ArgHive(ctx, pid, a.Args, "hive");
            var key  = PathExpander.Arg(ctx, pid, a.Args, "key");
            var name = PathExpander.Arg(ctx, pid, a.Args, "name");

            if (string.IsNullOrWhiteSpace(key)) return Fail("reg.delete 缺少 key");

            var delGate = CheckHiveWrite(hive, ctx, pid, "删除");
            if (delGate != null) return delGate;

            try
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    if (!ctx.Registry.ValueExists(hive, key, name))
                        return Skip($"值不存在：{key}\\{name}");
                    return ctx.Registry.DeleteValue(hive, key, name)
                        ? Done($"已删除值 {key}\\{name}")
                        : Fail($"删除值失败：{key}\\{name}");
                }

                if (!ctx.Registry.KeyExists(hive, key))
                    return Skip($"项不存在：{key}");

                return ctx.Registry.DeleteKey(hive, key)
                    ? Done($"已删除项 {hive}\\{key}")
                    : Fail($"删除项失败：{hive}\\{key}");
            }
            catch (Exception ex) { return Fail($"删除注册表失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- reg.read

        public static Task<ActionResult> Read(PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var hive = ArgHive(ctx, pid, a.Args, "hive");
            var key  = PathExpander.Arg(ctx, pid, a.Args, "key");
            var name = PathExpander.Arg(ctx, pid, a.Args, "name");

            if (string.IsNullOrWhiteSpace(key)) return Fail("reg.read 缺少 key");

            try
            {
                if (!ctx.Registry.KeyExists(hive, key))
                    return Fail($"项不存在：{hive}\\{key}");

                var v = string.IsNullOrWhiteSpace(name)
                    ? ctx.Registry.GetDefault(hive, key)
                    : ctx.Registry.GetString(hive, key, name);

                var r = ActionResult.Success(v == null ? "(不存在)" : v);
                r.Detail = v;
                return Task.FromResult(r);
            }
            catch (Exception ex) { return Fail($"读取注册表失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- assoc.set

        /// <summary>
        /// 文件关联。args：
        ///   progId        必填，如 "VLC.mp4"
        ///   exe           必填，处理程序路径
        ///   args          可选，命令行参数模板，默认 "--started-from-file \"%1\""
        ///   extensions    必填，如 [".mp4", ".mkv"]
        ///   description   可选
        ///   icon          可选，默认用 exe
        ///   cleanUserChoice  默认 true。Win7 的 UserChoice 会覆盖 Classes 设置，必须清掉
        /// </summary>
        public static Task<ActionResult> SetAssociation(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var exe = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "exe"), ctx, pid);
            var progId = PathExpander.Arg(ctx, pid, a.Args, "progId");
            var cmdArgs = PathExpander.Arg(ctx, pid, a.Args, "args", "--started-from-file \"%1\"");
            var description = PathExpander.Arg(ctx, pid, a.Args, "description");
            var icon = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "icon"), ctx, pid);
            var cleanUC = PathExpander.Bool(a.Args, "cleanUserChoice", true);
            var exts = PathExpander.List(ctx, pid, a.Args, "extensions");

            if (string.IsNullOrWhiteSpace(exe)) return Fail("assoc.set 缺少 exe");
            if (string.IsNullOrWhiteSpace(progId)) return Fail("assoc.set 缺少 progId");
            if (exts.Count == 0) return Skip("没有配置 extensions");

            if (!System.IO.File.Exists(exe))
                return Fail($"处理程序不存在：{exe}");

            try
            {
                var cmd = $"\"{exe}\" {cmdArgs}".Trim();
                var iconRef = (string.IsNullOrWhiteSpace(icon) ? exe : icon) + ",0";

                var progKey = @"Software\Classes\" + progId;
                ctx.Registry.EnsureKey(Hive.HKCU, progKey);
                ctx.Registry.SetDefault(Hive.HKCU, progKey,
                    description ?? (progId + " file"));
                ctx.Registry.SetDefault(Hive.HKCU, progKey + @"\DefaultIcon", iconRef);
                ctx.Registry.SetDefault(Hive.HKCU, progKey + @"\shell\open\command", cmd);

                int ok = 0;
                var failed = new List<string>();

                foreach (var raw in exts)
                {
                    var ext = raw.Trim();
                    if (!ext.StartsWith(".", StringComparison.Ordinal)) ext = "." + ext;

                    try
                    {
                        var extKey = @"Software\Classes\" + ext;
                        ctx.Registry.EnsureKey(Hive.HKCU, extKey);
                        ctx.Registry.SetDefault(Hive.HKCU, extKey, progId);
                        ctx.Registry.SetString(Hive.HKCU, extKey + @"\OpenWithProgids", progId, string.Empty);

                        if (cleanUC)
                        {
                            var ucKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\"
                                        + ext + @"\UserChoice";
                            if (ctx.Registry.KeyExists(Hive.HKCU, ucKey))
                                ctx.Registry.DeleteKey(Hive.HKCU, ucKey);
                        }
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{ext}({ex.Message})");
                    }
                }

                // 关联改完不通知 shell，用户看到的还是旧图标
                ctx.Shell.NotifyChanged();

                var msg = $"{ok} 个扩展名 → {progId}";
                if (failed.Count > 0) msg += "；失败：" + string.Join("、", failed);
                return failed.Count == 0 ? Done(msg) : Fail(msg);
            }
            catch (Exception ex) { return Fail($"设置关联失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- browser.default

        /// <summary>
        /// 默认浏览器。args：exe（必填）、args（可选，默认 Firefox 的 -osint 形式）、
        /// schemes（默认 http/https/ftp）、progId（默认由 scheme 推导）。
        /// </summary>
        public static Task<ActionResult> SetDefaultBrowser(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var exe = PathExpander.ExpandFull(PathExpander.Arg(ctx, pid, a.Args, "exe"), ctx, pid);
            var template = PathExpander.Arg(ctx, pid, a.Args, "args", "-osint -url \"%1\"");
            var schemes = PathExpander.List(ctx, pid, a.Args, "schemes");
            if (schemes.Count == 0) schemes = new List<string> { "http", "https", "ftp" };

            if (string.IsNullOrWhiteSpace(exe)) return Fail("browser.default 缺少 exe");
            if (!System.IO.File.Exists(exe)) return Fail($"浏览器不存在：{exe}");

            try
            {
                var progId = PathExpander.Arg(ctx, pid, a.Args, "progId", "FirefoxURL");
                var cmd = $"\"{exe}\" {template}".Trim();

                var progKey = @"Software\Classes\" + progId;
                ctx.Registry.EnsureKey(Hive.HKCU, progKey);
                ctx.Registry.SetDefault(Hive.HKCU, progKey, "Firefox URL");
                ctx.Registry.SetString(Hive.HKCU, progKey, "URL Protocol", string.Empty);
                ctx.Registry.SetDefault(Hive.HKCU, progKey + @"\DefaultIcon", exe + ",0");
                ctx.Registry.SetDefault(Hive.HKCU, progKey + @"\shell\open\command", cmd);

                int n = 0;
                foreach (var scheme in schemes)
                {
                    var s = scheme.Trim().TrimEnd(':').ToLowerInvariant();
                    if (s.Length == 0) continue;

                    var classesKey = @"Software\Classes\" + s;
                    ctx.Registry.EnsureKey(Hive.HKCU, classesKey);
                    ctx.Registry.SetDefault(Hive.HKCU, classesKey, progId);
                    ctx.Registry.SetString(Hive.HKCU, classesKey, "URL Protocol", string.Empty);
                    ctx.Registry.SetDefault(Hive.HKCU, classesKey + @"\shell\open\command", cmd);

                    // Win7 没有 UserChoice 的哈希校验，直接写就生效
                    var choice = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\"
                                 + s + @"\UserChoice";
                    ctx.Registry.EnsureKey(Hive.HKCU, choice);
                    ctx.Registry.SetString(Hive.HKCU, choice, "Progid", progId);
                    n++;
                }

                ctx.Shell.NotifyChanged();
                return Done($"{string.Join("/", schemes)} 已指向 {System.IO.Path.GetFileName(exe)}（{n} 个协议）");
            }
            catch (Exception ex) { return Fail($"设置默认浏览器失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- env.set

        /// <summary>
        /// 环境变量。args：name（必填）、value（必填）、scope（user|machine，默认 user）。
        /// 写完后广播 WM_SETTINGCHANGE，否则已经打开的 explorer 和新启动的进程读不到。
        /// </summary>
        public static Task<ActionResult> SetEnv(
            PlannedAction a, IContext ctx, string pid, CancellationToken ct)
        {
            var name  = PathExpander.Arg(ctx, pid, a.Args, "name");
            var value = PathExpander.Arg(ctx, pid, a.Args, "value") ?? string.Empty;
            var scope = (PathExpander.Arg(ctx, pid, a.Args, "scope", "user") ?? "user").ToLowerInvariant();

            if (string.IsNullOrWhiteSpace(name)) return Fail("env.set 缺少 name");

            var hive = scope == "machine" ? Hive.HKLM : Hive.HKCU;
            const string envKey = @"Environment";

            var envGate = CheckHiveWrite(hive, ctx, pid, "写入环境变量到");
            if (envGate != null) return envGate;

            try
            {
                if (scope == "machine" && !ctx.IsElevated)
                    return Fail("写系统级环境变量需要管理员权限");

                var cur = ctx.Registry.GetString(hive, envKey, name, null);
                if (string.Equals(cur, value, StringComparison.Ordinal))
                    return Skip($"{name} 已经是 {value}");

                if (!ctx.Registry.SetExpandString(hive, envKey, name, value))
                    return Fail($"写入失败：{name}");

                BroadcastSettingChange();
                return Done($"{name} = {value}（{scope}）");
            }
            catch (Exception ex) { return Fail($"设置环境变量失败：{ex.Message}", ex); }
        }

        // ---------------------------------------------------------------- 内部

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
            uint flags, uint timeout, out UIntPtr result);

        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);

        private static void BroadcastSettingChange()
        {
            try
            {
                SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero,
                    "Environment", SMTO_ABORTIFHUNG, 1000, out _);
            }
            catch { /* 广播失败不影响变量已经写进注册表这一事实 */ }
        }

        private static Hive ArgHive(IContext ctx, string pid,
                                    Dictionary<string, object> args, string key)
        {
            var s = (PathExpander.Arg(ctx, pid, args, key, "HKCU") ?? "HKCU").Trim().ToUpperInvariant();
            switch (s)
            {
                case "HKCU": case "HKEY_CURRENT_USER":  return Hive.HKCU;
                case "HKLM": case "HKEY_LOCAL_MACHINE": return Hive.HKLM;
                case "HKCR": case "HKEY_CLASSES_ROOT":  return Hive.HKCR;
                case "HKU":  case "HKEY_USERS":         return Hive.HKU;
                case "HKCC": case "HKEY_CURRENT_CONFIG": return Hive.HKCC;
                default: return Hive.HKCU;
            }
        }

        private static Task<ActionResult> Done(string msg) => Task.FromResult(ActionResult.Success(msg));
        private static Task<ActionResult> Skip(string msg) => Task.FromResult(ActionResult.Skip(msg));
        private static Task<ActionResult> Fail(string msg, Exception ex = null)
            => Task.FromResult(ActionResult.Fail(msg, ex));
    }
}
