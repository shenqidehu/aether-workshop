using System;
using System.Collections.Generic;
using System.IO;
using Aether.Core.Logging;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Modules
{
    /// <summary>
    /// 模块目录的延迟替换安装器（docs/11 §7.4）。
    ///
    /// 为什么需要「延迟」：.NET 无法卸载 Assembly。modules\&lt;id&gt;\*.dll 一旦被
    /// <see cref="ProtocolManager"/>.Discover() 里的 Assembly.LoadFrom 加载，文件就被独占，
    /// 运行期改名 / 覆盖必然 IOException。所以更新拆成两半：
    ///
    ///   W6b（不在本批次）：下载 → 校验 sha256 → 解压到
    ///     data\update\staging\&lt;id&gt;\payload\，再写 data\update\pending.json
    ///   本类：下次启动、Discover() 之前，把 payload 换成正式目录
    ///
    /// 本批次是骨架：结构、日志、回滚都按 §7.4 实现，但不含下载与网络校验。
    /// 调用点只有一个，见 <c>Aether.Shell.AppHost.Create</c> 第 4.5 步。
    /// </summary>
    public static class ModuleInstaller
    {
        /// <summary>安装器自身版本，写进 .installed.json 便于审计。</summary>
        public static string InstallerVersion => "W6a";

        /// <summary>data\update —— 待办清单与（W6b 的）staging 所在目录。</summary>
        public static string UpdateRoot => Path.Combine(AppPaths.Data, "update");

        /// <summary>待办清单路径。结构见 <see cref="PendingUpdate"/>，与 docs/11 §7.4 一致。</summary>
        public static string PendingPath => Path.Combine(UpdateRoot, "pending.json");

        /// <summary>.old- 残留目录的时间戳后缀，集中一处方便识别。</summary>
        private const string OldSuffix = ".old-";

        // ------------------------------------------------------------------ ① 清理残留

        /// <summary>
        /// 清理 modules\&lt;id&gt;.old-* 残留。
        ///
        /// 残留只可能来自上一次启动：替换走到「已改名、尚未删 .old」这一步时进程被
        /// 强杀 / 断电 / 崩溃。那时 modules\&lt;id&gt; 已经是新版本，.old 是废料，直接删。
        /// 删不掉（被占用、只读）就留着下次再试，不阻断启动 —— 残留不影响功能。
        /// </summary>
        /// <returns>成功删除的目录数。</returns>
        public static int CleanupOld(LogService log = null)
        {
            var modules = AppPaths.Modules;
            if (!Directory.Exists(modules)) return 0;

            var removed = 0;
            foreach (var dir in Directory.GetDirectories(modules, "*" + OldSuffix + "*"))
            {
                var name = Path.GetFileName(dir);

                // 只认真实形状「<id>.old-<时间戳>」：<id> 非空，且不能让 .old- 出现在开头。
                // 这样用户自己建的怪目录不会被当成残留删掉。
                var at = name.LastIndexOf(OldSuffix, StringComparison.OrdinalIgnoreCase);
                if (at <= 0) continue;

                try
                {
                    Directory.Delete(dir, true);
                    removed++;
                    log?.Info($"已清理更新残留：{AppPaths.Relativize(dir)}");
                }
                catch (Exception ex)
                {
                    log?.Warn($"清理更新残留失败，下次启动再试：{AppPaths.Relativize(dir)} — {ex.Message}");
                }
            }
            return removed;
        }

        // ------------------------------------------------------------------ ② 套用待办

        /// <summary>
        /// 读 data\update\pending.json，逐个执行延迟替换：
        ///   modules\&lt;id&gt;            → modules\&lt;id&gt;.old-&lt;ts&gt;
        ///   payload                 → modules\&lt;id&gt;
        ///   成功：删 .old，写 .installed.json，从 pending 里移除
        ///   失败：反向改名回去，pending 条目标 failed 并保留原因（界面读它显示）
        ///
        /// 必须在 ProtocolManager.Discover() 之前调用：Discover 会 Assembly.LoadFrom 模块 dll，
        /// 之后文件就被锁住，任何改名都做不了。
        /// </summary>
        public static ApplyReport ApplyPending(LogService log = null)
        {
            var report = new ApplyReport();

            if (!File.Exists(PendingPath))
            {
                log?.Debug("没有待办的模块更新");
                return report;
            }

            var pending = Json.LoadFile<List<PendingUpdate>>(PendingPath, null);
            if (pending == null || pending.Count == 0)
            {
                // 空文件 / 解析不出 / 空数组：都视为「没有待办」，删掉避免每次启动都读坏文件
                log?.Warn($"pending.json 为空或无法解析，已忽略：{AppPaths.Relativize(PendingPath)}");
                TryDeleteFile(PendingPath);
                return report;
            }

            var remaining = new List<PendingUpdate>();

            foreach (var item in pending)
            {
                if (item == null) continue;

                // 上次已判失败的条目原样留档：不再重试（payload 可能已被清），
                // 让界面能继续显示「哪次更新没装成、为什么」。
                if (string.Equals(item.Status, PendingUpdate.StatusFailed, StringComparison.OrdinalIgnoreCase))
                {
                    remaining.Add(item);
                    continue;
                }

                if (!TryValidateId(item.Id, out var idProblem))
                {
                    MarkFailed(item, remaining, report, idProblem, log);
                    continue;
                }

                var target = Path.Combine(AppPaths.Modules, item.Id);

                // ① payload 目录必须存在且可信（在 data\ 之下，不含目录穿越）
                if (!TryResolvePayload(item.PayloadDir, out var payload, out var dirProblem))
                {
                    MarkFailed(item, remaining, report, dirProblem, log);
                    continue;
                }

                // ② payload\protocol.json 的 id 必须与条目一致（防止放错包）
                var payloadManifest = Json.LoadFile<ProtocolManifest>(
                    Path.Combine(payload, "protocol.json"), null);

                if (payloadManifest == null)
                {
                    MarkFailed(item, remaining, report,
                        "payload 缺少可解析的 protocol.json，疑似不完整", log);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(payloadManifest.Id) &&
                    !string.Equals(payloadManifest.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                {
                    MarkFailed(item, remaining, report,
                        $"payload 的清单 id 是 {payloadManifest.Id}，与待办 {item.Id} 不符", log);
                    continue;
                }

                // 版本不一致只告警：包里 version 与 pending 记录可能一个是 1.0 一个是 1.0.0，
                // 硬拦会把可用的更新挡在门外。id 对得上已经排除了「放错模块」这种致命错误。
                if (!string.IsNullOrWhiteSpace(item.ToVer) &&
                    !string.IsNullOrWhiteSpace(payloadManifest.Version) &&
                    !string.Equals(item.ToVer, payloadManifest.Version, StringComparison.OrdinalIgnoreCase))
                {
                    log?.Warn($"待办 {item.Id} 记录版本 {item.ToVer}，" +
                              $"但包里是 {payloadManifest.Version}，按包内版本安装");
                }

                // ③ 换目录（含失败回滚）
                if (!SwapDirectories(target, payload, out var swapError))
                {
                    MarkFailed(item, remaining, report, swapError, log);
                    continue;
                }

                // ④ 成功：写审计痕迹。source / sha256 以包内清单为准，
                //    pending 只记 id / 版本 / 时间（docs/11 §7.4 的字段就这些）。
                var source = payloadManifest.Update?.Source;
                var sha256 = payloadManifest.Update?.Sha256;
                var installedVersion = string.IsNullOrWhiteSpace(payloadManifest.Version)
                    ? item.ToVer
                    : payloadManifest.Version;

                WriteInstalledRecord(item.Id, source, sha256, installedVersion);

                report.Applied.Add(item.Id);
                log?.Info($"模块已更新：{item.Id} {item.FromVer} → {installedVersion}" +
                          (string.IsNullOrWhiteSpace(item.FromVer) ? string.Empty : $"（原 {item.FromVer}）"));
            }

            // ⑤ 回写 pending：还有失败留档就保留文件，否则删掉
            if (remaining.Count == 0) TryDeleteFile(PendingPath);
            else Json.SaveFile(PendingPath, remaining);

            return report;
        }

        // ------------------------------------------------------------------ ③ 审计记录

        /// <summary>
        /// 写 modules\&lt;id&gt;\.installed.json：这个模块哪来的、什么时候装的、
        /// 校验过没有、由哪个版本的安装器装的（docs/11 §7.3 的审计痕迹）。
        ///
        /// 手工塞进 modules\ 的模块没有这个文件 —— 这正是它存在的意义。
        /// </summary>
        public static bool WriteInstalledRecord(string id, string source, string sha256, string version)
        {
            if (!TryValidateId(id, out _)) return false;

            var dir = Path.Combine(AppPaths.Modules, id);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                return false;
            }

            var record = new InstalledRecord
            {
                Id = id,
                Version = version ?? string.Empty,
                Source = source ?? string.Empty,
                Sha256 = sha256 ?? string.Empty,
                InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Installer = InstallerVersion,
                ShellVersion = HostInfo.ShellVersionText
            };

            return Json.SaveFile(Path.Combine(dir, ".installed.json"), record);
        }

        // ------------------------------------------------------------------ 内部实现

        /// <summary>
        /// 目录换位：target → target.old-时间戳，payload → target。
        /// 任一步失败就反向改名回去，保证「要么全换、要么原样」。
        /// </summary>
        /// <param name="error">失败原因，成功时为 null。</param>
        private static bool SwapDirectories(string target, string payload, out string error)
        {
            error = null;

            // 时间戳精确到毫秒，同一秒内连续两次更新也不会撞名
            var old = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                      + OldSuffix + DateTime.Now.ToString("yyyyMMddHHmmssfff");

            var hadTarget = Directory.Exists(target);
            var movedAway = false;   // 旧目录是否已改名成 .old —— 回滚的前提
            var landed = false;      // payload 是否已经开始落到 target

            try
            {
                if (hadTarget)
                {
                    Directory.Move(target, old);
                    movedAway = true;
                }

                // 跨卷时 Directory.Move 会抛 IOException，用复制 + 删除兜底
                landed = true;
                MoveDirectory(payload, target);
                landed = false; // 已经成功换完，target 就是新版本，不能再当半成品删

                // 成功：删 .old。删不掉不算失败（下次启动 CleanupOld 会收），
                // 但要让用户知道磁盘上还留着旧目录。
                if (movedAway) TryDeleteDirectory(old, out _);

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;

                // 回滚分三种情况，判错就会误删原版 —— 这里必须按「旧目录动没动」分支：
                //   A. hadTarget 且！movedAway：改名的第一步就失败了，modules\<id> 还是原版，
                //      一个字都不能动，直接报错返回。
                //   B. ！hadTarget 且！movedAway：原本就没有旧目录，target 里是复制兜底的半成品，清掉。
                //   C. movedAway：旧目录在 .old 里，清掉半成品后把 .old 改回去。
                try
                {
                    if (!hadTarget && !movedAway)
                    {
                        TryDeleteDirectory(target, out _);
                    }
                    else if (movedAway)
                    {
                        if (landed) TryDeleteDirectory(target, out _);
                        if (Directory.Exists(old) && !Directory.Exists(target))
                        {
                            Directory.Move(old, target);
                            error += "；已回滚到原版本";
                        }
                    }
                }
                catch (Exception rollbackEx)
                {
                    // 回滚也失败了：这时 modules\ 里既没有正式目录也没有原名，
                    // 把 .old 的路径写进错误里，让界面能告诉用户去手工改名。
                    error += movedAway
                        ? $"；回滚失败（{rollbackEx.Message}），旧版本保留在 {AppPaths.Relativize(old)}"
                        : $"；清理半成品失败（{rollbackEx.Message}）";
                }

                return false;
            }
        }

        /// <summary>
        /// 移动目录。Directory.Move 只能同卷，payload 和 modules\ 都在 D 盘时直接成功；
        /// 万一用户把工具箱装在别的盘，退化成「递归复制 + 删源」。
        /// </summary>
        private static void MoveDirectory(string from, string to)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (IOException)
            {
                CopyDirectory(from, to);
                Directory.Delete(from, true);
            }
        }

        private static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
            }
            foreach (var dir in Directory.GetDirectories(from))
            {
                CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
            }
        }

        /// <summary>
        /// payloadDir 必须在 data\ 之下（docs/11 §7.4 的 staging 布局），
        /// 且解析后不能跑出这个范围 —— pending.json 是磁盘上的文件，
        /// 里面有 "../.." 就等于让一次更新去动任意目录。
        /// </summary>
        private static bool TryResolvePayload(string payloadDir, out string payload, out string error)
        {
            payload = null;
            error = null;

            if (string.IsNullOrWhiteSpace(payloadDir))
            {
                error = "payloadDir 为空";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(Path.IsPathRooted(payloadDir)
                    ? payloadDir
                    : Path.Combine(AppPaths.Root, payloadDir));
            }
            catch (Exception ex)
            {
                error = "payloadDir 非法：" + ex.Message;
                return false;
            }

            var allowed = Path.GetFullPath(AppPaths.Data)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!full.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
            {
                error = $"payloadDir 不在 data\\ 之下：{payloadDir}";
                return false;
            }

            if (!Directory.Exists(full))
            {
                error = $"payload 目录不存在：{AppPaths.Relativize(full)}";
                return false;
            }

            payload = full;
            return true;
        }

        /// <summary>
        /// 模块 id 就是目录名，必须是单段合法名字。挡掉空名、盘符、分隔符和 ".."，
        /// 否则 pending.json 里一个 "../.." 就能让安装器去改别的目录。
        /// </summary>
        private static bool TryValidateId(string id, out string error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(id))
            {
                error = "id 为空";
                return false;
            }

            var s = id.Trim();
            if (s == "." || s == ".." || s.StartsWith("."))
            {
                error = $"id 非法（保留名）：{id}";
                return false;
            }
            if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0 || s.IndexOf(':') >= 0)
            {
                error = $"id 含非法字符：{id}";
                return false;
            }

            return true;
        }

        private static void MarkFailed(
            PendingUpdate item, List<PendingUpdate> remaining, ApplyReport report,
            string reason, LogService log)
        {
            item.Status = PendingUpdate.StatusFailed;
            item.Error = reason;
            remaining.Add(item);
            report.Failed.Add(new FailedUpdate { Id = item.Id, Reason = reason });
            log?.Error($"模块更新未套用：{item.Id} — {reason}");
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDirectory(string path, out string error)
        {
            error = null;
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
    }

    /// <summary>
    /// data\update\pending.json 的一条记录。字段与 docs/11 §7.4 一致：
    /// <c>[{ id, fromVer, toVer, payloadDir, stagedAt }]</c>。
    ///
    /// status / error 是本类额外加的两个可选字段，只在失败回写时出现 ——
    /// 「pending 标记 failed」需要一个落点，而 docs 的四个字段里没有它。
    /// </summary>
    public sealed class PendingUpdate
    {
        public const string StatusFailed = "failed";

        /// <summary>模块 id，同时是 modules\ 下的目录名。</summary>
        public string Id { get; set; }

        /// <summary>替换前的版本，仅用于日志与界面提示。</summary>
        public string FromVer { get; set; }

        /// <summary>替换后的版本，与 payload 内清单核对。</summary>
        public string ToVer { get; set; }

        /// <summary>payload 目录，相对工具箱根或绝对路径，必须落在 data\ 之下。</summary>
        public string PayloadDir { get; set; }

        /// <summary>入队时间（ISO 8601 字符串）。</summary>
        public string StagedAt { get; set; }

        /// <summary>运行期追加：失败标记，见 <see cref="StatusFailed"/>。</summary>
        public string Status { get; set; }

        /// <summary>运行期追加：失败原因，给用户看的一句话。</summary>
        public string Error { get; set; }
    }

    /// <summary>modules\&lt;id&gt;\.installed.json 的内容（docs/11 §7.3）。</summary>
    public sealed class InstalledRecord
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }
        public string Sha256 { get; set; }
        public string InstalledAt { get; set; }

        /// <summary>安装器标识，W6a / W6b。</summary>
        public string Installer { get; set; }

        /// <summary>执行安装时的宿主版本。</summary>
        public string ShellVersion { get; set; }
    }

    /// <summary>ApplyPending 的结果汇总，供启动日志与界面提示使用。</summary>
    public sealed class ApplyReport
    {
        /// <summary>本次成功换掉的模块 id。</summary>
        public List<string> Applied { get; } = new List<string>();

        /// <summary>本次没换成的模块与原因。</summary>
        public List<FailedUpdate> Failed { get; } = new List<FailedUpdate>();

        public int AppliedCount => Applied.Count;
        public int FailedCount => Failed.Count;
        public bool HasChanges => Applied.Count > 0 || Failed.Count > 0;
    }

    /// <summary>一条失败的更新记录。</summary>
    public sealed class FailedUpdate
    {
        public string Id { get; set; }
        public string Reason { get; set; }
    }
}
