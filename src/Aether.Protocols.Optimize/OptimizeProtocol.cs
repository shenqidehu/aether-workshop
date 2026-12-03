using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Process;
using Aether.Capabilities.Registry;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Protocols.Optimize
{
    /// <summary>
    /// 一键优化协议。
    ///
    /// 三件事：
    ///   1. 结束 360 全家桶（多级降级，见 ProcessService）
    ///   2. Firefox 设为默认浏览器，profile 落在 D 盘
    ///   3. 视频文件关联到 VLC
    ///
    /// 和美化协议一样，这里是"重放器"不是"设置界面"：
    /// 用户的选择存在 data\config\one-click-optimize.json，
    /// 重启被还原后点一次执行就把三件事重新落一遍。
    ///
    /// 幂等性：
    ///   360 没在跑 → 跳过，不报错
    ///   注册表已经是目标值 → 仍然重写一次（几十毫秒，保证确实生效）
    ///   Firefox/VLC 路径失效 → 现场重新探测，探测不到则跳过该步
    /// </summary>
    public sealed class OptimizeProtocol : ProtocolBase
    {
        private ProtocolManifest _manifest;
        private OptimizeConfig _cfg;

        public override ProtocolManifest Manifest
        {
            get
            {
                if (_manifest == null)
                {
                    var path = Path.Combine(AppPaths.Modules, "one-click-optimize", "protocol.json");
                    _manifest = Json.LoadFile<ProtocolManifest>(path) ?? new ProtocolManifest
                    {
                        Id = "one-click-optimize",
                        Name = "一键优化",
                        Subtitle = "进程清理 · 默认浏览器 · 视频关联"
                    };
                }
                return _manifest;
            }
        }

        public OptimizeConfig Config => _cfg ??= OptimizeConfig.Load();

        public void ReloadConfig() => _cfg = null;

        // ------------------------------------------------------------ 体检

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            if (cfg.IsAllDisabled)
            {
                return Task.FromResult(ValidateResult.Reject(
                    "三项优化都关掉了，没有可执行的内容。至少打开一项。"));
            }

            // 结束受保护进程需要管理员；没提权时给提示但仍然允许跑（也许 360 本来就没开）
            if (cfg.Kill360.Enabled && cfg.Kill360.Processes.Count > 0 && !ctx.IsElevated)
            {
                ctx.Log.Warn("当前不是管理员，360 的自保护进程可能结束不掉");
            }

            return Task.FromResult(ValidateResult.Pass());
        }

        // ------------------------------------------------------------ 计划

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            var list = new List<PlannedAction>();

            // ---- 360 ----
            if (cfg.Kill360.Enabled)
            {
                var running = new List<string>();
                try
                {
                    foreach (var name in cfg.Kill360.Processes)
                    {
                        if (ctx.Processes.IsRunning(name)) running.Add(name);
                    }
                }
                catch (Exception ex) { ctx.Log.Warn("检查 360 进程失败：" + ex.Message); }

                list.Add(new PlannedAction
                {
                    Id = "kill360",
                    Type = "optimize.kill360",
                    Description = running.Count > 0
                        ? $"结束 360 进程：{running.Count} 个在运行（{string.Join(", ", running.Take(4))}{(running.Count > 4 ? "…" : "")}）"
                        : "结束 360 进程：当前未运行",
                    Optional = true
                });

                if (cfg.Kill360.RemoveStartup)
                {
                    list.Add(new PlannedAction
                    {
                        Id = "startup",
                        Type = "optimize.startup",
                        Description = "清理 360 开机启动项",
                        Optional = true
                    });
                }
            }

            // ---- 默认浏览器 ----
            if (cfg.Browser.Enabled && cfg.Browser.SetAsDefault)
            {
                var ff = ResolveFirefox(ctx);
                list.Add(new PlannedAction
                {
                    Id = "firefox",
                    Type = "optimize.firefox",
                    Description = string.IsNullOrWhiteSpace(ff)
                        ? "设为默认浏览器：未找到 Firefox"
                        : "设为默认浏览器：Firefox" + (cfg.Browser.UseProfile ? "（profile 在 D 盘）" : ""),
                    Optional = true,
                    Args =
                    {
                        ["firefoxPath"] = ff ?? string.Empty,
                        ["profilePath"] = cfg.Browser.ProfilePath ?? string.Empty,
                        ["useProfile"] = cfg.Browser.UseProfile
                    }
                });
            }

            // ---- 视频关联 ----
            if (cfg.Video.Enabled && cfg.Video.Extensions.Count > 0)
            {
                var vlc = ResolveVlc(ctx);
                list.Add(new PlannedAction
                {
                    Id = "vlc",
                    Type = "optimize.vlc",
                    Description = string.IsNullOrWhiteSpace(vlc)
                        ? "视频关联：未找到 VLC"
                        : $"视频关联：{cfg.Video.Extensions.Count} 种格式 → VLC",
                    Optional = true,
                    Args =
                    {
                        ["vlcPath"] = vlc ?? string.Empty,
                        ["extensions"] = string.Join(";", cfg.Video.Extensions)
                    }
                });
            }

            // ---- 收尾 ----
            if (list.Count > 0)
            {
                list.Add(new PlannedAction
                {
                    Id = "refresh",
                    Type = "optimize.refresh",
                    Description = "刷新文件关联缓存"
                });
            }

            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        private string ResolveFirefox(IContext ctx)
        {
            var cfg = Config.Browser;
            if (ToolLocator.IsExe(cfg.FirefoxPath)) return cfg.FirefoxPath;

            var found = ToolLocator.FindFirefox(ctx.Registry);
            if (!string.IsNullOrWhiteSpace(found) && !string.Equals(found, cfg.FirefoxPath, StringComparison.OrdinalIgnoreCase))
            {
                cfg.FirefoxPath = found;
                Config.Save();
            }
            return found;
        }

        private string ResolveVlc(IContext ctx)
        {
            var cfg = Config.Video;
            if (ToolLocator.IsExe(cfg.VlcPath)) return cfg.VlcPath;

            var found = ToolLocator.FindVlc(ctx.Registry);
            if (!string.IsNullOrWhiteSpace(found) && !string.Equals(found, cfg.VlcPath, StringComparison.OrdinalIgnoreCase))
            {
                cfg.VlcPath = found;
                Config.Save();
            }
            return found;
        }

        // ------------------------------------------------------------ 执行

        public override Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            switch (action.Type)
            {
                case "optimize.kill360":  return Task.FromResult(DoKill360(action, ctx));
                case "optimize.startup":  return Task.FromResult(DoStartupClean(action, ctx));
                case "optimize.firefox":  return Task.FromResult(DoFirefox(action, ctx));
                case "optimize.vlc":      return Task.FromResult(DoVlc(action, ctx));
                case "optimize.refresh":  return Task.FromResult(DoRefresh(ctx));
                default:
                    return Task.FromResult(ActionResult.Fail("未知动作类型：" + action.Type));
            }
        }

        // ---------------------------------------------------------------- 360

        private ActionResult DoKill360(PlannedAction action, IContext ctx)
        {
            var cfg = Config.Kill360;
            if (cfg.Processes.Count == 0) return ActionResult.Skip("没有配置需要结束的进程");

            List<KillResult> results;
            try { results = ctx.Processes.KillAll(cfg.Processes); }
            catch (Exception ex)
            {
                return ActionResult.Fail("结束进程失败：" + ex.Message);
            }

            int found = results.Sum(r => r.Found);
            int remaining = results.Sum(r => r.Remaining);
            int killed = found - remaining;

            if (found == 0)
            {
                return ActionResult.Skip("360 未运行");
            }

            if (remaining == 0)
            {
                return ActionResult.Success($"已结束 {killed} 个 360 进程");
            }

            var stuck = results.Where(r => r.Remaining > 0)
                               .Select(r => r.Name)
                               .Take(5);
            return ActionResult.Fail(
                $"仍有 {remaining} 个 360 进程在运行（{string.Join(", ", stuck)}），可能被自保护拦截。" +
                (ctx.IsElevated ? "" : "试试以管理员身份运行工具箱。"));
        }

        private static readonly string[] RunKeys =
        {
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"
        };

        private ActionResult DoStartupClean(PlannedAction action, IContext ctx)
        {
            int removed = 0;
            var removedNames = new List<string>();

            foreach (var hive in new[] { Hive.HKCU, Hive.HKLM })
            {
                foreach (var key in RunKeys)
                {
                    List<string> names;
                    try { names = ctx.Registry.GetValueNames(hive, key); }
                    catch { continue; }

                    foreach (var name in names)
                    {
                        string val = null;
                        try { val = ctx.Registry.GetString(hive, key, name); } catch { }

                        if (!IsQihoo(name) && !IsQihoo(val)) continue;

                        if (ctx.Registry.DeleteValue(hive, key, name))
                        {
                            removed++;
                            removedNames.Add(name);
                            ctx.Log.Info($"已移除启动项：{hive}\\{key}\\{name}");
                        }
                    }
                }
            }

            if (removed == 0) return ActionResult.Skip("没有找到 360 的启动项");
            return ActionResult.Success($"已移除 {removed} 个启动项（{string.Join(", ", removedNames.Take(4))}）");
        }

        private static bool IsQihoo(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            var t = s.ToLowerInvariant();
            return t.Contains("360") || t.Contains("qhsafe") || t.Contains("zhudongfangyu") || t.Contains("qihoo");
        }

        // ---------------------------------------------------------------- Firefox

        private ActionResult DoFirefox(PlannedAction action, IContext ctx)
        {
            var cfg = Config.Browser;
            var ff = ArgStr(action, "firefoxPath");
            if (!ToolLocator.IsExe(ff))
            {
                return ActionResult.Fail("找不到 firefox.exe，请在界面上手动指定路径");
            }

            var useProfile = action.Args.TryGetValue("useProfile", out var up) && up is bool b ? b : cfg.UseProfile;
            var profile = ArgStr(action, "profilePath");

            // profile 目录必须存在，否则 Firefox 会拒绝启动
            if (useProfile && !string.IsNullOrWhiteSpace(profile))
            {
                try { Directory.CreateDirectory(profile); }
                catch (Exception ex)
                {
                    ctx.Log.Warn($"创建 profile 目录失败：{ex.Message}");
                    useProfile = false;
                }
            }

            var cmd = BuildFirefoxCommand(ff, useProfile ? profile : null);
            var progId = "FirefoxURL";

            // ---- 1. 注册 ProgId ----
            var progKey = @"Software\Classes\" + progId;
            ctx.Registry.EnsureKey(Hive.HKCU, progKey);
            ctx.Registry.SetString(Hive.HKCU, progKey, null, "Firefox URL");
            ctx.Registry.SetString(Hive.HKCU, progKey, "URL Protocol", string.Empty);
            ctx.Registry.SetString(Hive.HKCU, progKey + @"\DefaultIcon", null, ff + ",0");
            ctx.Registry.SetString(Hive.HKCU, progKey + @"\shell\open\command", null, cmd);

            // ---- 2. 写协议关联（Win7 没有 UserChoice 哈希校验，直接写就生效） ----
            int written = 0;
            foreach (var scheme in new[] { "http", "https", "ftp" })
            {
                var classesKey = @"Software\Classes\" + scheme;
                ctx.Registry.EnsureKey(Hive.HKCU, classesKey);
                ctx.Registry.SetString(Hive.HKCU, classesKey, null, progId);
                ctx.Registry.SetString(Hive.HKCU, classesKey + @"\shell\open\command", null, cmd);
                ctx.Registry.SetString(Hive.HKCU, classesKey, "URL Protocol", string.Empty);

                var choice = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\" + scheme + @"\UserChoice";
                ctx.Registry.EnsureKey(Hive.HKCU, choice);
                ctx.Registry.SetString(Hive.HKCU, choice, "Progid", progId);
                written++;
            }

            ctx.Log.Info($"默认浏览器命令：{cmd}");
            return ActionResult.Success(
                $"http/https/ftp 已指向 Firefox" + (useProfile ? $"（profile: {profile}）" : ""));
        }

        /// <summary>
        /// 组装 Firefox 命令行。
        /// -osint 是 Firefox 处理外部 URL 的标准参数；
        /// -profile 让配置、书签、历史全部留在 D 盘，重启还原也不丢。
        /// </summary>
        public static string BuildFirefoxCommand(string firefoxPath, string profilePath)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append('"').Append(firefoxPath).Append('"');
            sb.Append(" -osint -url \"%1\"");
            if (!string.IsNullOrWhiteSpace(profilePath))
            {
                sb.Append(" -profile \"").Append(profilePath).Append('"');
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- VLC

        private ActionResult DoVlc(PlannedAction action, IContext ctx)
        {
            var vlc = ArgStr(action, "vlcPath");
            if (!ToolLocator.IsExe(vlc))
            {
                return ActionResult.Fail("找不到 vlc.exe，请在界面上手动指定路径");
            }

            var extRaw = ArgStr(action, "extensions");
            var exts = extRaw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                             .Select(e => e.Trim())
                             .Where(e => e.StartsWith("."))
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .ToList();

            if (exts.Count == 0) return ActionResult.Skip("没有配置扩展名");

            var cmd = $"\"{vlc}\" --started-from-file \"%1\"";
            int ok = 0;
            var failed = new List<string>();

            foreach (var ext in exts)
            {
                try
                {
                    var progId = "VLC" + ext.ToLowerInvariant();

                    // ProgId 本体
                    var progKey = @"Software\Classes\" + progId;
                    ctx.Registry.EnsureKey(Hive.HKCU, progKey);
                    ctx.Registry.SetString(Hive.HKCU, progKey, null, "VLC media file (" + ext + ")");
                    ctx.Registry.SetString(Hive.HKCU, progKey + @"\DefaultIcon", null, vlc + ",0");
                    ctx.Registry.SetString(Hive.HKCU, progKey + @"\shell\open\command", null, cmd);

                    // 扩展名 → ProgId
                    var extKey = @"Software\Classes\" + ext;
                    ctx.Registry.EnsureKey(Hive.HKCU, extKey);
                    ctx.Registry.SetString(Hive.HKCU, extKey, null, progId);
                    ctx.Registry.SetString(Hive.HKCU, extKey + @"\OpenWithProgids", progId, string.Empty);

                    // Win7 的 UserChoice 会覆盖 Classes 里的设置，必须清掉
                    var ucKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\UserChoice";
                    if (ctx.Registry.KeyExists(Hive.HKCU, ucKey))
                    {
                        ctx.Registry.DeleteKey(Hive.HKCU, ucKey);
                    }

                    ok++;
                }
                catch (Exception ex)
                {
                    failed.Add(ext);
                    ctx.Log.Warn($"关联 {ext} 失败：{ex.Message}");
                }
            }

            if (ok == 0) return ActionResult.Fail("所有扩展名关联都失败了");
            if (failed.Count > 0)
            {
                return ActionResult.Success($"{ok} 种格式已关联到 VLC，{failed.Count} 种失败（{string.Join(",", failed)}）");
            }
            return ActionResult.Success($"{ok} 种视频格式已关联到 VLC");
        }

        private static ActionResult DoRefresh(IContext ctx)
        {
            ctx.Shell.NotifyChanged();
            return ActionResult.Success("文件关联缓存已刷新");
        }

        // ------------------------------------------------------------ 探测

        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            var r = new ProtocolStateResult();
            int total = 0, applied = 0;

            // ---- 360 ----
            if (cfg.Kill360.Enabled)
            {
                total++;
                bool anyRunning = false;
                try
                {
                    foreach (var n in cfg.Kill360.Processes)
                    {
                        if (ctx.Processes.IsRunning(n)) { anyRunning = true; break; }
                    }
                }
                catch { }

                r.Items["kill360"] = anyRunning ? ProtocolState.NotApplied : ProtocolState.Applied;
                if (!anyRunning) applied++;
            }

            // ---- 默认浏览器 ----
            if (cfg.Browser.Enabled && cfg.Browser.SetAsDefault)
            {
                total++;
                var ok = false;
                try
                {
                    var cls = ctx.Registry.GetString(Hive.HKCU, @"Software\Classes\http\shell\open\command", null, "");
                    ok = !string.IsNullOrWhiteSpace(cls)
                         && cls.IndexOf("firefox", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch { }

                r.Items["firefox"] = ok ? ProtocolState.Applied : ProtocolState.NotApplied;
                if (ok) applied++;
            }

            // ---- 视频关联 ----
            if (cfg.Video.Enabled && cfg.Video.Extensions.Count > 0)
            {
                total++;
                int linked = 0;
                foreach (var ext in cfg.Video.Extensions)
                {
                    try
                    {
                        var cur = ctx.Registry.GetDefault(Hive.HKCU, @"Software\Classes\" + ext, null);
                        if (!string.IsNullOrWhiteSpace(cur)
                            && cur.StartsWith("VLC", StringComparison.OrdinalIgnoreCase)) linked++;
                    }
                    catch { }
                }

                var ok = linked == cfg.Video.Extensions.Count;
                r.Items["vlc"] = ok
                    ? ProtocolState.Applied
                    : (linked > 0 ? ProtocolState.Partial : ProtocolState.NotApplied);
                if (ok) applied++;
                else if (linked > 0) applied++;
            }

            if (total == 0)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.NotApplied, "还没有启用任何优化项"));
            }

            if (applied == total)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.Applied, $"{applied}/{total} 项已生效"));
            }

            if (applied > 0)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.Partial, $"{applied}/{total} 项已生效"));
            }

            return Task.FromResult(ProtocolStateResult.Of(
                ProtocolState.NotApplied, $"0/{total} 项生效"));
        }

        // ------------------------------------------------------------ 回滚

        public override Task<RollbackResult> RollbackAsync(IContext ctx, CancellationToken ct)
        {
            // 注册表写入前都有快照，按时间倒序恢复
            int n = 0;
            try { n = ctx.Registry.RestoreAll(DateTime.Now.AddMinutes(-10)); }
            catch (Exception ex) { ctx.Log.Warn("回滚注册表失败：" + ex.Message); }

            try { ctx.Shell.NotifyChanged(); } catch { }

            return Task.FromResult(new RollbackResult
            {
                Ok = n > 0,
                RestoredCount = n,
                Message = n > 0
                    ? $"已回滚 {n} 项注册表改动（进程无法回滚）"
                    : "最近 10 分钟没有可回滚的注册表改动"
            });
        }

        // ------------------------------------------------------------ 辅助

        private static string ArgStr(PlannedAction a, string key)
        {
            if (a?.Args == null) return string.Empty;
            return a.Args.TryGetValue(key, out var v) ? (v?.ToString() ?? string.Empty) : string.Empty;
        }
    }
}
