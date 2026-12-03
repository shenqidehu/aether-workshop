using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Registry;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Protocols.Diagnostics
{
    /// <summary>
    /// 诊断中心 —— M2 阶段。
    /// 除了环境快照和 HTML 报告，新增「能力自检」：真实调用六个能力模块，
    /// 把结果写进 capabilities.json，用来验证 M2 交付物确实可用。
    /// </summary>
    public sealed class DiagnosticsProtocol : ProtocolBase
    {
        private ProtocolManifest _manifest;

        public override ProtocolManifest Manifest
        {
            get
            {
                if (_manifest == null)
                {
                    var path = Path.Combine(AppPaths.Modules, "diagnostics", "protocol.json");
                    _manifest = Json.LoadFile<ProtocolManifest>(path) ?? new ProtocolManifest
                    {
                        Id = "diagnostics",
                        Name = "诊断中心",
                        Subtitle = "环境体检 · 日志 · 诊断报告"
                    };
                }
                return _manifest;
            }
        }

        private static string OutDir => Path.Combine(AppPaths.Data, "diagnostics");
        private static string EnvFile => Path.Combine(OutDir, "env.json");
        private static string StartupFile => Path.Combine(OutDir, "startup.json");
        private static string CapFile => Path.Combine(OutDir, "capabilities.json");
        private static string ReportFile => Path.Combine(OutDir, "report.html");

        // ------------------------------------------------------------ 体检

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            var free = Env.FreeSpaceMB(AppPaths.Root);
            if (free >= 0 && free < 20)
            {
                return Task.FromResult(ValidateResult.Reject(
                    $"工具箱所在盘只剩 {free} MB，至少需要 20 MB"));
            }
            return Task.FromResult(ValidateResult.Pass());
        }

        // ------------------------------------------------------------ 计划

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
        {
            var list = new List<PlannedAction>
            {
                new PlannedAction
                {
                    Id = "ensure-dir",
                    Type = "diag.ensureDir",
                    Description = "准备诊断输出目录",
                    Args = { ["path"] = "${DATA}\\diagnostics" }
                },
                new PlannedAction
                {
                    Id = "collect-env",
                    Type = "diag.collectEnv",
                    Description = "采集运行环境快照"
                },
                new PlannedAction
                {
                    Id = "collect-startup",
                    Type = "diag.collectStartup",
                    Description = "汇总启动耗时记录"
                },
                new PlannedAction
                {
                    Id = "capabilities",
                    Type = "diag.capabilities",
                    Description = "能力层自检（注册表/快捷方式/图标/壁纸/进程/网络）",
                    Optional = true
                },
                new PlannedAction
                {
                    Id = "build-report",
                    Type = "diag.buildReport",
                    Description = "生成 HTML 诊断报告"
                }
            };

            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        // ------------------------------------------------------------ 执行

        public override Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            try
            {
                switch (action.Type)
                {
                    case "diag.ensureDir":        return Task.FromResult(EnsureDir(ctx, action));
                    case "diag.collectEnv":       return Task.FromResult(CollectEnv(ctx));
                    case "diag.collectStartup":   return Task.FromResult(CollectStartup(ctx));
                    case "diag.capabilities":     return Task.FromResult(CheckCapabilities(ctx));
                    case "diag.buildReport":      return Task.FromResult(BuildReport(ctx));
                    default:
                        return Task.FromResult(ActionResult.Fail("未知动作类型：" + action.Type));
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(ActionResult.Fail(ex.Message, ex));
            }
        }

        private static ActionResult EnsureDir(IContext ctx, PlannedAction action)
        {
            var raw = action.Args.TryGetValue("path", out var v) ? v as string : null;
            var path = string.IsNullOrEmpty(raw) ? OutDir : ctx.Paths.Expand(raw);
            Directory.CreateDirectory(path);
            return ActionResult.Success(path);
        }

        private static ActionResult CollectEnv(IContext ctx)
        {
            Directory.CreateDirectory(OutDir);
            var r = ctx.Render;

            var env = new
            {
                collectedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                os = Env.OSVersionString,
                osVersion = Env.OSVersion.ToString(),
                isWindows7Sp1 = Env.IsWindows7Sp1,
                is64BitOs = Env.Is64BitOS,
                is64BitProcess = Env.Is64BitProcess,
                clr = Env.CLRVersion,
                framework = Env.FrameworkDescription,
                processArch = Env.ProcessArchitecture,
                runtimeDir = Env.RuntimeDirectory,
                machineName = Env.MachineName,
                userName = Env.UserName,
                isAdmin = ctx.IsElevated,
                toolboxRoot = AppPaths.Root,
                freeSpaceMB = Env.FreeSpaceMB(AppPaths.Root),
                pathHasNonAscii = Env.HasNonAsciiOrSpace(AppPaths.Root),
                render = r == null ? null : new
                {
                    tierLevel = r.TierLevel,
                    tierRaw = r.TierRaw,
                    dwm = r.DwmEnabled,
                    maxTexture = r.MaxTextureSize,
                    quality = r.QualityTier.ToString()
                }
            };

            Json.SaveFile(EnvFile, env);
            return ActionResult.Success("已写入 " + AppPaths.Relativize(EnvFile));
        }

        private static ActionResult CollectStartup(IContext ctx)
        {
            Directory.CreateDirectory(OutDir);
            var points = new List<object>();

            try
            {
                if (File.Exists(AppPaths.StartupLog))
                {
                    foreach (var line in File.ReadAllLines(AppPaths.StartupLog))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var o = Json.Deserialize<Dictionary<string, object>>(line);
                        if (o != null) points.Add(o);
                    }
                }
            }
            catch { }

            Json.SaveFile(StartupFile, new
            {
                collectedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                startupLogPath = AppPaths.StartupLog,
                count = points.Count,
                points
            });

            return ActionResult.Success($"采集到 {points.Count} 条启动记录");
        }

        // ------------------------------------------------------------ 能力自检

        private static ActionResult CheckCapabilities(IContext ctx)
        {
            Directory.CreateDirectory(OutDir);
            var checks = new List<CapCheck>();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // ---- 1. 注册表：写 → 读 → 删 ----
            try
            {
                var key = @"Software\AetherWorkshop\SelfTest";
                var val = "ok-" + DateTime.Now.Ticks;
                var wrote = ctx.Registry.SetString(Hive.HKCU, key, "Probe", val);
                var read = ctx.Registry.GetString(Hive.HKCU, key, "Probe");
                ctx.Registry.DeleteKey(Hive.HKCU, key);
                var gone = !ctx.Registry.KeyExists(Hive.HKCU, key);
                checks.Add(CapCheck.Of("Registry", wrote && read == val && gone,
                    $"写={wrote} 读={(read == val)} 删={gone}"));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Registry", ex.Message)); }

            // ---- 2. 快捷方式：枚举桌面 ----
            try
            {
                var links = ctx.Shell.EnumerateDesktopLinks();
                int okCount = 0, errCount = 0;
                foreach (var l in links) { if (l.LoadError) errCount++; else okCount++; }
                var sample = links.Count > 0 ? links[0].FileName + " -> " + links[0].TargetPath : "(无)";
                checks.Add(CapCheck.Of("Shell", links.Count >= 0,
                    $"桌面 .lnk {links.Count} 个（可读 {okCount} / 失败 {errCount}） 例：{sample}"));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Shell", ex.Message)); }

            // ---- 3. 图标：生成测试 PNG → 转 ICO → 读回尺寸 ----
            try
            {
                var testPng = Path.Combine(OutDir, "_selftest.png");
                var testIco = Path.Combine(OutDir, "_selftest.ico");
                MakeTestPng(testPng, 256);

                var ico = ctx.Icon.ConvertToIco(testPng, testIco);
                var sizes = string.IsNullOrEmpty(ico)
                    ? new List<int>()
                    : Aether.Capabilities.Icon.IconService.ReadIcoSizes(ico);

                var okIcon = sizes.Count >= 5 && sizes.Contains(16) && sizes.Contains(256);
                checks.Add(CapCheck.Of("Icon", okIcon,
                    okIcon ? $"生成 {sizes.Count} 帧：{string.Join("/", sizes)}"
                           : $"失败，帧数 {sizes.Count}"));

                try { File.Delete(testPng); } catch { }
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Icon", ex.Message)); }

            // ---- 4. 壁纸：读当前 ----
            try
            {
                var cur = ctx.Wallpaper.Current;
                checks.Add(CapCheck.Of("Wallpaper", true,
                    string.IsNullOrEmpty(cur) ? "当前未设置壁纸" : "当前：" + AppPaths.Relativize(cur)));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Wallpaper", ex.Message)); }

            // ---- 5. 进程：枚举自身 ----
            try
            {
                var self = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
                var found = ctx.Processes.Find(self + ".exe");
                checks.Add(CapCheck.Of("Process", found.Count > 0,
                    $"枚举到自身 {found.Count} 个（{self}.exe）"));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Process", ex.Message)); }

            // ---- 6. 校验：对自身 exe 算 SHA256 ----
            try
            {
                var exe = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                var hash = string.IsNullOrEmpty(exe) ? null : Aether.Capabilities.Crypto.CryptoService.Sha256File(exe);
                checks.Add(CapCheck.Of("Crypto", !string.IsNullOrEmpty(hash),
                    string.IsNullOrEmpty(hash) ? "计算失败"
                        : "SHA256 " + hash.Substring(0, 16) + "… (" + Path.GetFileName(exe) + ")"));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Crypto", ex.Message)); }

            // ---- 7. 镜像解析（不联网，只验证 URL 变换） ----
            try
            {
                var testUrl = "https://raw.githubusercontent.com/shenqidehu/aether-workshop/main/README.md";
                var candidates = ctx.Http.Mirror.ResolveCandidates(testUrl, "auto");
                var jsd = ctx.Http.Mirror.ToJsDelivr(testUrl);
                checks.Add(CapCheck.Of("Mirror", candidates.Count >= 4,
                    $"{candidates.Count} 个候选源；jsDelivr → {(jsd ?? "(不适用)")}"));
            }
            catch (Exception ex) { checks.Add(CapCheck.Fail("Mirror", ex.Message)); }

            sw.Stop();

            var pass = 0;
            foreach (var c in checks) if (c.Ok) pass++;

            Json.SaveFile(CapFile, new
            {
                checkedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                elapsedMs = sw.ElapsedMilliseconds,
                passed = pass,
                total = checks.Count,
                checks
            });

            return ActionResult.Success($"能力自检 {pass}/{checks.Count} 通过（{sw.ElapsedMilliseconds} ms）");
        }

        private static void MakeTestPng(string path, int size)
        {
            using var bmp = new System.Drawing.Bitmap(size, size);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);

            using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 168, 85, 247)))
                g.FillEllipse(b, 4, 4, size - 8, size - 8);

            using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 34, 211, 238)))
                g.FillRectangle(b, size / 2 - 8, size / 2 - 8, 16, 16);

            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        private sealed class CapCheck
        {
            public string Name { get; set; }
            public bool Ok { get; set; }
            public string Detail { get; set; }

            public static CapCheck Of(string name, bool ok, string detail)
                => new CapCheck { Name = name, Ok = ok, Detail = detail };

            public static CapCheck Fail(string name, string msg)
                => new CapCheck { Name = name, Ok = false, Detail = msg };
        }

        // ------------------------------------------------------------ 报告

        private static ActionResult BuildReport(IContext ctx)
        {
            Directory.CreateDirectory(OutDir);

            var r = ctx.Render;
            var caps = Json.LoadFile<Dictionary<string, object>>(CapFile);

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>银狼 · 以太工坊 —— 诊断报告</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{background:#0A0A10;color:#E5E7EB;font-family:'Microsoft YaHei',sans-serif;margin:0;padding:32px}");
            sb.AppendLine("h1{color:#A855F7;font-size:24px;margin:0 0 6px}");
            sb.AppendLine(".sub{color:#8B8B9E;font-size:13px;margin-bottom:24px}");
            sb.AppendLine(".card{background:#14141F;border:1px solid #2A2A3A;padding:20px;margin-bottom:16px}");
            sb.AppendLine("h2{color:#22D3EE;font-size:15px;margin:0 0 14px;font-weight:600}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;font-size:13px}");
            sb.AppendLine("td{padding:6px 0;border-bottom:1px solid #1E1E2C}");
            sb.AppendLine("td:first-child{color:#8B8B9E;width:220px}");
            sb.AppendLine("td:last-child{font-family:Consolas,monospace;color:#E5E7EB}");
            sb.AppendLine(".ok{color:#34D399}.warn{color:#FBBF24}.err{color:#F472B6}");
            sb.AppendLine(".foot{color:#5A5A6E;font-size:12px;margin-top:24px}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h1>银狼 · 以太工坊</h1>");
            sb.AppendLine("<div class=\"sub\">诊断报告 · 生成于 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</div>");

            sb.AppendLine("<div class=\"card\"><h2>运行环境</h2><table>");
            Row(sb, "操作系统", Env.OSVersionString);
            Row(sb, "Win7 SP1", Env.IsWindows7Sp1 ? "是" : "否");
            Row(sb, "64 位系统 / 进程", (Env.Is64BitOS ? "是" : "否") + " / " + (Env.Is64BitProcess ? "是" : "否"));
            Row(sb, "CLR", Env.CLRVersion);
            Row(sb, "框架", Env.FrameworkDescription);
            Row(sb, "运行时目录", Env.RuntimeDirectory);
            sb.AppendLine("</table></div>");

            sb.AppendLine("<div class=\"card\"><h2>权限与路径</h2><table>");
            Row(sb, "管理员", ctx.IsElevated ? "是" : "否", ctx.IsElevated ? "ok" : "warn");
            Row(sb, "工具箱目录", AppPaths.Root);
            Row(sb, "可用空间", Env.FreeSpaceMB(AppPaths.Root) + " MB");
            sb.AppendLine("</table></div>");

            sb.AppendLine("<div class=\"card\"><h2>渲染</h2><table>");
            if (r != null)
            {
                Row(sb, "Tier 原始值", "0x" + r.TierRaw.ToString("X8"));
                Row(sb, "Tier 层", r.TierLevel.ToString());
                Row(sb, "DWM 合成", r.DwmEnabled ? "开启" : "关闭", r.DwmEnabled ? "ok" : "warn");
                Row(sb, "最大纹理", r.MaxTextureSize.ToString());
                Row(sb, "UI 档位", r.QualityTier.ToString(), r.QualityTier == 'A' ? "ok" : "warn");
            }
            else Row(sb, "渲染信息", "不可用", "err");
            sb.AppendLine("</table></div>");

            if (caps != null)
            {
                sb.AppendLine("<div class=\"card\"><h2>能力层自检</h2><table>");
                Row(sb, "通过", Convert.ToString(caps.TryGetValue("passed", out var p) ? p : "?") + " / " +
                              Convert.ToString(caps.TryGetValue("total", out var t) ? t : "?"));
                sb.AppendLine("</table></div>");
            }

            sb.AppendLine("<div class=\"foot\">数据源 data\\diagnostics\\ · 由诊断中心协议生成</div>");
            sb.AppendLine("</body></html>");

            File.WriteAllText(ReportFile, sb.ToString(), new UTF8Encoding(false));
            return ActionResult.Success("已生成 " + AppPaths.Relativize(ReportFile));
        }

        private static void Row(StringBuilder sb, string k, string v, string cls = null)
        {
            var c = string.IsNullOrEmpty(cls) ? "" : " class=\"" + cls + "\"";
            sb.AppendLine("<tr><td>" + Html(k) + "</td><td" + c + ">" + Html(v ?? "") + "</td></tr>");
        }

        private static string Html(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        // ------------------------------------------------------------ 探测

        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
        {
            var res = ProtocolStateResult.Of(ProtocolState.NotApplied, "尚未生成诊断报告");
            try
            {
                if (File.Exists(ReportFile))
                {
                    var age = DateTime.Now - File.GetLastWriteTime(ReportFile);
                    res.State = age.TotalHours < 24 ? ProtocolState.Applied : ProtocolState.Partial;
                    res.Summary = $"上次报告：{File.GetLastWriteTime(ReportFile):MM-dd HH:mm}";
                }
            }
            catch { }
            return Task.FromResult(res);
        }
    }
}
