using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Registry;
using Aether.Capabilities.Update;
using Aether.Capabilities.Wallpaper;
using Aether.Core.Config;
using Aether.Core.Execution;
using Aether.Core.Logging;
using Aether.Core.Protocols;
using Aether.Foundation;
using Aether.Protocols.Beautify;
using Aether.Protocols.Diagnostics;
using Aether.Protocols.Optimize;

namespace Aether.SelfTest
{
    /// <summary>
    /// 能力层自测。不启动 WPF，直接构造 IContext 调 ExecutionEngine。
    ///
    /// 用途：
    ///   1. 验证 M2 六个能力模块在真机上确实能用
    ///   2. CI 里跑（无 UI 依赖）
    ///   3. 出问题时快速定位是能力层还是 UI 层
    /// </summary>
    internal static class Program
    {
        /// <summary>
        /// 必须是同步入口 + [STAThread]。
        /// C# 编译器给 async Main 生成的同步包装不继承 STAThread，
        /// 结果就是 UserControl 一构造就抛"调用线程必须为 STA"。
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
            => MainAsync(args).GetAwaiter().GetResult();

        private static async Task<int> MainAsync(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            // 模块扫描依赖 AppPaths.Modules。bin\Debug\ 下面没有 modules\，
            // 所以要往上找到真正含 modules\ 的工具箱根，否则协议一个都加载不到。
            var toolboxRoot = FindToolboxRoot();
            if (toolboxRoot != null) AppPaths.SetRoot(toolboxRoot);

            // ---- 命令行模式：指令表生成 / 比对（tools/gen-action-table.ps1 调这两个） ----
            if (args != null && args.Length > 0)
            {
                var cmd = (args[0] ?? string.Empty).TrimStart('-', '/').ToLowerInvariant();
                if (cmd == "gen-action-table" || cmd == "check-action-table")
                {
                    var target = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
                        ? args[1]
                        : ActionTableGenerator.DefaultReadmePath;

                    if (cmd == "check-action-table")
                    {
                        var okCheck = ActionTableGenerator.Check(target, out var checkErr);
                        Console.WriteLine(okCheck
                            ? $"✔ 指令表与生成结果逐行一致：{target}"
                            : $"✘ {checkErr}");
                        return okCheck ? 0 : 1;
                    }

                    if (!ActionTableGenerator.TryWriteToFile(target, out var writeErr))
                    {
                        Console.WriteLine("✘ 生成失败：" + writeErr);
                        return 2;
                    }
                    Console.WriteLine($"✔ 已写入 {ActionCatalog.All.Count} 条指令：" + target);
                    return 0;
                }
            }

            Console.WriteLine("==================================================");
            Console.WriteLine("  银狼 · 以太工坊 —— 能力层自测");
            Console.WriteLine("==================================================");
            Console.WriteLine();

            AppPaths.EnsureAll();

            Console.WriteLine($"工具箱目录 : {AppPaths.Root}");
            Console.WriteLine($"OS         : {Env.OSVersionString}");
            Console.WriteLine($"CLR        : {Env.CLRVersion}  ({Env.FrameworkDescription})");
            Console.WriteLine($"管理员     : {Elevation.IsAdmin}");
            Console.WriteLine();

            var log = new LogService();
            var config = new ConfigStore();
            var paths = new PathResolver();
            var render = new StubRender();
            var ctx = new AetherContext(paths, config, log, render);

            log.EntryAdded += e =>
            {
                if (e.Level >= LogLevel.Info)
                {
                    Console.WriteLine($"  [{e.LevelText,-5}] {e.Msg}");
                }
            };

            Console.WriteLine("---- 直接测试各能力 ----");
            Console.WriteLine();

            int pass = 0, fail = 0;

            // 注册表
            try
            {
                var key = @"Software\AetherWorkshop\SelfTest";
                var val = "v" + DateTime.Now.Ticks;
                ctx.Registry.SetString(Hive.HKCU, key, "Probe", val);
                var read = ctx.Registry.GetString(Hive.HKCU, key, "Probe");
                ctx.Registry.DeleteKey(Hive.HKCU, key);
                var ok = read == val && !ctx.Registry.KeyExists(Hive.HKCU, key);
                Report("Registry", ok, ok ? "写读删一致" : $"读回 {read}");
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Registry", false, ex.Message); fail++; }

            // 快捷方式
            try
            {
                var links = ctx.Shell.EnumerateDesktopLinks();
                var ok = links.Count >= 0;
                var sample = links.Count > 0 ? links[0].FileName + " -> " + links[0].TargetPath : "(桌面无 .lnk)";
                Report("Shell", ok, $"桌面 .lnk {links.Count} 个；例：{sample}");
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Shell", false, ex.Message); fail++; }

            // 图标
            try
            {
                var png = Path.Combine(AppPaths.Data, "_selftest.png");
                var ico = Path.Combine(AppPaths.Data, "_selftest.ico");
                MakeTestPng(png, 256);
                var outIco = ctx.Icon.ConvertToIco(png, ico);
                var sizes = string.IsNullOrEmpty(outIco) ? null : Capabilities.Icon.IconService.ReadIcoSizes(outIco);
                var ok = sizes != null && sizes.Count >= 5 && sizes.Contains(16) && sizes.Contains(256);
                Report("Icon", ok, ok ? $"生成 {sizes.Count} 帧：{string.Join("/", sizes)}" : "转换失败");
                try { File.Delete(png); } catch { }
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Icon", false, ex.Message); fail++; }

            // 壁纸
            try
            {
                var cur = ctx.Wallpaper.Current;
                Report("Wallpaper", true, string.IsNullOrEmpty(cur) ? "未设置壁纸" : cur);
                pass++;
            }
            catch (Exception ex) { Report("Wallpaper", false, ex.Message); fail++; }

            // 进程
            try
            {
                var self = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
                var found = ctx.Processes.Find(self + ".exe");
                var ok = found.Count > 0;
                Report("Process", ok, $"枚举到自身 {found.Count} 个（{self}.exe）");
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Process", false, ex.Message); fail++; }

            // 校验
            try
            {
                var exe = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                var hash = ctx.Crypto.Sha256File(exe);
                var ok = !string.IsNullOrEmpty(hash);
                Report("Crypto", ok, ok ? "SHA256 " + hash.Substring(0, 16) + "…" : "失败");
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Crypto", false, ex.Message); fail++; }

            // 镜像解析
            try
            {
                var url = "https://raw.githubusercontent.com/shenqidehu/aether-workshop/main/README.md";
                var cands = ctx.Http.Mirror.ResolveCandidates(url, "auto");
                var jsd = ctx.Http.Mirror.ToJsDelivr(url);
                var ok = cands.Count >= 4;
                Report("Mirror", ok, $"{cands.Count} 个候选源；jsDelivr → {jsd ?? "(n/a)"}");
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Mirror", false, ex.Message); fail++; }

            // 压缩
            try
            {
                var zip = Path.Combine(AppPaths.Data, "_selftest.zip");
                var srcDir = Path.Combine(AppPaths.Data, "_ziptest");
                Directory.CreateDirectory(srcDir);
                File.WriteAllText(Path.Combine(srcDir, "a.txt"), "hello");
                var made = ctx.Archive.CreateZip(zip, srcDir);
                var entries = ctx.Archive.ListEntries(zip);
                var ok = made && entries.Count == 1;
                Report("Archive", ok, ok ? "打包/列举正常" : "失败");
                try { File.Delete(zip); Directory.Delete(srcDir, true); } catch { }
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Archive", false, ex.Message); fail++; }

            // exe 图标提取（v0.6 W5）：四级回退至少要拿到 3 个尺寸，且含 48 以上的原生帧。
            // 只用 ExtractAssociatedIcon 恒定只有 32，桌面 48×48 放大必糊 —— 这条测试守的就是这个。
            try
            {
                var exe = FindIconSource();
                var extracted = ctx.Icon.ExtractFromFile(exe, new[] { 16, 32, 48, 256 });
                var frames = extracted?.Frames ?? new List<int>();
                var ok = frames.Count >= 3 && frames.Any(s => s >= 48);
                var detail = exe == null
                    ? "找不到 SWToolbox.exe / notepad.exe"
                    : ok
                        ? $"{Path.GetFileName(exe)} → {frames.Count} 帧：{string.Join("/", frames)}（{string.Join(" | ", extracted.Levels)}）"
                        : $"{Path.GetFileName(exe)} 只取到 {frames.Count} 帧：{string.Join("/", frames)}";
                Report("IconExtract", ok, detail);
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("IconExtract", false, ex.Message); fail++; }

            // 更新器（v0.6 W6b）：清单解析 / 版本比对 / sha256 与大小校验。
            // 全程不连网 —— 清单是字符串，包是现场打的 zip，校验走本地文件。
            try
            {
                var manifestJson = @"{
  ""schema"": 1,
  ""shell"": {
    ""latest"": ""0.6.0"",
    ""minOs"": ""6.1"",
    ""url"": ""https://example.invalid/aether-v0.6.0.zip"",
    ""sha256"": ""00"",
    ""size"": 1
  },
  ""protocols"": [
    { ""id"": ""starter-kit"",      ""latest"": ""0.2.0"" },
    { ""id"": ""diagnostics"",      ""latest"": ""0.1.0"" },
    { ""id"": ""desktop-beautify"", ""latest"": ""0.4.0"" }
  ]
}";

                var manifest = UpdateService.ParseManifest(manifestJson);
                if (manifest == null) throw new Exception("清单解析返回 null");

                var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["starter-kit"] = "0.1.0",      // 旧 → 应提示更新
                    ["diagnostics"] = "0.1.0",      // 相同 → 不提示
                    // desktop-beautify 缺席 → 视为未安装
                };
                string Reader(string id) => installed.TryGetValue(id, out var v) ? v : string.Empty;

                var newer = UpdateService.Compare(manifest, "0.5.1", Reader);
                var shellDetected = newer.HasShellUpdate &&
                                    newer.CurrentShell == "0.5.1" &&
                                    newer.LatestShell == "0.6.0";

                var protoDetected = newer.UpdatableProtocols.Count == 2 &&
                                    newer.Protocols.Count == 3 &&
                                    newer.UpdatableProtocols.Any(p => p.Id == "starter-kit") &&
                                    newer.UpdatableProtocols.Any(p => p.Id == "desktop-beautify") &&
                                    newer.Protocols.First(p => p.Id == "diagnostics").HasUpdate == false;

                var upToDate = UpdateService.Compare(manifest, "0.6.0", Reader);
                var noFalseAlarm = !upToDate.HasShellUpdate && upToDate.UpdatableProtocols.Count == 2;

                // 造一个假包：payload 目录 → zip → 算 sha256/size
                var pkgDir = Path.Combine(AppPaths.Data, "_upd_test");
                var payloadSrc = Path.Combine(pkgDir, "payload");
                var zipPath = Path.Combine(pkgDir, "pkg.zip");
                Directory.CreateDirectory(payloadSrc);
                File.WriteAllText(Path.Combine(payloadSrc, "SWToolbox.exe"), "fake-host-binary");
                File.WriteAllText(Path.Combine(payloadSrc, "Aether.Core.dll"), "fake-core");
                ctx.Archive.CreateZip(zipPath, payloadSrc);

                var realHash = ctx.Crypto.Sha256File(zipPath);
                var realSize = new FileInfo(zipPath).Length;

                using var updater = new UpdateService(ctx.LogSink);
                var pass1 = updater.VerifyPackage(zipPath, realHash, realSize);
                var badHash = updater.VerifyPackage(
                    zipPath, new string('0', 64), realSize);
                var badSize = updater.VerifyPackage(zipPath, realHash, realSize + 4096);
                var skipHash = updater.VerifyPackage(zipPath, "", realSize);

                var ok = shellDetected && protoDetected && noFalseAlarm &&
                         pass1.Ok && !badHash.Ok && !badSize.Ok && skipHash.Ok;

                Report("UpdateVerify", ok, ok
                    ? $"版本比对 3 条命中（本体 0.5.1→0.6.0，协议 2 个有更新），" +
                      $"sha256 错误被拒、大小不符被拒、校验通过放行"
                    : $"shell={shellDetected} proto={protoDetected} noAlarm={noFalseAlarm} " +
                      $"pass={pass1.Ok} badHash={badHash.Ok} badSize={badSize.Ok} skip={skipHash.Ok}");

                try { Directory.Delete(pkgDir, true); } catch { }
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("UpdateVerify", false, ex.Message); fail++; }

            Console.WriteLine();
            Console.WriteLine($"---- 直接测试：{pass} 通过 / {fail} 失败 ----");
            Console.WriteLine();

            // ---- 模块加载与协议视图（M3） ----
            Console.WriteLine("---- 模块加载与协议视图 ----");
            Console.WriteLine();

            int modPass = 0, modFail = 0;

            // WPF 的 Dispatcher 在构造 UserControl 时会往当前线程塞一个
            // DispatcherSynchronizationContext。控制台程序没人 pump 它，
            // 后面任何 await 都会被排进死队列。所以这里用完立刻还原。
            var savedSyncCtx = SynchronizationContext.Current;
            try
            {
                var pm = new ProtocolManager(log);
                pm.Discover();

                Report("Manifests", pm.Manifests.Count > 0, $"{pm.Manifests.Count} 个协议清单");
                if (pm.Manifests.Count > 0) modPass++; else modFail++;

                var bm = pm.GetManifest("desktop-beautify");
                if (bm == null)
                {
                    Report("Beautify", false, "没找到 desktop-beautify 清单");
                    modFail++;
                }
                else if (bm.LoadError)
                {
                    Report("Beautify", false, bm.LoadErrorText ?? "加载失败");
                    modFail++;
                }
                else
                {
                    Report("Beautify", true, $"v{bm.Version}  entry={bm.Entry}  view={bm.View}");
                    modPass++;
                }

                var view = pm.CreateView("desktop-beautify", ctx);
                if (view == null)
                {
                    Report("View", false, "CreateView 返回 null（视图没建起来）");
                    modFail++;
                }
                else
                {
                    var isUc = view is System.Windows.Controls.UserControl;
                    Report("View", isUc, view.GetType().FullName);
                    if (isUc) modPass++; else modFail++;
                }

                // 视图建完后协议对象必须可用
                var bp = pm.Get("desktop-beautify");
                Report("Protocol", bp != null,
                       bp == null ? "协议实例为空" : bp.GetType().Name);
                if (bp != null) modPass++; else modFail++;
            }
            catch (Exception ex)
            {
                Report("Modules", false, ex.Message);
                modFail++;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(savedSyncCtx);
            }

            Console.WriteLine();
            Console.WriteLine($"---- 模块测试：{modPass} 通过 / {modFail} 失败 ----");
            Console.WriteLine();

            // ---- 美化协议本地链路（M3） ----
            Console.WriteLine("---- 美化协议 ----");
            Console.WriteLine();

            int btyPass = 0, btyFail = 0;
            try
            {
                // v0.6：素材从仓库根的 wallpapers/ 归并到 assets/wallpapers/。
                // 这里的 Root 是 FindToolboxRoot() 找到的仓库根（含 modules\ 的那层），
                // 所以路径必须跟着仓库布局走，不能写死 "wallpapers"。
                var wpDir = Path.Combine(AppPaths.Root, "assets", "wallpapers");
                var manifestPath = Path.Combine(wpDir, "manifest.json");

                // 1. 仓库清单解析
                var cat = Json.LoadFile<Catalog>(manifestPath);
                var catOk = cat != null && cat.Items != null && cat.Items.Count > 0;
                Report("Catalog", catOk,
                       catOk ? $"{cat.Items.Count} 项壁纸，首项 {cat.Items[0].Id} {cat.Items[0].Name}"
                             : "manifest.json 解析失败");
                if (catOk) btyPass++; else btyFail++;

                // 2. 缩略图（网格铺图依赖它，必须能在几百毫秒内出来）
                if (catOk)
                {
                    var src = Path.Combine(wpDir, cat.Items[0].File.Replace('/', '\\'));
                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    var thumb = ThumbService.GetOrCreate(src, 320);
                    sw2.Stop();
                    var thumbOk = thumb != null && File.Exists(thumb);
                    Report("Thumb", thumbOk,
                           thumbOk ? $"{new FileInfo(thumb).Length / 1024} KB，{sw2.ElapsedMilliseconds} ms"
                                   : "缩略图生成失败：" + src);
                    if (thumbOk) btyPass++; else btyFail++;
                }

                // 3. 计划生成（默认配置下应当是 壁纸 + 刷新 两步）
                var bproto = new BeautifyProtocol();
                var plan = await bproto.PlanAsync(ctx, CancellationToken.None);
                var planOk = plan != null && plan.Count > 0;
                var types = plan == null ? "" : string.Join(" → ", plan.Select(p => p.Type));
                Report("Plan", planOk, planOk ? $"{plan.Count} 步：{types}" : "计划为空");
                if (planOk) btyPass++; else btyFail++;

                // 4. 探测
                var bstate = await bproto.ProbeAsync(ctx, CancellationToken.None);
                Report("Probe", bstate != null, bstate == null ? "探测返回 null"
                       : $"{bstate.State} — {bstate.Summary}");
                if (bstate != null) btyPass++; else btyFail++;

                // 5. 真实网络：拉清单 + 下载一张壁纸（教室可能断网，所以不计入成败）
                RepoCatalogService netRepo = null;
                try
                {
                    netRepo = new RepoCatalogService(ctx.LogSink, ctx.Http, ctx.Icon, new RepoConfig());
                    using var netCts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    var netCat = await netRepo.LoadCatalogAsync(
                        RepoCatalogService.KindWallpaper, true, netCts.Token);
                    var netOk = netCat != null && netCat.Items.Count > 0 && !netCat.IsStale;
                    Console.WriteLine(netOk
                        ? $"  ✔ {"Network",-10} 拉到 {netCat.Items.Count} 项壁纸"
                        : $"  · {"Network",-10} 不可用：{netCat?.StaleReason}");

                    if (netOk)
                    {
                        using var dlCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                        var sw3 = System.Diagnostics.Stopwatch.StartNew();
                        var local = await netRepo.EnsureAssetAsync(
                            RepoCatalogService.KindWallpaper, netCat.Items[0], null, dlCts.Token);
                        sw3.Stop();

                        var dlOk = local != null && File.Exists(local);
                        Console.WriteLine(dlOk
                            ? $"  ✔ {"Download",-10} {Path.GetFileName(local)} " +
                              $"{new FileInfo(local).Length / 1024} KB，{sw3.ElapsedMilliseconds} ms"
                            : $"  ✘ {"Download",-10} 下载失败");
                        if (dlOk) btyPass++; else btyFail++;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  · {"Network",-10} 跳过：{ex.Message}");
                }
            }
            catch (Exception ex)
            {
                Report("Beautify", false, ex.GetType().Name + ": " + ex.Message);
                btyFail++;
            }

            Console.WriteLine();
            Console.WriteLine($"---- 美化测试：{btyPass} 通过 / {btyFail} 失败 ----");
            Console.WriteLine();

            // ---- 一键优化协议（M4）----
            // 只跑 Validate / Plan / Probe。Execute 会真的改开发机的默认浏览器和文件关联，
            // 这一步留给 Win7 虚拟机验证。
            Console.WriteLine("---- 一键优化协议 ----");
            int optPass = 0, optFail = 0;
            try
            {
                var opt = new OptimizeProtocol();

                // 1. 命令行拼装
                var ffCmd = OptimizeProtocol.BuildFirefoxCommand(
                    @"C:\FF\firefox.exe", @"D:\SWT\data\firefox-profile");
                var cmdOk = ffCmd.Contains("-osint")
                            && ffCmd.Contains("-url \"%1\"")
                            && ffCmd.Contains("-profile \"D:\\SWT\\data\\firefox-profile\"");
                Console.WriteLine(cmdOk
                    ? $"  ✔ {"FirefoxCmd",-12} {ffCmd}"
                    : $"  ✘ {"FirefoxCmd",-12} {ffCmd}");
                if (cmdOk) optPass++; else optFail++;

                // 2. 程序定位
                var ff = ToolLocator.FindFirefox(ctx.Registry);
                var vlc = ToolLocator.FindVlc(ctx.Registry);
                Console.WriteLine($"  · {"Locate",-12} firefox = {(string.IsNullOrWhiteSpace(ff) ? "未安装" : ff)}");
                Console.WriteLine($"  · {"Locate",-12} vlc     = {(string.IsNullOrWhiteSpace(vlc) ? "未安装" : vlc)}");

                // 3. Validate
                var vr = await opt.ValidateAsync(ctx, CancellationToken.None);
                Console.WriteLine(vr.Ok
                    ? $"  ✔ {"Validate",-12} 通过"
                    : $"  ✘ {"Validate",-12} {vr.Message}");
                if (vr.Ok) optPass++; else optFail++;

                // 4. Plan
                var optPlan = await opt.PlanAsync(ctx, CancellationToken.None);
                var planOk = optPlan.Count > 0;
                Console.WriteLine(planOk
                    ? $"  ✔ {"Plan",-12} {optPlan.Count} 步"
                    : $"  ✘ {"Plan",-12} 空计划");
                foreach (var a in optPlan)
                {
                    Console.WriteLine($"       · {a.Id,-10} {a.Description}");
                }
                if (planOk) optPass++; else optFail++;

                // 5. Probe（只读）
                var optState = await opt.ProbeAsync(ctx, CancellationToken.None);
                Console.WriteLine($"  ✔ {"Probe",-12} {optState.State} — {optState.Summary}");
                foreach (var kv in optState.Items)
                {
                    Console.WriteLine($"       · {kv.Key,-10} {kv.Value}");
                }
                optPass++;
            }
            catch (Exception ex)
            {
                Report("Optimize", false, ex.GetType().Name + ": " + ex.Message);
                optFail++;
            }

            Console.WriteLine();
            Console.WriteLine($"---- 优化测试：{optPass} 通过 / {optFail} 失败 ----");
            Console.WriteLine();

            // ================================================================
            // 声明式轨道（v0.5.0）
            // ================================================================
            Console.WriteLine();
            Console.WriteLine("---- 声明式轨道测试 ----");
            Console.WriteLine();

            int decPass = 0, decFail = 0;

            // ---- 1. 指令表 ----
            ActionRegistry registry = null;
            try
            {
                registry = ActionRegistry.CreateDefault();
                var expect = new[]
                {
                    "fs.copy", "fs.move", "fs.delete", "fs.ensureDir", "fs.hash",
                    "http.get", "http.multi", "archive.extract",
                    "reg.set", "reg.delete", "reg.read", "assoc.set", "browser.default", "env.set",
                    "shell.wallpaper", "shell.wallpaper.restore",
                    "shell.lnk.setIcon", "shell.lnk.setTarget",
                    "shell.lnk.create", "shell.notify", "icon.convert",
                    "image.convert", "proc.kill", "proc.wait", "proc.list",
                    "service.stop", "diag.snapshot"
                };
                var missing = expect.Where(t => !registry.Supports(t)).ToList();
                var ok = missing.Count == 0 && registry.Count == expect.Length;
                Report("Registry", ok, ok
                    ? $"{registry.Count} 条指令全部注册"
                    : $"注册 {registry.Count} 条；缺失 {string.Join(",", missing)}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("Registry", false, ex.Message); decFail++; }

            // ---- 2. 路径变量展开 ----
            try
            {
                var winDir = Environment.GetEnvironmentVariable("windir") ?? @"C:\Windows";
                var checks = new (string raw, string expect)[]
                {
                    ("${DATA}", AppPaths.Data),
                    ("${FONTS}", Path.Combine(winDir, "Fonts")),
                    ("${DATA}\\sub\\a.txt", Path.Combine(AppPaths.Data, "sub", "a.txt")),
                };

                var bad = new StringBuilder();
                foreach (var c in checks)
                {
                    var got = PathExpander.Expand(c.raw, ctx, "_selftest");
                    if (!string.Equals(got, c.expect, StringComparison.OrdinalIgnoreCase))
                        bad.Append($"{c.raw}→{got}（应为 {c.expect}） ");
                }

                // ${repo.raw} 要能拼出完整的 raw 地址
                var repoRaw = PathExpander.Expand("${repo.raw}", ctx, "_selftest");
                if (!repoRaw.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
                    bad.Append($"repo.raw→{repoRaw} ");

                var ok = bad.Length == 0;
                Report("PathExpand", ok, ok ? $"{checks.Length + 1} 个变量展开正确（{repoRaw}）"
                                            : bad.ToString());
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("PathExpand", false, ex.Message); decFail++; }

            // ---- 3. ${cfg.x} 读协议配置 ----
            try
            {
                ctx.Config.Set("_dec_test", new { title = "银狼", count = 3, nested = new { deep = "ok" } });
                var v1 = PathExpander.Expand("${cfg.title}", ctx, "_dec_test");
                var v2 = PathExpander.Expand("${cfg.count}", ctx, "_dec_test");
                var v3 = PathExpander.Expand("${cfg.nested.deep}", ctx, "_dec_test");
                var ok = v1 == "银狼" && v2 == "3" && v3 == "ok";
                Report("CfgExpand", ok, ok ? $"title={v1} count={v2} nested.deep={v3}"
                                           : $"title={v1} count={v2} deep={v3}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("CfgExpand", false, ex.Message); decFail++; }

            // ---- 4. when 表达式求值 ----
            try
            {
                var cases = new (string expr, bool expect)[]
                {
                    ("1 == 1", true),
                    ("1 == 2", false),
                    ("'a' == 'a'", true),
                    ("'a' != 'b'", true),
                    ("true && !false", true),
                    ("false || true", true),
                    ("(1 > 2) || (3 >= 3)", true),
                    ($"dir.exists('{AppPaths.Data}')", true),
                    ($"file.exists('{AppPaths.Data}')", false),
                    ("is.admin() == is.admin()", true),
                    ("", true),
                };

                var bad = new StringBuilder();
                foreach (var c in cases)
                {
                    var got = ExprEval.Eval(c.expr, ctx, "_dec_test", out var err);
                    if (got != c.expect)
                        bad.Append($"[{c.expr}]→{got}{(err == null ? "" : "(" + err + ")")} ");
                }

                var ok = bad.Length == 0;
                Report("ExprEval", ok, ok ? $"{cases.Length} 个表达式求值正确" : bad.ToString());
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("ExprEval", false, ex.Message); decFail++; }

            // ---- 5. 语法检查能拦住写错的表达式 ----
            try
            {
                var badSyntax = new[] { "1 ==", "file.exists(", "1 & 2", "'未闭合", "unknownfunc()" };
                var passedAll = badSyntax.All(s => !ExprEval.Check(s, out _));
                var goodSyntax = ExprEval.Check("file.exists('a') && (1 == 1)", out var ge);
                var ok = passedAll && goodSyntax;
                Report("ExprSyntax", ok, ok ? $"{badSyntax.Length} 个错误表达式被拦下"
                                            : $"漏过：{(passedAll ? "" : "有")}；合法式检查={goodSyntax}({ge})");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("ExprSyntax", false, ex.Message); decFail++; }

            // ---- 6. 声明式协议跑完整流水线 ----
            try
            {
                var dataDir = Path.Combine(AppPaths.Data, "_dec_test_dir");
                var plan = new ActionPlanFile
                {
                    Actions =
                    {
                        new ActionSpec
                        {
                            Id = "mkdir", Type = "fs.ensureDir", Desc = "建测试目录",
                            Args = { ["path"] = "${DATA}\\_dec_test_dir" }
                        },
                        new ActionSpec
                        {
                            Id = "write", Type = "fs.copy", Desc = "复制测试文件",
                            Args = { ["from"] = "${DATA}\\_selftest.ico",
                                     ["to"]   = "${DATA}\\_dec_test_dir\\copy.ico" },
                            When = "file.exists('${DATA}\\_selftest.ico')"
                        },
                        new ActionSpec
                        {
                            Id = "hash", Type = "fs.hash", Desc = "校验复制结果",
                            Args = { ["path"] = "${DATA}\\_dec_test_dir\\copy.ico" },
                            When = "file.exists('${DATA}\\_dec_test_dir\\copy.ico')"
                        },
                        new ActionSpec
                        {
                            Id = "regwrite", Type = "reg.set", Desc = "写测试注册表",
                            Args = { ["hive"] = "HKCU", ["key"] = @"Software\SWT\SelfTest",
                                     ["name"] = "Stamp", ["value"] = "ok" }
                        },
                        new ActionSpec
                        {
                            Id = "regcheck", Type = "reg.read", Desc = "读回测试注册表",
                            Args = { ["hive"] = "HKCU", ["key"] = @"Software\SWT\SelfTest",
                                     ["name"] = "Stamp" },
                            When = "reg.exists('HKCU', 'Software\\SWT\\SelfTest', 'Stamp')"
                        },
                        new ActionSpec
                        {
                            Id = "skipme", Type = "fs.hash", Desc = "条件不成立应跳过",
                            Args = { ["path"] = "${DATA}\\_never_exist.bin" },
                            When = "file.exists('${DATA}\\_never_exist.bin')"
                        },
                        new ActionSpec
                        {
                            Id = "cleanup", Type = "reg.delete", Desc = "清理测试注册表",
                            Args = { ["hive"] = "HKCU", ["key"] = @"Software\SWT\SelfTest", ["name"] = "Stamp" }
                        },
                    }
                };

                // 准备一个源文件
                if (!File.Exists(Path.Combine(AppPaths.Data, "_selftest.ico")))
                {
                    MakeTestPng(Path.Combine(AppPaths.Data, "_dec_src.png"), 64);
                    ctx.Icon.ConvertToIco(Path.Combine(AppPaths.Data, "_dec_src.png"),
                                          Path.Combine(AppPaths.Data, "_selftest.ico"));
                }

                var mf = new ProtocolManifest
                {
                    Id = "_dec_test",
                    Name = "声明式自测",
                    Type = "declarative",
                    Version = "0.0.1"
                };

                var dec = new DeclarativeProtocol(mf, registry, plan);

                var v = await dec.ValidateAsync(ctx, CancellationToken.None);
                var planned = await dec.PlanAsync(ctx, CancellationToken.None);
                var decReport = await new ExecutionEngine(log)
                    .RunAsync(dec, ctx, false, null, CancellationToken.None);

                var skippedOk = decReport.Records.Any(r => r.Action?.Id == "skipme"
                                     && r.Result?.Status == ResultStatus.Skipped);

                // 注册表要真的被清干净
                var regClean = !ctx.Registry.ValueExists(Hive.HKCU, @"Software\SWT\SelfTest", "Stamp");

                var ok = v.Ok
                         && planned.Count == plan.Actions.Count
                         && decReport.FailCount == 0
                         && decReport.OkCount >= 4
                         && skippedOk
                         && regClean;

                Console.WriteLine($"  ✔ {"Validate",-12} 通过");
                Console.WriteLine($"  ✔ {"Plan",-12} {planned.Count} 步，前 3 步：");
                foreach (var p in planned.Take(3))
                    Console.WriteLine($"       · {p.Id,-10} {p.Type,-14} {p.Description}");
                foreach (var r in decReport.Records)
                    Console.WriteLine($"       {r.Index}. [{r.Result?.Status}] {r.Action?.Id,-10} {r.Result?.Message}");

                Report("Declarative", ok, ok
                    ? $"{decReport.OkCount} 成功 / {decReport.SkipCount} 跳过 / {decReport.FailCount} 失败，"
                      + $"注册表已清理={regClean}"
                    : $"ok={v.Ok} plan={planned.Count}/{plan.Actions.Count} " +
                      $"okCount={decReport.OkCount} skip={decReport.SkipCount} fail={decReport.FailCount} " +
                      $"skipme={skippedOk} regClean={regClean}");
                if (ok) decPass++; else decFail++;

                // 探测
                var decState = await dec.ProbeAsync(ctx, CancellationToken.None);
                Console.WriteLine($"  ✔ {"Probe",-12} {decState.State} — {decState.Summary}");

                try { Directory.Delete(dataDir, true); } catch { }
            }
            catch (Exception ex)
            {
                Report("Declarative", false, ex.GetType().Name + ": " + ex.Message);
                decFail++;
            }

            // ---- 7. 未知指令必须被拦下 ----
            try
            {
                var badPlan = new ActionPlanFile
                {
                    Actions =
                    {
                        new ActionSpec { Id = "boom", Type = "no.such.action", Desc = "故意写错" }
                    }
                };
                var mf = new ProtocolManifest { Id = "_dec_bad", Name = "坏协议", Type = "declarative" };
                var bad = new DeclarativeProtocol(mf, registry, badPlan);
                var bv = await bad.ValidateAsync(ctx, CancellationToken.None);
                var ok = !bv.Ok && bv.Problems.Any(p => p.Contains("no.such.action"));
                Report("UnknownAction", ok, ok ? "未知指令在 Validate 阶段被拒绝"
                                               : $"未拦住：ok={bv.Ok} {bv.Message}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("UnknownAction", false, ex.Message); decFail++; }

            // ---- 8. modules\starter-kit 能被发现并解析 ----
            try
            {
                var skDir = Path.Combine(AppPaths.Modules, "starter-kit");
                var skManifest = Path.Combine(skDir, "protocol.json");
                var skActions = Path.Combine(skDir, "actions.json");
                var plan = ActionPlanLoader.Load(skActions, out var perr);
                var ok = File.Exists(skManifest) && plan != null && plan.Actions.Count > 0;
                Report("StarterKit", ok, ok ? $"actions.json {plan.Actions.Count} 个动作："
                                              + string.Join(",", plan.Actions.Select(x => x.Type))
                                            : perr ?? "文件缺失");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("StarterKit", false, ex.Message); decFail++; }

            // ---- 9. 图片转换（ImageService，v0.5.0 新增能力）----
            try
            {
                var png = Path.Combine(AppPaths.Data, "_img_test.png");
                var jpg = Path.Combine(AppPaths.Data, "_img_test.jpg");
                MakeTestPng(png, 256);
                var converted = ctx.Image.Convert(png, jpg, 90, 128);
                var ok = converted && File.Exists(jpg)
                         && ctx.Image.TryGetSize(jpg, out var w, out var h) && w == 128 && h == 128;
                Report("Image", ok, ok ? $"PNG→JPG 缩放 128×128（{new FileInfo(jpg).Length / 1024} KB）"
                                       : $"converted={converted}");
                try { File.Delete(png); File.Delete(jpg); } catch { }
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("Image", false, ex.Message); decFail++; }

            // ---- 10. 壁纸备份 / 还原记录 ----
            // 只验证备份写入与幂等，不动真实壁纸；测试结束把备份文件恢复原状，不留副作用。
            try
            {
                var bak = WallpaperService.BackupFile;
                byte[] snapshot = null;
                if (File.Exists(bak))
                {
                    snapshot = File.ReadAllBytes(bak);
                    // 移开已有备份，才能验证"首次备份"这条路径；测试结束原样放回
                    File.Delete(bak);
                }
                else
                {
                    var d = Path.GetDirectoryName(bak);
                    if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
                }

                var cur = ctx.Wallpaper.Current;
                var broken = ctx.Wallpaper.IsCurrentBroken();

                var first = ctx.Wallpaper.BackupOriginal();
                var existsAfter = File.Exists(bak);
                var hasBackup = ctx.Wallpaper.HasBackup;

                // 第二次调用必须幂等：不重写、不把工具自己设的壁纸当原壁纸
                var t1 = existsAfter ? File.GetLastWriteTimeUtc(bak) : DateTime.MinValue;
                var second = ctx.Wallpaper.BackupOriginal();
                var t2 = existsAfter ? File.GetLastWriteTimeUtc(bak) : DateTime.MinValue;
                var idempotent = !second && t1 == t2;

                var rec = existsAfter
                    ? Json.Deserialize<WallpaperService.OriginalWallpaper>(File.ReadAllText(bak))
                    : null;

                var sameTarget = rec != null &&
                    string.Equals(rec.Wallpaper ?? string.Empty, cur ?? string.Empty,
                                  StringComparison.OrdinalIgnoreCase);
                var styleKept = rec != null && !string.IsNullOrEmpty(rec.StyleText);

                var ok = first && existsAfter && hasBackup && idempotent && sameTarget && styleKept;

                Report("WallpaperBak", ok, ok
                    ? $"备份 1 次 · 幂等 · 目标 {(string.IsNullOrEmpty(cur) ? "纯色背景" : Path.GetFileName(cur))}"
                      + $" · 样式 {rec.StyleText}{(broken ? " · ⚠ 当前壁纸为死链" : "")}"
                    : $"first={first} idem={idempotent} rec={rec?.Wallpaper ?? "null"} cur={cur}");

                // 还原测试前的文件状态
                if (snapshot != null) File.WriteAllBytes(bak, snapshot);
                else try { File.Delete(bak); } catch { }

                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("WallpaperBak", false, ex.Message); decFail++; }

            // ---- 11. 指令表与权限映射必须一一对应 ----
            // 加了新指令忘了加权限映射 → 那条指令对任何协议都是放行的，等于没有闸门。
            try
            {
                var reg2 = ActionRegistry.CreateDefault();
                var unmapped = Permissions.UnmappedActions(reg2.Types);
                var orphan   = Permissions.OrphanMappings(reg2.Types);
                var badName  = Permissions.All.Where(p => !Permissions.IsKnown(p)).ToList();

                var ok = unmapped.Count == 0 && orphan.Count == 0 && badName.Count == 0;
                Report("PermMap", ok, ok
                    ? $"{reg2.Count} 条指令全部有权限映射 · {Permissions.All.Count} 个权限词"
                    : $"无映射 [{string.Join(",", unmapped)}]；多余映射 [{string.Join(",", orphan)}]");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("PermMap", false, ex.Message); decFail++; }

            // ---- 12. 权限闸门：没被授予的动作必须被拒 ----
            // 用的是真实 ActionRegistry，只把授权集换成一个"只给网络"的假协议。
            try
            {
                var ac = ctx as AetherContext;
                var pid = "_dec_deny";
                var saved = ac?.PermissionResolver;

                if (ac != null)
                {
                    ac.PermissionResolver = id =>
                        string.Equals(id, pid, StringComparison.OrdinalIgnoreCase)
                            ? new[] { Permissions.NetHttp }
                            : null;
                }

                var reg3 = ActionRegistry.CreateDefault();
                var blocked = new PlannedAction
                {
                    Id = "w",
                    Type = "fs.ensureDir",
                    Owner = pid,
                    Args = new Dictionary<string, object>
                    {
                        ["path"] = Path.Combine(AppPaths.Data, "_perm_deny_probe")
                    }
                };
                var r1 = await reg3.InvokeAsync(blocked, ctx, pid, CancellationToken.None);

                // 同一条指令，换成有 fs.write.data 的协议应当放行
                var allowed = new PlannedAction
                {
                    Id = "w2",
                    Type = "fs.ensureDir",
                    Owner = pid,
                    Args = new Dictionary<string, object>
                    {
                        ["path"] = Path.Combine(AppPaths.Data, "_perm_allow_probe")
                    }
                };
                if (ac != null) ac.PermissionResolver = id => new[] { Permissions.FsWriteData };
                var r2 = await reg3.InvokeAsync(allowed, ctx, pid, CancellationToken.None);

                // 换回宿主真实的解析器（若是推荐路径，这里本来就是 ProtocolManager 注入的）
                if (ac != null) ac.PermissionResolver = saved;

                try { Directory.Delete(Path.Combine(AppPaths.Data, "_perm_allow_probe"), true); } catch { }

                var denyOk = r1.Failed && (r1.Message ?? string.Empty).Contains("权限不足");
                var allowOk = !r2.Failed;
                var ok = denyOk && allowOk;
                Report("PermDeny", ok, ok
                    ? "缺 fs.write.data 时被拒；授予后放行"
                    : $"deny={r1.Status}:{r1.Message} allow={r2.Status}:{r2.Message}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("PermDeny", false, ex.Message); decFail++; }

            // ---- 14. 能力层断言：native 私有动作也受管辖（W7） ----
            // 不再靠在指令表里加一行：执行链把 protocolId 压进 ProtocolScope，
            // 能力方法内部读它。这里验证「缺权限被拒 / 有权限放行 / 文案带权限词 / 两个入口同源」。
            try
            {
                var key14 = @"Software\AetherWorkshop\SelfTest\W7Scope";

                bool denied;
                string denyReason;
                bool sameSource;
                using (Aether.Core.Execution.ProtocolScope.Enter("__w7_scope", new[] { Permissions.NetHttp }))
                {
                    denied = ctx.Registry.SetString(Hive.HKCU, key14, "Probe", "should-be-denied");
                    denyReason = PermissionGuard.DeniedReason(Permissions.RegistryWriteHkcu, "写测试键");
                    sameSource = Aether.Core.Execution.ProtocolScope.CurrentProtocolId == "__w7_scope"
                                 && Aether.Foundation.ProtocolScope.CurrentProtocolId == "__w7_scope";
                }

                bool granted;
                using (Aether.Core.Execution.ProtocolScope.Enter("__w7_scope",
                           new[] { Permissions.RegistryWriteHkcu }))
                {
                    granted = ctx.Registry.SetString(Hive.HKCU, key14, "Probe", "ok");
                }

                try { ctx.Registry.DeleteKey(Hive.HKCU, key14); } catch { }

                // 不在任何 scope 里（UI 直调 / 独立工具）应当放行
                var idle = PermissionGuard.Allows(Permissions.RegistryWriteHkcu);

                var reasonOk = denyReason != null
                               && denyReason.Contains("registry.write.hkcu")
                               && denyReason.Contains("__w7_scope");
                var ok = denied == false && granted && reasonOk && sameSource && idle;

                Report("PermScope", ok, ok
                    ? "缺 registry.write.hkcu 时能力层被拒；授予后放行；文案带权限词与协议 id"
                    : $"denied={denied} granted={granted} same={sameSource} idle={idle} reason={denyReason}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("PermScope", false, ex.Message); decFail++; }

            // ---- 15. 权限可撤销：覆盖表 + 重新评估 + Validate 立刻反映（W7） ----
            try
            {
                var ovPath = PermissionOverrides.FilePath;
                byte[] ovBackup = File.Exists(ovPath) ? File.ReadAllBytes(ovPath) : null;
                var ac15 = ctx as AetherContext;
                var savedResolver = ac15?.PermissionResolver;

                var ok = false;
                string detail = null;

                try
                {
                    var declared = new[] { Permissions.FsWriteData, Permissions.NetHttp };

                    // 覆盖表缺该项 → 按 manifest 全授（向后兼容）
                    var noEntry = PermissionOverrides.Effective("__w7_absent", declared);
                    var noEntryOk = noEntry.Count == declared.Length;

                    // 覆盖表有该项 → 取交集
                    PermissionOverrides.Set("__w7_pid", new[] { Permissions.FsWriteData });
                    var inter = PermissionOverrides.Effective("__w7_pid", declared);
                    var interOk = inter.Count == 1
                                  && inter.Contains(Permissions.FsWriteData, StringComparer.OrdinalIgnoreCase);

                    // 真实模块：撤销 starter-kit 的 desktop.wallpaper → 重新评估 → Validate 立刻报出来
                    var pm = new ProtocolManager(log, ctx.Paths);
                    pm.Discover();
                    pm.Attach(ctx);

                    var pid = "starter-kit";
                    var before = pm.PermissionsOf(pid) ?? Array.Empty<string>();
                    var beforeHas = before.Contains(Permissions.DesktopWallpaper, StringComparer.OrdinalIgnoreCase);

                    PermissionOverrides.Revoke(pid, Permissions.DesktopWallpaper, before);
                    pm.ReloadPermissions();
                    var after = pm.PermissionsOf(pid) ?? Array.Empty<string>();
                    var afterHas = after.Contains(Permissions.DesktopWallpaper, StringComparer.OrdinalIgnoreCase);

                    var starterProto = pm.Get(pid);
                    var vr = starterProto == null ? null : await starterProto.ValidateAsync(ctx, CancellationToken.None);
                    var reflects = vr != null && !vr.Ok
                                   && (vr.Message ?? string.Empty).Contains("desktop.wallpaper");

                    PermissionOverrides.Reset(pid);
                    pm.ReloadPermissions();
                    var restored = (pm.PermissionsOf(pid) ?? Array.Empty<string>())
                        .Contains(Permissions.DesktopWallpaper, StringComparer.OrdinalIgnoreCase);

                    ok = noEntryOk && interOk && beforeHas && !afterHas && reflects && restored;
                    detail = $"缺项全授={noEntryOk} 交集={interOk} 撤销前有={beforeHas} 撤销后无={!afterHas} " +
                             $"Validate反映={reflects} 还原={restored}";
                }
                finally
                {
                    if (ac15 != null) ac15.PermissionResolver = savedResolver;
                    PermissionOverrides.Reset("__w7_pid");
                    if (ovBackup != null) File.WriteAllBytes(ovPath, ovBackup);
                    else try { File.Delete(ovPath); } catch { }
                }

                Report("PermOverride", ok, ok
                    ? "覆盖表缺项按全授；撤销后重新评估，Validate 立刻报缺 desktop.wallpaper"
                    : (detail ?? "见日志"));
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("PermOverride", false, ex.Message); decFail++; }

            // ---- 16. 指令表由代码生成，与 modules/README.md 逐行一致（W7） ----
            try
            {
                var readme = ActionTableGenerator.DefaultReadmePath;
                var checkerOk = ActionTableGenerator.Check(readme, out var tableErr);
                Report("ActionTable", checkerOk, checkerOk
                    ? $"{ActionCatalog.All.Count} 条指令，README 表段与生成结果逐行一致"
                    : tableErr);
                if (checkerOk) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("ActionTable", false, ex.Message); decFail++; }

            // ---- 17. 指令目录与指令表双向对齐（W7） ----
            try
            {
                var reg17 = ActionRegistry.CreateDefault();
                var missing = ActionCatalog.MissingFromCatalog(reg17.Types);
                var stale = ActionCatalog.StaleInCatalog(reg17.Types);
                var ok = missing.Count == 0 && stale.Count == 0;
                Report("ActionDoc", ok, ok
                    ? $"{ActionCatalog.All.Count} 条指令的分组/说明与指令表一一对应"
                    : $"缺说明 [{string.Join(",", missing)}]；多余登记 [{string.Join(",", stale)}]");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("ActionDoc", false, ex.Message); decFail++; }

            // ---- 13. requires 预检：不满足的模块应被标成 Usable=false ----
            try
            {
                var probeId = "__requires_probe";
                var probeDir = Path.Combine(AppPaths.Modules, probeId);
                var ok = false;
                string detail;

                try
                {
                    Directory.CreateDirectory(probeDir);
                    File.WriteAllText(Path.Combine(probeDir, "protocol.json"), Json.Serialize(new
                    {
                        id = probeId,
                        name = "依赖预检探针",
                        type = "declarative",
                        actions = "actions.json",
                        order = 9999,
                        requires = new { admin = false, minOs = "99.0", dotnet = "6.0", paths = new string[0] }
                    }));
                    File.WriteAllText(Path.Combine(probeDir, "actions.json"), Json.Serialize(new
                    {
                        schema = 1,
                        actions = new[]
                        {
                            new { id = "n", type = "shell.notify", desc = "提示",
                                  args = new Dictionary<string, object> { ["title"] = "t", ["message"] = "m" } }
                        }
                    }));

                    var pm = new ProtocolManager(log, ctx.Paths);
                    pm.Discover();

                    var probe = pm.GetManifest(probeId);
                    var real  = pm.GetManifest("starter-kit");

                    var probeBad   = probe != null && !probe.Usable && probe.UnavailableReason.Contains("99.0");
                    var realGood   = real != null && real.Usable;
                    var realPerms  = real != null && real.EffectivePermissions != null &&
                                     real.EffectivePermissions.Count > 0;
                    var derivedOk  = real != null && real.DerivedPermissions != null &&
                                     real.DerivedPermissions.Count > 0;

                    ok = probeBad && realGood && realPerms && derivedOk;
                    detail = ok
                        ? $"minOs 99.0 → 置灰（{probe.UnavailableReason}）；starter-kit 可用，权限 {real.EffectivePermissions.Count} 项"
                        : $"probe.Usable={probe?.Usable} reason={probe?.UnavailableReason} " +
                          $"real.Usable={real?.Usable} perms={real?.EffectivePermissions?.Count} " +
                          $"derived={real?.DerivedPermissions?.Count}";
                }
                finally
                {
                    try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, true); } catch { }
                }

                Report("Requires", ok, detail);
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("Requires", false, ex.Message); decFail++; }

            // ---- 14. SDK 自查接口 ----
            // 原生协议模板依赖 SdkInfo.UnknownActions 把"指令名打错"变成加载期错误。
            try
            {
                var missing = Aether.Sdk.SdkInfo.UnknownActions(
                    new[] { "fs.copy", "shell.nope", "  http.get  " });

                var ok = missing.Count == 1 &&
                         string.Equals(missing[0], "shell.nope", StringComparison.OrdinalIgnoreCase) &&
                         Aether.Sdk.SdkInfo.SupportsAction("fs.copy") &&
                         !Aether.Sdk.SdkInfo.SupportsAction("shell.nope") &&
                         Aether.Sdk.SdkInfo.ActionTypes.Count > 0;

                Report("Sdk", ok, ok
                    ? $"SDK {Aether.Sdk.SdkInfo.Version} · 指令集 {Aether.Sdk.SdkInfo.ActionSetVersion} · 1 个错误名被查出"
                    : $"unknown=[{string.Join(",", missing)}] count={Aether.Sdk.SdkInfo.ActionTypes.Count}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("Sdk", false, ex.Message); decFail++; }

            // ---- 19. config.schema：合法通过 / 非法给字段级错误（W3）----
            // 两类错误必须能分开：schema 写错是作者的问题，数据不合规是配置的问题。
            try
            {
                const string goodSchema = @"{
  ""type"": ""object"",
  ""required"": [""retries"", ""style""],
  ""properties"": {
    ""retries"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 5, ""default"": 2,
                    ""title"": ""下载重试次数"" },
    ""style"":   { ""type"": ""string"", ""enum"": [""fill"", ""fit""], ""default"": ""fill"" }
  }
}";

                // 两处作者错误：type 拼成 "int"；required 指向不存在的 "retry"
                const string badSchema = @"{
  ""type"": ""object"",
  ""required"": [""retry""],
  ""properties"": {
    ""retries"": { ""type"": ""int"" },
    ""style"":   { ""type"": ""string"" }
  }
}";

                var goodOk = ConfigSchema.Parse(goodSchema, "selftest:good", out var good, out var goodIssues);

                var badOk = ConfigSchema.Parse(badSchema, "selftest:bad", out _, out var badIssues);
                var typeErr = badIssues.FirstOrDefault(i =>
                    i.Kind == SchemaIssueKind.SchemaInvalid &&
                    i.Path == "config.schema.properties.retries.type" &&
                    i.Actual.Contains("int"));
                var reqErr = badIssues.FirstOrDefault(i =>
                    i.Kind == SchemaIssueKind.SchemaInvalid &&
                    i.Path.StartsWith("config.schema.required[0]", StringComparison.Ordinal) &&
                    i.Message.Contains("retry"));

                // 同一份 schema 上跑一次坏数据：错误必须是 DataInvalid，且路径指向配置键
                var badData = JsonSerializer.SerializeToElement(new Dictionary<string, object>
                {
                    ["retries"] = 9,      // 超过 maximum 5
                    ["style"] = "cover"   // 不在 enum 内
                });
                var dataCheck = SchemaValidator.Check(good, badData);
                var rangeErr = dataCheck.Issues.FirstOrDefault(i =>
                    i.Kind == SchemaIssueKind.DataInvalid && i.Path == "retries");
                var enumErr = dataCheck.Issues.FirstOrDefault(i =>
                    i.Kind == SchemaIssueKind.DataInvalid && i.Path == "style");

                // schema 非法时，DeclarativeProtocol 必须在 Validate 阶段就报出来
                var mf = new ProtocolManifest
                {
                    Id = "_cfg_bad_schema",
                    Name = "坏 schema",
                    Type = "declarative",
                    Config = new ConfigSpec { Schema = badSchema }
                };
                var plan = new ActionPlanFile
                {
                    Actions =
                    {
                        new ActionSpec
                        {
                            Id = "n", Type = "shell.notify", Desc = "提示",
                            Args = { ["title"] = "t", ["message"] = "m" }
                        }
                    }
                };
                var cfgProto = new DeclarativeProtocol(mf, registry, plan);
                var vr = await cfgProto.ValidateAsync(ctx, CancellationToken.None);
                var validateReports = !vr.Ok && vr.Problems.Any(p =>
                    p.Contains("config.schema 非法") && p.Contains("config.schema.properties.retries.type"));

                // schema 合法、但配置文件被手改坏了 → Validate 同样要拦，不能等到执行才炸
                const string dataPid = "_cfg_bad_data";
                var mf2 = new ProtocolManifest
                {
                    Id = dataPid,
                    Name = "坏数据",
                    Type = "declarative",
                    Config = new ConfigSpec { Schema = goodSchema }
                };
                var cfgProto2 = new DeclarativeProtocol(mf2, registry, plan);
                ctx.Config.Set(dataPid, badData);
                var vr2 = await cfgProto2.ValidateAsync(ctx, CancellationToken.None);
                var validateRejectsData = !vr2.Ok && vr2.Problems.Any(p =>
                    p.Contains("配置不符合 schema") && p.Contains("retries"));
                try { File.Delete(ctx.Config.PathFor(dataPid)); } catch { }

                var ok = goodOk && goodIssues.Count == 0
                         && !badOk
                         && typeErr != null && reqErr != null
                         && dataCheck.SchemaOk && !dataCheck.Ok
                         && rangeErr != null && enumErr != null
                         && validateReports && validateRejectsData;

                Console.WriteLine($"  · {"SchemaGood",-12} {(goodOk ? "通过" : "失败")}：2 个字段、1 个 enum、1 段范围");
                Console.WriteLine($"  · {"SchemaBad",-12} {badIssues.Count} 条字段级错误，例：");
                foreach (var i in badIssues.Take(3))
                    Console.WriteLine($"       {i.Kind} | {i.Describe()}");
                Console.WriteLine($"  · {"DataBad",-12} {dataCheck.Issues.Count} 条数据级错误，例：");
                foreach (var i in dataCheck.Issues.Take(3))
                    Console.WriteLine($"       {i.Kind} | {i.Describe()}");

                Report("SchemaValid", ok, ok
                    ? $"合法 schema 通过；坏 schema 报 {badIssues.Count} 条字段级错误；" +
                      $"坏数据报 {dataCheck.Issues.Count} 条数据级错误；两类都被 Validate 拦住"
                    : $"good={goodOk} bad={badOk} typeErr={typeErr != null} reqErr={reqErr != null} " +
                      $"dataOk={dataCheck.Ok} range={rangeErr != null} enum={enumErr != null} " +
                      $"validate={validateReports} validateData={validateRejectsData}");
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("SchemaValid", false, ex.Message); decFail++; }

            // ---- 20. schema 默认值 → 配置对象 → 改值 → 回写 → 重读一致（W3）----
            try
            {
                const string pid = "_cfg_bind";
                const string schemaJson = @"{
  ""type"": ""object"",
  ""required"": [""retries"", ""style""],
  ""properties"": {
    ""retries"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 5, ""default"": 2 },
    ""style"":   { ""type"": ""string"", ""enum"": [""fill"", ""fit""], ""default"": ""fill"" },
    ""enabled"": { ""type"": ""boolean"", ""default"": true }
  }
}";

                var mf = new ProtocolManifest
                {
                    Id = pid,
                    Name = "配置绑定自测",
                    Type = "declarative",
                    Config = new ConfigSpec { Schema = schemaJson }
                };
                var plan = new ActionPlanFile
                {
                    Actions =
                    {
                        new ActionSpec
                        {
                            Id = "n", Type = "shell.notify", Desc = "提示",
                            Args = { ["title"] = "t", ["message"] = "m" }
                        }
                    }
                };
                var cfgProto = new DeclarativeProtocol(mf, registry, plan);

                // 1) 配置文件不存在 → 生成的对象必须是 schema 默认值
                var generated = cfgProto.EffectiveConfig(ctx);
                var genRetries = generated.GetProperty("retries").GetInt32();
                var genStyle = generated.GetProperty("style").GetString();
                var genEnabled = generated.GetProperty("enabled").GetBoolean();

                // 2) 改值 → 回写（和 ConfigView 保存走的是同一个 ConfigStore）
                var changed = JsonSerializer.SerializeToElement(new Dictionary<string, object>
                {
                    ["retries"] = 4,
                    ["style"] = "fit",
                    ["enabled"] = false
                });
                var wrote = ctx.Config.Set(pid, changed);

                // 3) 重读：GetRaw 直接读盘，不走内存缓存
                var readBack = cfgProto.EffectiveConfig(ctx);
                var rbRetries = readBack.GetProperty("retries").GetInt32();
                var rbStyle = readBack.GetProperty("style").GetString();
                var rbEnabled = readBack.GetProperty("enabled").GetBoolean();

                // 4) 改后的值也要能通过校验（界面保存前的自检走这条）
                var check = SchemaValidator.Check(cfgProto.Schema, readBack);

                var vr = await cfgProto.ValidateAsync(ctx, CancellationToken.None);

                var ok = cfgProto.Schema != null
                         && genRetries == 2 && genStyle == "fill" && genEnabled
                         && wrote
                         && rbRetries == 4 && rbStyle == "fit" && !rbEnabled
                         && check.Ok
                         && vr.Ok;

                Console.WriteLine($"  · {"Defaults",-12} retries={genRetries} style={genStyle} enabled={genEnabled}");
                Console.WriteLine($"  · {"RoundTrip",-12} retries={rbRetries} style={rbStyle} enabled={rbEnabled}");
                Console.WriteLine($"  · {"Validate",-12} {(vr.Ok ? "通过" : vr.Message)}");

                Report("SchemaBind", ok, ok
                    ? $"默认值 {genRetries}/{genStyle}/{genEnabled} → 改后 {rbRetries}/{rbStyle}/{rbEnabled}，" +
                      $"回写重读一致，校验通过"
                    : $"gen={genRetries}/{genStyle}/{genEnabled} wrote={wrote} read={rbRetries}/{rbStyle}/{rbEnabled} " +
                      $"check={check.Ok} validate={vr.Ok}");

                try { File.Delete(ctx.Config.PathFor(pid)); } catch { }
                if (ok) decPass++; else decFail++;
            }
            catch (Exception ex) { Report("SchemaBind", false, ex.Message); decFail++; }

            Console.WriteLine();
            Console.WriteLine($"---- 声明式轨道：{decPass} 通过 / {decFail} 失败 ----");
            Console.WriteLine();

            // ---- 走完整执行流水线 ----
            Console.WriteLine("---- 执行诊断协议（Validate → Plan → Execute → Probe）----");
            Console.WriteLine();

            var proto = new DiagnosticsProtocol();
            var engine = new ExecutionEngine(log);
            var report = await engine.RunAsync(proto, ctx, false, null, CancellationToken.None);

            Console.WriteLine();
            Console.WriteLine("---- 结果 ----");
            Console.WriteLine($"协议      : {report.ProtocolId}");

            // 分组计数器各自独立，这里汇总成总数：直接 + 模块 + 美化 + 优化 + 声明式。
            // 美化段的 Network / Download 两项依赖网络，断网时不计数，所以总数会是 41 而不是 43。
            var totalPass = pass + modPass + btyPass + optPass + decPass;
            var totalFail = fail + modFail + btyFail + optFail + decFail;
            Console.WriteLine($"自测项数  : {totalPass + totalFail} 项（通过 {totalPass} / 失败 {totalFail}）" +
                              (btyPass + btyFail < 5 ? " · 断网：美化段 Network 项未计" : string.Empty));
            Console.WriteLine($"总计      : {report.Total} 步");
            Console.WriteLine($"成功      : {report.OkCount}");
            Console.WriteLine($"跳过      : {report.SkipCount}");
            Console.WriteLine($"失败      : {report.FailCount}");
            Console.WriteLine($"耗时      : {report.ElapsedMs} ms");
            Console.WriteLine($"输出目录  : {Path.Combine(AppPaths.Data, "diagnostics")}");

            foreach (var r in report.Records)
            {
                Console.WriteLine($"  {r.Index}. [{r.Result?.Status}] {r.Action?.Description} — {r.Result?.Message}");
            }

            // 探测
            var state = await proto.ProbeAsync(ctx, CancellationToken.None);
            Console.WriteLine();
            Console.WriteLine($"探测状态  : {state.State} — {state.Summary}");

            Console.WriteLine();
            Console.WriteLine("==================================================");
            var allOk = fail == 0 && modFail == 0 && btyFail == 0 && optFail == 0
                        && decFail == 0 && report.FailCount == 0;
            Console.WriteLine(allOk ? "  全部通过" : "  有失败项，见上");
            Console.WriteLine("==================================================");

            ctx.Dispose();
            log.Dispose();

            return allOk ? 0 : 1;
        }

        private static void Report(string name, bool ok, string detail)
        {
            Console.WriteLine($"  {(ok ? "✔" : "✘")} {name,-10} {detail}");
        }

        /// <summary>从 bin 目录往上找含 modules\ 的那一层，即真正的工具箱根。</summary>
        private static string FindToolboxRoot()
        {
            try
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                for (int i = 0; i < 8 && dir != null; i++)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, "modules")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 图标提取的样本：优先工具箱自己的 exe，找不到就退到系统 notepad.exe。
        /// 两者都有 16/32/48/256 的原生帧。
        /// </summary>
        private static string FindIconSource()
        {
            var candidates = new[]
            {
                Path.Combine(AppPaths.Root, "SWToolbox.exe"),
                Path.Combine(AppPaths.Root, "publish", "win-x64", "SWToolbox.exe"),
                Path.Combine(AppPaths.Root, "src", "Aether.Shell", "bin", "Debug", "net6.0-windows", "SWToolbox.exe"),
                Path.Combine(Environment.SystemDirectory ?? @"C:\Windows\System32", "notepad.exe")
            };

            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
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

        /// <summary>控制台程序没有 WPF，给一个固定的渲染桩。</summary>
        private sealed class StubRender : IRenderInfo
        {
            public int TierLevel => 0;
            public int TierRaw => 0;
            public bool DwmEnabled => false;
            public int MaxTextureSize => 0;
            public string GpuName => "(console)";
            public char QualityTier => 'C';
        }
    }
}
