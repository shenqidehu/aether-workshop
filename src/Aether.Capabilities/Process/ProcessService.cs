using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using Aether.Capabilities.Registry;
using Aether.Foundation;

namespace Aether.Capabilities.Process
{
    public sealed class ProcessInfo
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public long WorkingSetMB { get; set; }
        public override string ToString() => $"{Name}({Id})";
    }

    public sealed class KillResult
    {
        public string Name { get; set; }
        public int Found { get; set; }
        public int Killed { get; set; }
        public int Remaining { get; set; }
        public string Method { get; set; }
        public string Message { get; set; }

        /// <summary>W7：被权限闸门拒绝（不是"没找到"，也不是"被自保护拦住"）。</summary>
        public bool Denied { get; set; }

        public bool Ok => Remaining == 0 && !Denied;
    }

    /// <summary>
    /// 安全软件自保护状态。
    ///
    /// v0.6 新增。当前只覆盖 360 的已知候选分支，键路径**待真机取样确认**
    /// （tools/probe-360.ps1）。读不到就返回 <see cref="Known"/> = false，
    /// 由上层把「未知」如实说出来，不许猜成「已关闭」。
    /// </summary>
    public sealed class SelfProtectionState
    {
        /// <summary>是否装了这个安全软件（注册表分支存在即算）。</summary>
        public bool Installed { get; set; }

        /// <summary>是否读到了确定的开关值。false 表示键路径未确认。</summary>
        public bool Known { get; set; }

        /// <summary>开关是否开启（<see cref="Known"/> 为 false 时无意义）。</summary>
        public bool Enabled { get; set; }

        /// <summary>命中的注册表键路径，便于日志与取样核对。</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>产品版本号，读不到留空。</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>防护驱动服务是否在跑（间接证据：驱动在跑说明防护是活的）。</summary>
        public bool DriverRunning { get; set; }

        /// <summary>解析不出来的原因，给界面直接用。</summary>
        public string Note { get; set; } = string.Empty;

        public string Describe()
        {
            if (!Installed) return "未安装";
            if (Known) return Enabled ? "自保护已开启" : "自保护已关闭";
            return DriverRunning ? "自保护状态未知（防护驱动在运行）" : "自保护状态未知";
        }

        public override string ToString() => Describe();
    }

    /// <summary>
    /// 进程能力。
    ///
    /// 结束 360 这类带自保护的进程时，单一手段不够，必须多级降级：
    ///   L1 Process.Kill()  →  L2 taskkill /f /t  →  L3 sc stop 服务  →  L4 引导用户
    /// 见 docs §8.2。
    ///
    /// v0.6 追加三个「压制」方法（<see cref="SetServiceStartMode"/>、
    /// <see cref="SuppressViaIfeo"/>、<see cref="QuerySelfProtection"/>）：
    /// 它们不杀进程，只改"下次开机怎么启动"，见 docs/11 §2.2 的 B/D 层。
    /// </summary>
    public sealed class ProcessService
    {
        private readonly ILogSink _log;
        private RegistryService _registry;

        public ProcessService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        /// <summary>压制类方法与自保护探测要读写注册表，这里自带一个实例，不改变构造签名。</summary>
        private RegistryService Registry => _registry ??= new RegistryService(_log);

        // ---------------------------------------------------------------- 枚举

        public List<ProcessInfo> Find(params string[] names)
        {
            var list = new List<ProcessInfo>();
            if (names == null || names.Length == 0) return list;

            var set = new HashSet<string>(
                names.Where(n => !string.IsNullOrWhiteSpace(n))
                     .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                  ? n.Substring(0, n.Length - 4) : n),
                StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        if (!set.Contains(p.ProcessName)) continue;
                        var info = new ProcessInfo
                        {
                            Id = p.Id,
                            Name = p.ProcessName + ".exe",
                            WorkingSetMB = p.WorkingSet64 / (1024 * 1024)
                        };
                        try { info.Path = p.MainModule?.FileName; } catch { }
                        list.Add(info);
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch (Exception ex)
            {
                _log.Warn("枚举进程失败：" + ex.Message);
            }

            return list;
        }

        public bool IsRunning(string name)
        {
            var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? name.Substring(0, name.Length - 4) : name;
            try { return System.Diagnostics.Process.GetProcessesByName(n).Length > 0; }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 结束

        /// <summary>
        /// 结束指定名字的所有进程。返回每个名字的结果。
        /// </summary>
        public List<KillResult> KillAll(IEnumerable<string> names, int retries = 2)
        {
            var results = new List<KillResult>();
            if (names == null) return results;

            foreach (var raw in names)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                results.Add(KillOne(raw, retries));
            }
            return results;
        }

        public KillResult KillOne(string name, int retries = 2)
        {
            var res = new KillResult { Name = name };

            // W7：能力层权限断言。proc.kill 指令已有指令级闸门，
            // 这里兜的是 native 协议直接调 ctx.Processes 的路径。
            var denyReason = PermissionGuard.DeniedReason(PermissionNames.ProcessKill, $"结束进程 {name}");
            if (denyReason != null)
            {
                _log.Warn(denyReason);
                res.Denied = true;
                res.Method = "denied";
                res.Message = denyReason;
                return res;
            }

            var found = Find(name);
            res.Found = found.Count;

            if (found.Count == 0)
            {
                res.Remaining = 0;
                res.Method = "none";
                res.Message = "未运行";
                return res;
            }

            // L1: 直接 Kill
            foreach (var p in found)
            {
                try
                {
                    using var proc = System.Diagnostics.Process.GetProcessById(p.Id);
                    proc.Kill();
                    proc.WaitForExit(2000);
                    res.Killed++;
                }
                catch (Exception ex)
                {
                    _log.Debug($"L1 Kill 失败 {p.Name}({p.Id}): {ex.Message}");
                }
            }
            res.Method = "Process.Kill";

            // L2: taskkill 进程树
            if (Find(name).Count > 0)
            {
                for (int i = 0; i < Math.Max(1, retries); i++)
                {
                    TryTaskKill(name, true);
                    Thread.Sleep(400);
                    if (Find(name).Count == 0) break;
                }
                res.Method = "taskkill /f /t";
            }

            // L3: 停服务（360 的防护驱动）
            if (Find(name).Count > 0)
            {
                foreach (var svc in GuessServices(name))
                {
                    StopService(svc);
                }
                res.Method = "sc stop";
            }

            var left = Find(name);
            res.Remaining = left.Count;
            res.Killed = res.Found - res.Remaining;

            if (res.Ok)
            {
                res.Message = $"已结束 {res.Killed} 个";
                _log.Info($"结束进程 {name}：{res.Message}（{res.Method}）");
            }
            else
            {
                res.Message = $"仍有 {res.Remaining} 个在运行，可能被自保护拦截";
                _log.Warn($"结束进程 {name} 未完成：{res.Message}");
            }

            return res;
        }

        private void TryTaskKill(string name, bool tree)
        {
            try
            {
                var exe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
                var args = tree ? $"/f /t /im \"{exe}\"" : $"/f /im \"{exe}\"";
                var psi = new ProcessStartInfo("taskkill", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                p?.WaitForExit(5000);
            }
            catch (Exception ex)
            {
                _log.Debug($"taskkill 失败：{ex.Message}");
            }
        }

        private static IEnumerable<string> GuessServices(string procName)
        {
            var n = procName.ToLowerInvariant().Replace(".exe", "");
            if (n.StartsWith("360") || n.Contains("zhudongfangyu") || n.Contains("qhsafe") || n.Contains("qhactivedefense"))
            {
                return new[] { "360rp", "ZhuDongFangYu", "360sd", "QHActiveDefense" };
            }
            return Array.Empty<string>();
        }

        // ---------------------------------------------------------------- 服务

        public bool StopService(string serviceName)
        {
            if (!PermissionGuard.Allow(PermissionNames.ServiceStop, $"停止服务 {serviceName}", _log))
                return false;

            try
            {
                var psi = new ProcessStartInfo("sc", $"stop \"{serviceName}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                p?.WaitForExit(8000);
                var ok = p != null && p.ExitCode == 0;
                if (ok) _log.Info($"已停止服务：{serviceName}");
                else _log.Debug($"停止服务失败：{serviceName}（可能不存在或已被保护）");
                return ok;
            }
            catch (Exception ex)
            {
                _log.Debug($"sc stop {serviceName} 异常：{ex.Message}");
                return false;
            }
        }

        public string GetServiceState(string serviceName)
        {
            try
            {
                var psi = new ProcessStartInfo("sc", $"query \"{serviceName}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p == null) return null;
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);

                if (output.Contains("RUNNING")) return "RUNNING";
                if (output.Contains("STOPPED")) return "STOPPED";
                if (output.Contains("1060")) return "NOT_FOUND";
                return "UNKNOWN";
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- 压制（v0.6）

        /// <summary>
        /// 改服务的启动方式。mode 可传 <c>"4"</c> / <c>"disabled"</c> / <c>"demand"</c> /
        /// <c>"auto"</c> / <c>"boot"</c> / <c>"system"</c>。<c>4</c> = 禁用。
        ///
        /// 两条腿都走，任一条成功即返回 true：
        ///   1. <c>sc config &lt;name&gt; start= &lt;keyword&gt;</c> —— 走 SCM，立即生效
        ///   2. 直接写 <c>HKLM\SYSTEM\CurrentControlSet\Services\&lt;name&gt;\Start</c>
        ///      —— SCM 被自保护拒绝时的退路，下次开机生效
        ///
        /// 服务不存在时两条都失败（不是异常）。
        /// </summary>
        public bool SetServiceStartMode(string name, string mode)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;

            // W7：改服务启动方式属于"服务控制"，与 sc stop 同一门权限。
            if (!PermissionGuard.Allow(PermissionNames.ServiceStop,
                    $"改服务 {name} 的启动方式为 {mode}", _log))
                return false;

            var numeric = ParseStartValue(mode, out var keyword);

            var scOk = RunTool("sc", $"config \"{name}\" start= {keyword}", 6000, out var scOut);
            if (scOk) _log.Info($"服务 {name} 启动方式已改为 {keyword}（sc config）");

            var regOk = false;
            if (numeric >= 0)
            {
                try
                {
                    regOk = Registry.SetInt(
                        Hive.HKLM,
                        @"SYSTEM\CurrentControlSet\Services\" + name.Trim(),
                        "Start", numeric);
                    if (regOk) _log.Info($"服务 {name} 的 Start 已写为 {numeric}（注册表，重启后生效）");
                }
                catch (Exception ex)
                {
                    _log.Debug($"写服务注册表失败 {name}：{ex.Message}");
                }
            }

            if (!scOk && !regOk)
            {
                _log.Warn($"服务 {name} 启动方式改动失败（可能不存在或被自保护拒绝）" +
                          (string.IsNullOrWhiteSpace(scOut) ? "" : "：" + scOut.Trim()));
            }
            return scOk || regOk;
        }

        /// <summary>
        /// IFEO（Image File Execution Options）<c>Debugger</c> 重定向。
        ///
        /// 写 <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\&lt;exe&gt;</c>
        /// 的 <c>Debugger</c>：目标映像一启动就被换成 debugger 指定的程序。
        /// 选 <c>systray.exe</c> 是"启动了但立刻退出"的效果，不留下长期进程。
        ///
        /// x64 系统上 <c>HKLM\SOFTWARE</c> 对 32 位进程会被重定向，而 360 大部分组件是 32 位，
        /// 所以同一份键在 <c>WOW6432Node</c> 下再写一次（第二份失败不影响返回值）。
        /// </summary>
        public bool SuppressViaIfeo(string exe, string debugger)
        {
            var image = (exe ?? string.Empty).Trim();
            if (image.Length == 0) return false;
            if (!image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) image += ".exe";

            // W7：IFEO 键在 HKLM\SOFTWARE 下，按"修改系统注册表"判权限。
            if (!PermissionGuard.Allow(PermissionNames.RegistryWriteHklm,
                    $"写 IFEO 压制 {image}", _log))
                return false;

            var dbg = string.IsNullOrWhiteSpace(debugger)
                ? @"%SystemRoot%\System32\systray.exe"
                : debugger.Trim();

            bool Ok(string prefix)
            {
                var key = prefix + @"\Image File Execution Options\" + image;
                try
                {
                    if (!Registry.EnsureKey(Hive.HKLM, key)) return false;
                    return Registry.SetString(Hive.HKLM, key, "Debugger", dbg);
                }
                catch (Exception ex)
                {
                    _log.Debug($"写 IFEO 失败 {key}：{ex.Message}");
                    return false;
                }
            }

            var native = Ok(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var wow = Ok(@"SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion");

            if (native || wow)
                _log.Info($"IFEO 已压制 {image} → {dbg}（重启后生效）");
            else
                _log.Warn($"IFEO 压制 {image} 失败（可能没有 HKLM 写权限）");

            return native || wow;
        }

        /// <summary>
        /// 读安全软件的自保护状态。
        ///
        /// ⚠ 键路径**待真机取样确认**：360 的自保护开关随版本变化，
        /// 这里只是按已知候选逐个探测，命中就返回确定值，全不命中返回
        /// <see cref="SelfProtectionState.Known"/> = false。调用方必须把「未知」
        /// 如实展示，不许把未知当成关闭。
        /// </summary>
        public SelfProtectionState QuerySelfProtection()
        {
            var st = new SelfProtectionState
            {
                DriverRunning = IsServiceRunning("360rp")
                                || IsServiceRunning("ZhuDongFangYu")
                                || IsServiceRunning("QHActiveDefense")
            };

            var branches = new[]
            {
                @"SOFTWARE\360Safe\safemon",
                @"SOFTWARE\WOW6432Node\360Safe\safemon",
                @"SOFTWARE\360Safe",
                @"SOFTWARE\WOW6432Node\360Safe"
            };
            var switches = new[] { "SelfProtect", "SelfProtection", "Protect", "SafeMonitor", "SelfDefence", "SelfDefense" };
            var versions = new[] { "Version", "DisplayVersion", "ver" };

            foreach (var branch in branches)
            {
                bool exists;
                try { exists = Registry.KeyExists(Hive.HKLM, branch); }
                catch { continue; }
                if (!exists) continue;

                st.Installed = true;

                if (string.IsNullOrWhiteSpace(st.Version))
                {
                    foreach (var vn in versions)
                    {
                        try
                        {
                            var v = Registry.GetString(Hive.HKLM, branch, vn, null);
                            if (!string.IsNullOrWhiteSpace(v)) { st.Version = v; break; }
                        }
                        catch { }
                    }
                }

                if (st.Known) continue;

                foreach (var vn in switches)
                {
                    try
                    {
                        if (!Registry.ValueExists(Hive.HKLM, branch, vn)) continue;
                        st.Enabled = ToSwitch(Registry.Read(Hive.HKLM, branch, vn));
                        st.Known = true;
                        st.Source = branch + "\\" + vn;
                        break;
                    }
                    catch { }
                }
            }

            if (!st.Installed)
            {
                st.Note = "未找到 360 的注册表分支";
                return st;
            }

            if (!st.Known)
                st.Note = "自保护开关的键路径待取样确认（跑 tools/probe-360.ps1）";

            return st;
        }

        private bool IsServiceRunning(string serviceName)
        {
            try { return string.Equals(GetServiceState(serviceName), "RUNNING", StringComparison.Ordinal); }
            catch { return false; }
        }

        private static int ParseStartValue(string mode, out string keyword)
        {
            switch ((mode ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "0": case "boot": keyword = "boot"; return 0;
                case "1": case "system": keyword = "system"; return 1;
                case "2": case "auto": case "automatic": keyword = "auto"; return 2;
                case "3": case "demand": case "manual": keyword = "demand"; return 3;
                case "4": case "disable": case "disabled": keyword = "disabled"; return 4;
                default: keyword = "demand"; return -1;
            }
        }

        private static bool ToSwitch(object raw)
        {
            if (raw == null) return false;
            if (raw is int i) return i != 0;
            if (raw is long l) return l != 0;
            var s = Convert.ToString(raw)?.Trim() ?? string.Empty;
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(s, "on", StringComparison.OrdinalIgnoreCase)
                   || s == "开";
        }

        /// <summary>跑一个外部命令（sc / schtasks），成功判定只看 exit code。</summary>
        private bool RunTool(string exe, string args, int timeoutMs, out string output)
        {
            output = string.Empty;
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p == null) return false;

                var sb = new StringBuilder();
                sb.Append(p.StandardOutput.ReadToEnd());
                var err = p.StandardError.ReadToEnd();
                if (!string.IsNullOrWhiteSpace(err)) sb.Append(err);

                if (!p.WaitForExit(Math.Max(1000, timeoutMs)))
                {
                    try { p.Kill(); } catch { }
                    return false;
                }

                output = sb.ToString();
                return p.ExitCode == 0;
            }
            catch (Exception ex)
            {
                _log.Debug($"{exe} {args} 异常：{ex.Message}");
                return false;
            }
        }

        // ---------------------------------------------------------------- 其它

        /// <summary>等进程退出，返回是否等到。</summary>
        public bool WaitForExit(string name, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!IsRunning(name)) return true;
                Thread.Sleep(200);
            }
            return !IsRunning(name);
        }

        /// <summary>当前是否管理员（结束受保护进程的前提）。</summary>
        public static bool IsElevated => Elevation.IsAdmin;
    }
}
