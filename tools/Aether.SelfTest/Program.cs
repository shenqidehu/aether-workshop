using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Registry;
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
                var hash = Capabilities.Crypto.CryptoService.Sha256File(exe);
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
                var made = Capabilities.Archive.ArchiveService.CreateZip(zip, srcDir);
                var entries = Capabilities.Archive.ArchiveService.ListEntries(zip);
                var ok = made && entries.Count == 1;
                Report("Archive", ok, ok ? "打包/列举正常" : "失败");
                try { File.Delete(zip); Directory.Delete(srcDir, true); } catch { }
                if (ok) pass++; else fail++;
            }
            catch (Exception ex) { Report("Archive", false, ex.Message); fail++; }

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
                var wpDir = Path.Combine(AppPaths.Root, "wallpapers");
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

            // ---- 走完整执行流水线 ----
            Console.WriteLine("---- 执行诊断协议（Validate → Plan → Execute → Probe）----");
            Console.WriteLine();

            var proto = new DiagnosticsProtocol();
            var engine = new ExecutionEngine(log);
            var report = await engine.RunAsync(proto, ctx, false, null, CancellationToken.None);

            Console.WriteLine();
            Console.WriteLine("---- 结果 ----");
            Console.WriteLine($"协议      : {report.ProtocolId}");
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
            var allOk = fail == 0 && modFail == 0 && btyFail == 0 && optFail == 0 && report.FailCount == 0;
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
