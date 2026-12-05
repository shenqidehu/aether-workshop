using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Aether.Capabilities.Archive;
using Aether.Capabilities.Crypto;
using Aether.Foundation;

namespace Aether.Capabilities.Update
{
    /// <summary>
    /// data\update\update.json —— 一次本体更新的计划与状态。
    /// 由 UpdateService 侧写好，update.cmd 执行时不动它，重启后由
    /// <see cref="PackageInstaller.CleanupAfterUpdate"/> 读取并决定清理 / 提示回滚。
    /// </summary>
    public sealed class UpdatePlan
    {
        public int Schema { get; set; } = 1;

        public string FromVer { get; set; }
        public string ToVer { get; set; }

        /// <summary>新版本 payload 目录。</summary>
        public string PayloadDir { get; set; }

        /// <summary>下载的原始 zip（留档用，清理时可整个删掉）。</summary>
        public string PkgZip { get; set; }

        /// <summary>替换前备份目录 data\update\backup\&lt;fromVer&gt;。</summary>
        public string RollbackDir { get; set; }

        public string CreatedAt { get; set; }

        /// <summary>staged / replaced / rolledback。update.cmd 跑完由结果标记体现。</summary>
        public string Status { get; set; } = "staged";
    }

    /// <summary>启动时清理的结果，供日志与界面提示。</summary>
    public sealed class UpdateCleanupResult
    {
        /// <summary>磁盘上是否留有 update.json（即上次有更新动作）。</summary>
        public bool HadPending { get; set; }

        /// <summary>上次更新是否成功（update.cmd 结果标记为 ok）。</summary>
        public bool Applied { get; set; }

