using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
        public bool Ok => Remaining == 0;
    }

    /// <summary>
    /// 进程能力。
    ///
    /// 结束 360 这类带自保护的进程时，单一手段不够，必须多级降级：
    ///   L1 Process.Kill()  →  L2 taskkill /f /t  →  L3 sc stop 服务  →  L4 引导用户
    /// 见 docs §8.2。
    /// </summary>
    public sealed class ProcessService
    {
        private readonly ILogSink _log;

        public ProcessService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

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
