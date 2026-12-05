using System;
using System.Diagnostics;
using Aether.Capabilities.Update;
using Aether.Core.Config;
using Aether.Core.Execution;
using Aether.Core.Logging;
using Aether.Core.Modules;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Shell
{
    /// <summary>
    /// 全局服务容器。轻量手写，不引 DI 框架。
    /// 创建顺序有依赖：Paths → Log → Config → Protocols → Engine → Context。
    /// </summary>
    public sealed class AppHost : IDisposable
    {
        public PathResolver Paths { get; private set; }
        public LogService Log { get; private set; }
        public ConfigStore Config { get; private set; }
        public AppConfig AppConfig { get; private set; }
        public ProtocolManager Protocols { get; private set; }
        public ExecutionEngine Engine { get; private set; }
        public RenderInfo Render { get; private set; }
        public AetherContext Context { get; private set; }

        /// <summary>从 Main 开始的启动计时器，供诊断中心画瀑布图。</summary>
        public Stopwatch StartupWatch { get; } = Stopwatch.StartNew();

        public static AppHost Create()
        {
            var host = new AppHost();

            // 1. 目录
            AppPaths.EnsureAll();

            // 2. 日志（最先可用，后面所有步骤都要记）
            host.Log = new LogService();
            host.Log.Info("=== 银狼 · 以太工坊 启动 ===");
            host.Log.Info($"工具箱目录：{AppPaths.Root}");
            host.Log.Info($"OS：{Env.OSVersionString}  x64={Env.Is64BitOS}  进程 x64={Env.Is64BitProcess}");
            host.Log.Info($"CLR：{Env.CLRVersion}  {Env.FrameworkDescription}");
            host.Log.Info($"管理员：{Elevation.IsAdmin}");

            // 3. 配置
            host.Config = new ConfigStore();
            host.AppConfig = host.Config.Get("app", new AppConfig());
            host.Log.MinLevel = ParseLevel(host.AppConfig.LogLevel);

            // 4. 路径变量
            host.Paths = new PathResolver();

            // 4.5 模块更新：套用上次启动暂存的替换
            //
            // 为什么必须卡在这个位置（Paths 之后、Protocols.Discover() 之前）：
            // ① Discover() 会用 Assembly.LoadFrom 加载 modules\<id>\*.dll，
            //    而 .NET 无法卸载程序集 —— dll 一旦被加载，文件就被进程独占，
            //    之后任何改名 / 删除都是 IOException。所以这里是唯一能换模块目录的时间窗。
            // ② 再往前也不行：CleanupOld / ApplyPending 要读 modules\ 与 data\update\，
            //    这两条路径由 AppPaths 与 PathResolver 给出，得先有它们。
            ModuleInstaller.CleanupOld(host.Log);
            var updateReport = ModuleInstaller.ApplyPending(host.Log);
            if (updateReport.HasChanges)
            {
                host.Log.Info($"模块更新套用结果：成功 {updateReport.AppliedCount} 个" +
                              (updateReport.FailedCount > 0
                                  ? $"，失败 {updateReport.FailedCount} 个（原因见上）"
                                  : string.Empty));
            }

            // 4.6 上一次本体更新的收尾（W6b）：update.cmd 跑完会写 data\update\last-result.txt，
            // 这里读 update.json + 结果标记 —— 成功则清 staging 与 backup，回滚则保留备份并提示。
            try
            {
                var updateCleanup = new PackageInstaller().CleanupAfterUpdate();
                if (updateCleanup.HadPending) host.Log.Info($"本体更新收尾：{updateCleanup.Message}");
            }
            catch (Exception ex)
            {
                host.Log.Warn("本体更新收尾失败（不影响启动）：" + ex.Message);
            }

            // 5. 渲染探测
            host.Render = RenderInfo.Probe();
            host.Log.Info($"渲染：{host.Render.TierDescription}  档位={host.Render.QualityTier}  " +
                          $"Tier=0x{host.Render.TierRaw:X8}  DWM={host.Render.DwmEnabled}  " +
                          $"最大纹理={host.Render.MaxTextureSize}");

            // 6. 协议（传入 PathResolver，让 requires.paths 能被展开判定）
            host.Protocols = new ProtocolManager(host.Log, host.Paths);
            host.Protocols.Discover();

            // 7. 执行引擎
            host.Engine = new ExecutionEngine(host.Log);

            // 8. 上下文
            host.Context = new AetherContext(host.Paths, host.Config, host.Log, host.Render);

            // 9. 把权限解析器接到上下文：从这一步起 Permits 才真正生效
            host.Protocols.Attach(host.Context);

            host.Log.Info($"启动初始化完成，耗时 {host.StartupWatch.ElapsedMilliseconds} ms");
            return host;
        }

        public void SaveAppConfig()
        {
            try { Config.Set("app", AppConfig); } catch { }
        }

        private static LogLevel ParseLevel(string s)
        {
            if (Enum.TryParse<LogLevel>(s, true, out var l)) return l;
            return LogLevel.Info;
        }

        public void Dispose()
        {
            try { SaveAppConfig(); } catch { }
            try { Log?.Info("=== 退出 ==="); } catch { }
            try { Log?.Dispose(); } catch { }
        }
    }
}
