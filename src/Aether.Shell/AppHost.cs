using System;
using System.Diagnostics;
using Aether.Core.Config;
using Aether.Core.Execution;
using Aether.Core.Logging;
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
