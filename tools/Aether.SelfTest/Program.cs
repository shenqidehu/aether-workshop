using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Registry;
using Aether.Core.Config;
using Aether.Core.Execution;
using Aether.Core.Logging;
using Aether.Core.Protocols;
using Aether.Foundation;
using Aether.Protocols.Diagnostics;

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
        private static async Task<int> Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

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
            var allOk = fail == 0 && report.FailCount == 0;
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