        public string FromVer { get; set; }
        public string ToVer { get; set; }
        public bool StagingRemoved { get; set; }
        public bool BackupRemoved { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// 本体更新的落盘与目录替换（docs/11 §6.2）。
    ///
    /// 分工：
    ///   本类负责  staging 布局（staging\&lt;ver&gt;\pkg.zip → payload\）、校验 payload、
    ///             写 update.json、以及「备份 / 恢复 / 清理」这三件需要真实文件系统操作的事
    ///   update.cmd 负责 等主程序退出 → robocopy 替换 → 失败回滚 → 起新版本
    ///
    /// 为什么替换不在这里做：正在运行的 exe 无法覆盖自身（这是 Windows 的文件锁，
    /// 不是权限问题），必须由外部进程在宿主退出后动手。docs/11 §6.1 已固定该结论。
    ///
    /// data\ 在替换与备份里都被 /XD 排除：它是目标机 D 盘上的运行态数据
    /// （配置、日志、壁纸、模块的 .installed.json），不随包分发，也不能被 /MIR 清掉。
    /// </summary>
    public sealed class PackageInstaller
    {
        /// <summary>data\update 根。</summary>
        public static string UpdateRoot => Path.Combine(AppPaths.Data, "update");

        /// <summary>staging\&lt;ver&gt;（一版一个目录，pkg.zip 与 payload 都在里面）。</summary>
        public static string StagingDir(string ver) => Path.Combine(UpdateRoot, "staging", SafeName(ver));

        /// <summary>staging\&lt;ver&gt;\payload —— 解开后的新版本。</summary>
        public static string PayloadDir(string ver) => Path.Combine(StagingDir(ver), "payload");

        /// <summary>backup\&lt;fromVer&gt; —— 替换前的整目录快照。</summary>
        public static string BackupDir(string fromVer) => Path.Combine(UpdateRoot, "backup", SafeName(fromVer));

        public static string PlanPath => Path.Combine(UpdateRoot, "update.json");

        /// <summary>update.cmd 写在 update 根下（在 data\ 里，故不会被 /MIR 替换掉）。</summary>
        public static string ScriptPath => Path.Combine(UpdateRoot, UpdateScript.FileName);

        /// <summary>update.cmd 写的结果标记：ok / rollback / timeout / nopayload / backupfail。</summary>
        public static string ResultPath => Path.Combine(UpdateRoot, "last-result.txt");

        private readonly ILogSink _log;
        private readonly ArchiveService _archive;
        private readonly CryptoService _crypto;

        public PackageInstaller(ILogSink log = null, ArchiveService archive = null,
                                CryptoService crypto = null)
        {
            _log = log ?? NullLogSink.Instance;
            _archive = archive ?? new ArchiveService(_log);
            _crypto = crypto ?? new CryptoService(_log);
        }

        // ---------------------------------------------------------------- staging

        /// <summary>
        /// 把 pkg.zip 解到 payload\。zip 里若带一层外层目录（发布包是
        /// aether-workshop-v0.6.0-win7-x64/…）会剥掉，payload 里直接是 exe。
        /// </summary>
        public bool PreparePayload(string zipPath, string payloadDir, bool stripTopLevel = true)
        {
            if (!File.Exists(zipPath))
            {
                _log.Warn($"更新包不存在：{zipPath}");
                return false;
            }

            try
            {
                if (Directory.Exists(payloadDir)) Directory.Delete(payloadDir, true);
                Directory.CreateDirectory(payloadDir);
            }
            catch (Exception ex)
            {
                _log.Error($"清理 payload 目录失败：{payloadDir} — {ex.Message}", ex);
                return false;
            }

            var n = _archive.ExtractZip(zipPath, payloadDir, null, stripTopLevel);
            if (n <= 0)
            {
                _log.Warn($"解压 0 个文件：{Path.GetFileName(zipPath)}");
                return false;
            }

            var verify = VerifyPayload(payloadDir);
            if (!verify.Ok) _log.Warn("payload 校验未通过：" + verify.Message);
            return verify.Ok;
        }

        /// <summary>
        /// payload 是不是一个能跑的本体包：必须有 exe 与核心 dll，
        /// 且不能夹带 data\（运行态数据不随包分发）。
        /// </summary>
        public VerifyResult VerifyPayload(string payloadDir)
        {
            var result = new VerifyResult();

            if (string.IsNullOrWhiteSpace(payloadDir) || !Directory.Exists(payloadDir))
            {
                result.Message = "payload 目录不存在";
                return result;
            }

            if (File.Exists(Path.Combine(payloadDir, "data")))
            {
                result.Message = "payload 里混进了 data 文件";
                return result;
            }

            if (Directory.Exists(Path.Combine(payloadDir, "data")))
            {
                result.Message = "payload 里混进了 data\\ 目录（运行态数据不随包分发）";
                return result;
            }

            var required = new[] { "SWToolbox.exe", "Aether.Core.dll", "Aether.Foundation.dll" };
            var missing = new List<string>();
            foreach (var f in required)
            {
                if (!File.Exists(Path.Combine(payloadDir, f))) missing.Add(f);
            }

            if (missing.Count > 0)
            {
                result.Message = "payload 缺少关键文件：" + string.Join("、", missing);
                return result;
            }

            var files = Directory.GetFiles(payloadDir, "*", SearchOption.AllDirectories).Length;
            result.Ok = true;
            result.Message = $"payload 完整（{files} 个文件）";
            return result;
        }

        // ---------------------------------------------------------------- 计划

        public bool WritePlan(UpdatePlan plan)
        {
            if (plan == null) return false;
            if (string.IsNullOrWhiteSpace(plan.CreatedAt))
                plan.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            return Json.SaveFile(PlanPath, plan);
        }

        public UpdatePlan ReadPlan() => Json.LoadFile<UpdatePlan>(PlanPath, null);

        /// <summary>读 update.cmd 写下的结果标记。没有文件返回空串。</summary>
        public static string ReadResultMarker()
        {
            try
            {
                if (!File.Exists(ResultPath)) return string.Empty;
                return File.ReadAllText(ResultPath).Trim().ToLowerInvariant();
            }
            catch { return string.Empty; }
        }

        // ---------------------------------------------------------------- 备份 / 恢复

        /// <summary>
        /// 替换前把当前安装目录镜像备份到 data\update\backup\&lt;fromVer&gt;。
        /// data\ 被排除：备份它既占空间，回滚时还会把用户配置覆盖回旧值。
        /// </summary>
        public bool BackupCurrent(string fromVer)
        {
            var dest = BackupDir(fromVer);
            return MirrorCopy(AppPaths.Root, dest, "备份", out _);
        }

        /// <summary>从备份反向镜像回安装目录（手动回滚 / 诊断用）。</summary>
        public bool RestoreFromBackup(string fromVer)
        {
            var src = BackupDir(fromVer);
            if (!Directory.Exists(src))
            {
                _log.Warn($"备份不存在，无法回滚：{src}");
                return false;
            }
            return MirrorCopy(src, AppPaths.Root, "回滚", out _);
        }

        private bool MirrorCopy(string source, string dest, string what, out int exitCode)
        {
            exitCode = RunRobocopy(source, dest, excludeData: true);
            if (exitCode >= 8)
            {
                _log.Error($"{what}失败（robocopy 退出码 {exitCode}）：{source} → {dest}");
                return false;
            }

            _log.Info($"{what}完成（robocopy 退出码 {exitCode}）：{AppPaths.Relativize(dest)}");
            return true;
        }

        /// <summary>
        /// 调 robocopy /MIR。data\ 用两种写法一起排除（绝对路径 + 名字），
        /// 因为 /XD 匹配的是目录路径也匹配目录名，写全了两边都不漏。
        /// 退出码：0-7 成功（3 = 有文件复制 + 有旧文件被删），≥8 失败。
        /// </summary>
        public static int RunRobocopy(string source, string dest, bool excludeData = true,
                                      int timeoutSeconds = 900)
        {
            var args = new StringBuilder();
            args.Append('"').Append(source).Append("\" \"");
            args.Append(dest).Append("\" /MIR /R:1 /W:1 /NFL /NDL /NJH /NJS /NP");

            if (excludeData)
            {
                args.Append(" /XD \"").Append(Path.Combine(AppPaths.Root, "data")).Append('"');
                args.Append(" /XD data");
            }

            try
            {
                if (!Directory.Exists(dest)) Directory.CreateDirectory(dest);

                // 注意：这里必须写全 System.Diagnostics.Process ——
                // 本程序集里有个 Aether.Capabilities.Process 命名空间，不加限定会被它截走。
                using var p = System.Diagnostics.Process.Start(new ProcessStartInfo
                {
                    FileName = "robocopy.exe",
                    Arguments = args.ToString(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = AppPaths.Root
                });

                if (p == null) return 16;

                if (!p.WaitForExit(timeoutSeconds * 1000))
                {
                    try { p.Kill(); } catch { }
                    return 16;
                }
                try { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); } catch { }
                return p.ExitCode;
            }
            catch (Exception)
            {
                return 16;
            }
        }

        // ---------------------------------------------------------------- 启动清理

        /// <summary>
        /// 启动时读 data\update\update.json + last-result.txt：
        ///   成功（ok）      → 清 staging 与 backup，删 update.json / update.cmd / 结果标记
        ///   回滚（rollback）→ 保留 backup 供人工检查，只清 staging
        ///   其它 / 无标记   → 上次更新没跑完，保留现场，提示用户
        ///
        /// 必须在任何模块加载之后无所谓（它只动 data\update\ 与 modules\ 无关），
        /// 实际调用点在 AppHost 的模块替换之后、接口构造之前。
        /// </summary>
        public UpdateCleanupResult CleanupAfterUpdate()
        {
            var result = new UpdateCleanupResult();
            var plan = ReadPlan();

            if (plan == null)
            {
                // 没有 update.json：可能是首次运行，也可能是已经清理过
                if (File.Exists(ResultPath) || File.Exists(ScriptPath))
                {
                    // 有残留但没有计划 —— 只删脚本与标记，不动 backup（怕误删别人的东西）
                    TryDeleteFile(ResultPath);
                    TryDeleteFile(ScriptPath);
                    result.Message = "清理了上次更新残留的脚本与标记（无 update.json）";
                }
                return result;
            }

            result.HadPending = true;
            result.FromVer = plan.FromVer;
            result.ToVer = plan.ToVer;

            var marker = ReadResultMarker();

            if (string.Equals(marker, "ok", StringComparison.OrdinalIgnoreCase))
            {
                result.Applied = true;
                result.StagingRemoved = TryDeleteTree(Path.Combine(UpdateRoot, "staging"));
                result.BackupRemoved = TryDeleteTree(Path.Combine(UpdateRoot, "backup"));
                TryDeleteFile(ScriptPath);
                TryDeleteFile(PlanPath);
                TryDeleteFile(ResultPath);
                result.Message = $"更新已完成：{plan.FromVer} → {plan.ToVer}，staging 与 backup 已清理";
                _log.Info(result.Message);
                return result;
            }

            if (string.Equals(marker, "rollback", StringComparison.OrdinalIgnoreCase))
            {
                result.Applied = false;
                result.StagingRemoved = TryDeleteTree(Path.Combine(UpdateRoot, "staging"));
                TryDeleteFile(ScriptPath);
                TryDeleteFile(PlanPath);
                TryDeleteFile(ResultPath);
                result.Message = $"更新失败并已回滚到 {plan.FromVer}；备份保留在 " +
                                 AppPaths.Relativize(BackupDir(plan.FromVer));
                _log.Warn(result.Message);
                return result;
            }

            // 无标记 / timeout / nopayload / backupfail：更新没落地
            result.Applied = false;
            result.Message = string.IsNullOrEmpty(marker)
                ? $"上次更新（{plan.FromVer} → {plan.ToVer}）没有执行完，现场保留在 data\\update\\"
                : $"上次更新未成功（{marker}），现场保留在 data\\update\\";
            _log.Warn(result.Message);
            return result;
        }

        // ---------------------------------------------------------------- 小工具

        private static string SafeName(string ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return "unknown";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(ver.Length);
            foreach (var ch in ver.Trim())
                sb.Append(Array.IndexOf(bad, ch) >= 0 ? '_' : ch);
            return sb.ToString();
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) { File.Delete(path); return true; }
                return false;
            }
            catch { return false; }
        }

        private static bool TryDeleteTree(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return false;
                Directory.Delete(path, true);
                return true;
            }
            catch { return false; }
        }
    }
}
