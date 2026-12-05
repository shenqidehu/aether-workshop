using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Process;
using Aether.Capabilities.Registry;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Protocols.Optimize
{
    /// <summary>
    /// 360 探测结果。Plan / Probe / 界面共用同一份判定，避免三处各写一套。
    /// </summary>
    public sealed class QihooInfo
    {
        /// <summary>注册表分支或安装目录存在。</summary>
        public bool Installed { get; set; }

        /// <summary>有 360 进程在跑。</summary>
        public bool Running { get; set; }

        public string Version { get; set; } = string.Empty;

        public List<string> InstalledKeys { get; } = new List<string>();
        public List<string> RunningProcesses { get; } = new List<string>();

        public SelfProtectionState SelfProtection { get; set; }

        /// <summary>装了或在跑，任意一条成立就认为机器上有 360。</summary>
        public bool Present => Installed || Running;

        public string Describe()
        {
            if (!Present) return "未检测到 360";
            var ver = string.IsNullOrWhiteSpace(Version) ? "" : " · 版本 " + Version;
            return Running
                ? $"已检测到 360{ver} · {RunningProcesses.Count} 个进程在运行"
                : $"已检测到 360{ver} · 当前未运行";
        }
    }

    /// <summary>
    /// 一键优化协议。
    ///
    /// v0.6 重置（docs/11 §2）：360 在「C 盘还原 + 冰点类」环境下不可能被永久关闭 ——
    /// 还原卡会把 IFEO、服务禁用、启动项压制一起抹掉，360 本体也一起被抹掉，
    /// 于是每次开机它都重新自启。所以目标从「关掉 360」改为「压制 360 并与之共存」。
    ///
    /// 四层（顺序即执行顺序）：
    ///   A optimize.coexist          共存加固（信任区 + 关闭推广位）     默认开
    ///   B optimize.startupSuppress  启动压制（IFEO/服务/Run/计划任务）   默认开 · 重启后生效
    ///   -- 浏览器关联 / 视频关联 --
    ///   C optimize.kill360          激进模式（原 L1/L2/L3）            默认关
    ///   D optimize.guidance         精确引导（读自保护 → 手动步骤）     总是开
    ///
    /// 顺序变了是实质性改进：360 开着主动防御时会拦截工具箱对 HKLM 和
    /// HKCU\Software\Classes 的写入 —— 这解释了真机上「Firefox 默认浏览器」
    /// 和「VLC 关联」也一起失败。先让工具箱自己不被拦，后续写入才有效。
    ///
    /// 幂等性：
    ///   没装 360 → 整个 360 分组不出现在计划里（界面显示「未检测到 360」）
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
                        Subtitle = "360 压制 · 默认浏览器 · 视频关联"
                    };
                }
                return _manifest;
            }
        }

        public OptimizeConfig Config => _cfg ??= OptimizeConfig.Load();

        public void ReloadConfig() => _cfg = null;

        // ------------------------------------------------------------ 正在改动的 360 键

        // 安装痕迹候选。待取样确认的部分由 tools/probe-360.ps1 输出核对。
        private static readonly string[] InstallBranches =
        {
            @"SOFTWARE\360Safe",
            @"SOFTWARE\WOW6432Node\360Safe",
            @"SOFTWARE\360Safe\safemon",
            @"SOFTWARE\WOW6432Node\360Safe\safemon"
        };

        private static readonly string[] VersionValues = { "Version", "DisplayVersion", "ver" };

        // 用于判断"在跑"的少数几个名字；完整 16 个在 AggressiveConfig.Processes。
        private static readonly string[] ProbeProcesses =
        {
            "360tray", "360Safe", "QHSafeTray", "360sd", "ZhuDongFangYu", "QHActiveDefense"
        };

        private static readonly string[] RunKeys =
        {
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"
        };

        // ------------------------------------------------------------ 360 探测

        /// <summary>
        /// 一次判定"这台机器上有没有 360"。Plan / Probe / ViewModel 都调它。
        /// <paramref name="readSelfProtection"/> 为 true 时才额外读自保护（要起几个 sc 进程，慢一些）。
        /// </summary>
        public static QihooInfo Detect360(IContext ctx, bool readSelfProtection = false)
        {
            var info = new QihooInfo();

            // 判定标准：只认「强特征」，不认"分支存在"。
            // 卸载残留也会留下 HKLM\SOFTWARE\360Safe 这种空壳（本机开发机就有一个
            // 只剩 360Scan / Liveup 子键的），把它当"装了 360"会让没装 360 的机器
            // 也冒出整组 360 动作 —— 那正是验收要排除的情况。
            //
            // 强特征：safemon 分支 / 分支上的版本值 / 安装目录里的主程序 / 进程在跑。
            foreach (var branch in InstallBranches)
            {
                bool exists;
                try { exists = ctx.Registry.KeyExists(Hive.HKLM, branch); }
                catch { continue; }
                if (!exists) continue;

                if (branch.IndexOf("safemon", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    info.Installed = true;
                    info.InstalledKeys.Add(branch);
                }

                foreach (var vn in VersionValues)
                {
                    try
                    {
                        var v = ctx.Registry.GetString(Hive.HKLM, branch, vn, null);
                        if (string.IsNullOrWhiteSpace(v)) continue;
                        if (string.IsNullOrWhiteSpace(info.Version)) info.Version = v.Trim();
                        info.Installed = true;
                        info.InstalledKeys.Add(branch + "\\" + vn);
                        break;
                    }
                    catch { }
                }
            }

            foreach (var exe in QihooExeCandidates())
            {
                try
                {
                    if (!File.Exists(exe)) continue;
                    info.Installed = true;
                    info.InstalledKeys.Add(exe);
                    break;
                }
                catch { }
            }

            foreach (var name in ProbeProcesses)
            {
                try { if (ctx.Processes.IsRunning(name)) info.RunningProcesses.Add(name); }
                catch { }
            }
            info.Running = info.RunningProcesses.Count > 0;
            if (info.Running) info.Installed = true;

            if (readSelfProtection && info.Present)
            {
                try { info.SelfProtection = ctx.Processes.QuerySelfProtection(); }
                catch (Exception ex) { ctx.Log.Warn("读取自保护状态失败：" + ex.Message); }
            }

            return info;
        }

        private static IEnumerable<string> QihooExeCandidates()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                yield return Path.Combine(root, @"360\360Safe\360Safe.exe");
                yield return Path.Combine(root, @"360\360safe\safemon\360tray.exe");
                yield return Path.Combine(root, @"360\360sd\360sd.exe");
            }
        }

        // ------------------------------------------------------------ 体检

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            if (cfg.IsAllDisabled)
            {
                return Task.FromResult(ValidateResult.Reject(
                    "所有优化项都关掉了，没有可执行的内容。至少打开一项。"));
            }

            if (cfg.StartupSuppress.Enabled && !ctx.IsElevated)
                ctx.Log.Warn("当前不是管理员，启动压制要写 HKLM，可能被拒绝");

            if (cfg.Aggressive.Enabled && !ctx.IsElevated)
                ctx.Log.Warn("当前不是管理员，激进模式结束 360 进程基本必被自保护拦截");

            if (cfg.Aggressive.Enabled)
                ctx.Log.Warn("激进模式已开启：真机上 360 进程基本结束不掉，失败会报「跳过」而不是「失败」");

            return Task.FromResult(ValidateResult.Pass());
        }

        // ------------------------------------------------------------ 计划

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            var list = new List<PlannedAction>();
            var qh = Detect360(ctx);

            // ---- A 层 / B 层（只在检测到 360 时出现；没装就整组不出现） ----
            if (qh.Present)
            {
                if (cfg.Coexist.Enabled)
                {
                    list.Add(new PlannedAction
                    {
                        Id = "coexist",
                        Type = "optimize.coexist",
                        Description = "360 共存加固：工具箱目录加入信任区 + 关闭推广位/悬浮窗/热点资讯/开机加速提示",
                        Optional = true,
                        IsRisky = true
                    });
                }

                if (cfg.StartupSuppress.Enabled)
                {
                    list.Add(new PlannedAction
                    {
                        Id = "startupSuppress",
                        Type = "optimize.startupSuppress",
                        Description = $"360 启动压制：IFEO {cfg.StartupSuppress.IfeoTargets.Count} 个 · " +
                                      $"服务 {cfg.StartupSuppress.Services.Count} 个 Start=4 · 启动项 · 计划任务（重启后生效）",
                        Optional = true,
                        IsRisky = true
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

            // ---- C 层 / D 层（同样只在检测到 360 时出现） ----
            if (qh.Present)
            {
                if (cfg.Aggressive.Enabled)
                {
                    list.Add(new PlannedAction
                    {
                        Id = "kill360",
                        Type = "optimize.kill360",
                        Description = qh.Running
                            ? $"激进模式：结束 {qh.RunningProcesses.Count} 个 360 进程（真机通常被自保护拦截，属预期）"
                            : "激进模式：结束 360 进程（当前未运行）",
                        Optional = true,
                        IsRisky = true
                    });
                }

                if (cfg.Guidance.Enabled)
                {
                    list.Add(new PlannedAction
                    {
                        Id = "guidance",
                        Type = "optimize.guidance",
                        Description = "360 精确引导：读取自保护状态并给出手动步骤",
                        Optional = true
                    });
                }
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
                case "optimize.coexist":         return Task.FromResult(DoCoexist(ctx));
                case "optimize.startupSuppress": return Task.FromResult(DoStartupSuppress(ctx));
                case "optimize.kill360":         return Task.FromResult(DoKill360(ctx));
                case "optimize.guidance":        return Task.FromResult(DoGuidance(ctx));
                case "optimize.firefox":         return Task.FromResult(DoFirefox(action, ctx));
                case "optimize.vlc":             return Task.FromResult(DoVlc(action, ctx));
                case "optimize.refresh":         return Task.FromResult(DoRefresh(ctx));
                default:
                    return Task.FromResult(ActionResult.Fail("未知动作类型：" + action.Type));
            }
        }

        // ---------------------------------------------------------------- A 层 · 共存加固

        /// <summary>
        /// A 层：让工具箱自己不被 360 拦。
        ///
        /// 写之前先确认键存在（候选键都没命中就整层跳过，不盲写）——
        /// 360 的信任区键路径随版本变化，没取样之前只承认"已经存在的键"。
        /// </summary>
        public ActionResult DoCoexist(IContext ctx)
        {
            var cfg = Config.Coexist;
            var qh = Detect360(ctx);
            if (!qh.Present) return ActionResult.Skip("未检测到 360，共存加固跳过");

            var done = new List<string>();
            var pending = new List<string>();

            // ---- 1. 信任区：把工具箱目录加进去 ----
            if (cfg.TrustToolboxDirectory)
            {
                var root = AppPaths.Root;
                var key = ResolveTrustKey(ctx, cfg, out var hive);
                if (string.IsNullOrWhiteSpace(key))
                {
                    pending.Add("信任区（键路径待取样确认）");
                }
                else if (string.IsNullOrWhiteSpace(root))
                {
                    pending.Add("信任区（工具箱目录不可用）");
                }
                else
                {
                    try
                    {
                        if (ctx.Registry.SetString(hive, key, "TrustDir", root))
                        {
                            done.Add("信任区 → " + AppPaths.Relativize(root));
                            ctx.Log.Info($"360 信任区写入：{hive}\\{key}\\TrustDir = {root}");
                        }
                        else pending.Add("信任区（写入被拒绝）");
                    }
                    catch (Exception ex)
                    {
                        ctx.Log.Warn("写 360 信任区失败：" + ex.Message);
                        pending.Add("信任区（写入异常）");
                    }
                }
            }

            // ---- 2. 关闭推广位 / 悬浮窗 / 热点资讯 / 开机加速提示 ----
            if (cfg.QuietPromotions)
            {
                foreach (var spec in cfg.QuietSpecs)
                {
                    if (spec == null || !spec.Enabled || string.IsNullOrWhiteSpace(spec.Key)) continue;

                    var hive = ParseHive(spec.Hive, out var known);
                    if (!known) { pending.Add(spec.Name); continue; }

                    try
                    {
                        if (!ctx.Registry.KeyExists(hive, spec.Key)) { pending.Add(spec.Name); continue; }
                        if (ctx.Registry.SetInt(hive, spec.Key, spec.Name, spec.Value))
                            done.Add(spec.Name);
                        else pending.Add(spec.Name);
                    }
                    catch (Exception ex)
                    {
                        ctx.Log.Warn($"写 {spec.Name} 失败：{ex.Message}");
                        pending.Add(spec.Name);
                    }
                }
            }

            if (done.Count == 0)
            {
                return ActionResult.Skip("360 共存加固：候选键全部未命中（键路径待取样确认），本次未写入");
            }

            var msg = $"360 共存加固：{done.Count} 项已写入（{string.Join("、", done.Take(3))}{(done.Count > 3 ? "…" : "")}）";
            if (pending.Count > 0) msg += $"；{pending.Count} 项待取样确认";
            return ActionResult.Success(msg);
        }

        private static string ResolveTrustKey(IContext ctx, CoexistConfig cfg, out Hive hive)
        {
            hive = Hive.HKLM;

            if (!string.IsNullOrWhiteSpace(cfg.TrustKeyConfirmed))
                return cfg.TrustKeyConfirmed.Trim();

            foreach (var candidate in cfg.TrustKeyCandidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try
                {
                    if (ctx.Registry.KeyExists(Hive.HKLM, candidate)) return candidate.Trim();
                }
                catch { }
            }
            return null;
        }

        private static Hive ParseHive(string hive, out bool known)
        {
            var h = (hive ?? string.Empty).Trim().ToUpperInvariant();
            switch (h)
            {
                case "HKLM": known = true; return Hive.HKLM;
                case "HKCU": known = true; return Hive.HKCU;
                case "HKCR": known = true; return Hive.HKCR;
                default: known = false; return Hive.HKLM;
            }
        }

        // ---------------------------------------------------------------- B 层 · 启动压制

        /// <summary>
        /// B 层：只改"下次开机怎么启动"，不碰正在跑的进程。
        /// 四个手段各自计数，全 0 才报跳过。
        /// 结果必须带「（重启后生效）」，否则用户会以为刚跑完就生效了。
        /// </summary>
        public ActionResult DoStartupSuppress(IContext ctx)
        {
            var cfg = Config.StartupSuppress;
            var qh = Detect360(ctx);
            if (!qh.Present) return ActionResult.Skip("未检测到 360，启动压制跳过");

            int ifeo = 0, svc = 0, runs = 0, tasks = 0;
            var names = new List<string>();

            // ---- 1. IFEO Debugger 重定向 ----
            if (cfg.UseIfeo)
            {
                foreach (var exe in cfg.IfeoTargets)
                {
                    if (string.IsNullOrWhiteSpace(exe)) continue;
                    try
                    {
                        if (ctx.Processes.SuppressViaIfeo(exe, cfg.IfeoDebugger))
                        {
                            ifeo++;
                            names.Add("IFEO:" + exe);
                        }
                    }
                    catch (Exception ex) { ctx.Log.Warn($"IFEO 压制 {exe} 失败：{ex.Message}"); }
                }
            }

            // ---- 2. 服务 Start=4 ----
            if (cfg.SetServiceDisabled)
            {
                foreach (var name in cfg.Services)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    try
                    {
                        if (ctx.Processes.SetServiceStartMode(name, "4"))
                        {
                            svc++;
                            names.Add("svc:" + name);
                        }
                    }
                    catch (Exception ex) { ctx.Log.Warn($"服务 {name} 禁用失败：{ex.Message}"); }
                }
            }

            // ---- 3. Run / RunOnce 压制 ----
            if (cfg.SuppressRunKeys)
            {
                runs = CleanRunKeys(ctx, out var runNames);
                names.AddRange(runNames.Select(n => "Run:" + n));
            }

            // ---- 4. 计划任务禁用 ----
            if (cfg.DisableScheduledTasks)
            {
                tasks = DisableScheduledTasks(ctx, out var taskNames);
                names.AddRange(taskNames.Select(n => "task:" + n));
            }

            var total = ifeo + svc + runs + tasks;
            if (total == 0)
            {
                return ActionResult.Skip("360 启动压制：没有可写入的项（服务不存在、启动项已干净，或 HKLM 不可写）");
            }

            var detail = $"IFEO {ifeo} · 服务 {svc} · 启动项 {runs} · 计划任务 {tasks}";
            var msg = $"360 启动压制：{detail}（重启后生效）";
            if (!ctx.IsElevated) msg += "；本次未提权，部分 HKLM 写入可能被拒绝";

            ctx.Log.Info(msg + "；明细：" + string.Join(", ", names.Take(8)));
            return ActionResult.Success(msg);
        }

        private static int CleanRunKeys(IContext ctx, out List<string> removedNames)
        {
            removedNames = new List<string>();
            int removed = 0;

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
                            ctx.Log.Info($"已压制启动项：{hive}\\{key}\\{name}");
                        }
                    }
                }
            }
            return removed;
        }

        private static int DisableScheduledTasks(IContext ctx, out List<string> disabled)
        {
            disabled = new List<string>();

            string output;
            try
            {
                var psi = new ProcessStartInfo("schtasks", "/query /fo csv /nh")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p == null) return 0;
                output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(10000);
            }
            catch (Exception ex)
            {
                ctx.Log.Warn("枚举计划任务失败：" + ex.Message);
                return 0;
            }

            if (string.IsNullOrWhiteSpace(output)) return 0;

            int n = 0;
            foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                // /fo csv 第一列是任务名；任务名是 ASCII 时不受代码页影响
                var first = line.Split(',')[0].Trim().Trim('"');
                if (first.Length == 0 || !IsQihoo(first)) continue;

                try
                {
                    var psi = new ProcessStartInfo("schtasks", $"/change /tn \"{first}\" /disable")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var p = System.Diagnostics.Process.Start(psi);
                    if (p == null) continue;
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    if (p.ExitCode == 0)
                    {
                        n++;
                        disabled.Add(first);
                        ctx.Log.Info("已禁用 360 计划任务：" + first);
                    }
                }
                catch { }
            }
            return n;
        }

        // ---------------------------------------------------------------- C 层 · 激进模式

        /// <summary>
        /// C 层：原来的三级降级（Process.Kill → taskkill → sc stop）。
        ///
        /// 真机上基本必败，所以失败一律 <see cref="ActionResult.Skip"/>：
        /// 「360 自保护拦截」不是故障，是设计内的预期。报 Fail 会让用户以为工具箱坏了。
        /// </summary>
        public ActionResult DoKill360(IContext ctx)
        {
            var cfg = Config.Aggressive;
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

            if (found == 0) return ActionResult.Skip("360 未运行");

            if (remaining == 0)
                return ActionResult.Success($"已结束 {killed} 个 360 进程");

            // L3 兜底：把防护服务也停一次（仍可能被驱动拒绝）
            if (cfg.StopServices)
            {
                foreach (var svc in new[] { "360rp", "ZhuDongFangYu", "360sd", "QHActiveDefense" })
                {
                    try { ctx.Processes.StopService(svc); } catch { }
                }
            }

            ctx.Log.Info($"激进模式：仍有 {remaining} 个 360 进程在运行，被自保护拦截（预期行为）");
            return ActionResult.Skip("360 自保护拦截（预期行为）。已写入下次开机的压制配置");
        }

        // ---------------------------------------------------------------- D 层 · 精确引导

        /// <summary>
        /// D 层：不对抗，只回答"现在什么状态、你该点哪里"。
        ///
        /// 自保护状态读不到时如实说"未知（待取样确认）"，不许当成已关闭。
        /// 打开设置页属于用户主动操作，由界面按钮调 <see cref="Open360Settings"/>，这里不自动弹。
        /// </summary>
        public ActionResult DoGuidance(IContext ctx)
        {
            if (!Config.Guidance.Enabled) return ActionResult.Skip("精确引导已关闭");

            var qh = Detect360(ctx, readSelfProtection: true);
            if (!qh.Present) return ActionResult.Skip("未检测到 360");

            var sp = qh.SelfProtection ?? new SelfProtectionState { Note = "自保护状态未读取" };

            var sb = new StringBuilder();
            sb.Append("360 ").Append(sp.Describe());
            if (!string.IsNullOrWhiteSpace(sp.Source)) sb.Append("（来源 ").Append(sp.Source).Append("）");
            if (!string.IsNullOrWhiteSpace(sp.Note)) sb.Append("；").Append(sp.Note);
            sb.Append("。手动步骤：");
            sb.Append("① 360 安全卫士 → 设置 → 白名单/信任区 → 添加目录 ").Append(AppPaths.Root).Append("；");
            sb.Append("② 关闭「开机加速」「热点资讯」与悬浮窗；");
            sb.Append("③ 要彻底关掉就在托盘右键退出 —— 还原环境下重启会恢复，属正常。");

            if (sp.Known && sp.Enabled)
                sb.Append(" 自保护开着时，工具箱的 HKLM 写入会被拦，先做完 ① 再重放本协议。");

            return ActionResult.Success(sb.ToString());
        }

        /// <summary>
        /// 一键打开 360 设置页/安装目录。给界面按钮用。
        /// 命令行开关**待取样确认**：先试 <c>360Safe.exe /setting</c>，不行就打开安装目录。
        /// </summary>
        public bool Open360Settings(IContext ctx)
        {
            var cfg = Config.Guidance;
            if (!cfg.AllowOpenSettings) return false;

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(cfg.SettingsPageCommand))
                candidates.Add(cfg.SettingsPageCommand.Trim());

            foreach (var exe in QihooExeCandidates())
            {
                try { if (File.Exists(exe)) candidates.Add("\"" + exe + "\" /setting"); }
                catch { }
            }

            foreach (var cmd in candidates)
            {
                if (TryStart(cmd, null))
                {
                    ctx.Log.Info("已尝试打开 360 设置页：" + cmd);
                    return true;
                }
            }

            // 兜底：打开安装目录，让用户自己点
            foreach (var exe in QihooExeCandidates())
            {
                try
                {
                    var dir = Path.GetDirectoryName(exe);
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    if (TryStart("explorer.exe", "\"" + dir + "\""))
                    {
                        ctx.Log.Info("已打开 360 安装目录：" + dir);
                        return true;
                    }
                }
                catch { }
            }

            ctx.Log.Warn("没能打开 360 设置页（路径与命令行开关待取样确认）");
            return false;
        }

        private static bool TryStart(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args ?? string.Empty)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                return p != null;
            }
            catch { return false; }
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

            var qh = Detect360(ctx);

            // 没装 360 → 整个 360 分组不参与统计，也不出现在 Items 里
            if (qh.Present)
            {
                total++;
                r.Items["360"] = qh.Running ? ProtocolState.NotApplied : ProtocolState.Applied;
                if (!qh.Running) applied++;

                if (cfg.Coexist.Enabled)
                {
                    total++;
                    var ok = CoexistTrustPresent(ctx, cfg.Coexist);
                    r.Items["coexist"] = ok ? ProtocolState.Applied : ProtocolState.NotApplied;
                    if (ok) applied++;
                }

                if (cfg.StartupSuppress.Enabled)
                {
                    total++;
                    var ok = StartupSuppressed(ctx, cfg.StartupSuppress);
                    r.Items["startupSuppress"] = ok ? ProtocolState.Applied : ProtocolState.NotApplied;
                    if (ok) applied++;
                }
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

        private static bool CoexistTrustPresent(IContext ctx, CoexistConfig cfg)
        {
            var key = ResolveTrustKey(ctx, cfg, out var hive);
            if (string.IsNullOrWhiteSpace(key)) return false;
            try
            {
                var v = ctx.Registry.GetString(hive, key, "TrustDir", null);
                return !string.IsNullOrWhiteSpace(v);
            }
            catch { return false; }
        }

        private static bool StartupSuppressed(IContext ctx, StartupSuppressConfig cfg)
        {
            foreach (var exe in cfg.IfeoTargets)
            {
                if (string.IsNullOrWhiteSpace(exe)) continue;
                try
                {
                    var img = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe";
                    var key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + img;
                    if (!string.IsNullOrWhiteSpace(ctx.Registry.GetString(Hive.HKLM, key, "Debugger", null)))
                        return true;
                }
                catch { }
            }

            foreach (var name in cfg.Services)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                try
                {
                    if (ctx.Registry.GetInt(Hive.HKLM, @"SYSTEM\CurrentControlSet\Services\" + name, "Start", -1) == 4)
                        return true;
                }
                catch { }
            }

            return false;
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
