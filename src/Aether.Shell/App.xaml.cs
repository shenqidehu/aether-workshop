using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Aether.Foundation;

namespace Aether.Shell
{
    public partial class App : Application
    {
        public static AppHost Host { get; private set; }

        private static readonly string CrashLogPath =
            Path.Combine(AppPaths.Logs, "crash-" + DateTime.Now.ToString("yyyyMMdd") + ".log");

        protected override void OnStartup(StartupEventArgs e)
        {
            // 全局异常钩子必须在任何业务代码之前挂上
            AppDomain.CurrentDomain.UnhandledException += OnDomainException;
            DispatcherUnhandledException += OnDispatcherException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnTaskException;

            base.OnStartup(e);

            try
            {
                // ---- 开屏：入场动画（≤ 200 ms）播完再开始初始化 ----
                // 顺序硬约束（ShutdownMode=OnMainWindowClose）：
                //   splash.Show() → 初始化 → MainWindow = win → win.Show() → splash.Close()
                // 先 Show 的窗口会被自动设为 Application.MainWindow，
                // 若在 MainWindow = win 之前关掉 Splash，进程会直接退出。
                var splash = new SplashWindow();
                splash.ShowAndWaitEntry();          // 内部已推帧，窗口真的画出来了
                Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                Host = AppHost.Create();
                ApplyEffectsForTier(Host?.Render?.QualityTier);

                // 初始化比开屏动画还快（实测 165 ms vs 180 ms），不补等的话开屏一闪而过。
                // 补足到 600 ms 再放主窗口，仍在「开屏 ≤ 800 ms」的硬约束内。
                splash.HoldUntilMinVisible();

                var win = new MainWindow(Host);
                MainWindow = win;
                win.Show();

                splash.Close();
                Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                var ms = Host.StartupWatch.ElapsedMilliseconds;
                Host.Log.Info($"主窗口已显示，总启动耗时 {ms} ms");
                WriteStartupPoint(ms);
            }
            catch (Exception ex)
            {
                WriteCrash("启动失败", ex);
                MessageBox.Show(
                    "启动失败：\n\n" + ex.Message + "\n\n详细信息已写入：\n" + CrashLogPath,
                    "银狼 · 以太工坊",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { Host?.Dispose(); } catch { }
            base.OnExit(e);
        }

        // ------------------------------------------------------------ 档位接线

        /// <summary>
        /// 按渲染档位替换 Effects 字典：Effects.Full → Effects.Lite / Effects.None。
        /// 「按位置替换那一个字典」，不是往上叠 —— 叠上去 Full 的效果会盖住 None。
        /// 档位只在主窗口创建前判定；开屏在 Host 之前创建，固定用最轻动画，不受档位影响。
        /// </summary>
        private void ApplyEffectsForTier(char? tier)
        {
            if (tier == null) return;

            string target;
            switch (tier.Value)
            {
                case 'A': target = "Themes/Effects.Full.xaml"; break;   // 已是默认，无需换
                case 'B': target = "Themes/Effects.Lite.xaml"; break;
                default:  target = "Themes/Effects.None.xaml"; break;   // C / D
            }

            var dicts = Resources.MergedDictionaries;
            for (int i = 0; i < dicts.Count; i++)
            {
                var src = dicts[i].Source;
                if (src == null) continue;
                if (!src.OriginalString.EndsWith("Themes/Effects.Full.xaml", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (target.EndsWith("Full.xaml", StringComparison.OrdinalIgnoreCase)) return;

                dicts[i] = new ResourceDictionary { Source = new Uri(target, UriKind.Relative) };
                return;
            }
        }

        // ------------------------------------------------------------ 异常

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            WriteCrash("UI 线程未处理异常", e.Exception);
            try { Host?.Log?.Fatal("UI 线程未处理异常", null, e.Exception); } catch { }

            // 不让程序直接死掉，给用户一个选择
            var r = MessageBox.Show(
                "出现未处理的错误：\n\n" + e.Exception.Message +
                "\n\n是否继续运行？（详细信息已写入日志）",
                "银狼 · 以太工坊",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            e.Handled = r == MessageBoxResult.Yes;
        }

        private void OnDomainException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            WriteCrash("后台线程未处理异常", ex);
            try { Host?.Log?.Fatal("后台线程未处理异常", null, ex); } catch { }
        }

        private void OnTaskException(object sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            WriteCrash("Task 未观察异常", e.Exception);
            try { Host?.Log?.Warn("Task 未观察异常：" + e.Exception?.Message); } catch { }
            e.SetObserved();
        }

        // ------------------------------------------------------------ 落盘

        private static void WriteCrash(string title, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Logs);
                var sb = new StringBuilder();
                sb.AppendLine("======================================================");
                sb.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sb.AppendLine("标题: " + title);
                sb.AppendLine("OS  : " + Env.OSVersionString + "  x64=" + Env.Is64BitOS);
                sb.AppendLine("CLR : " + Env.CLRVersion);
                sb.AppendLine("------------------------------------------------------");
                sb.AppendLine(ex?.ToString() ?? "(无异常对象)");

                if (Host?.Log != null)
                {
                    sb.AppendLine("------------------------------------------------------");
                    sb.AppendLine("最近日志：");
                    var snap = Host.Log.Snapshot();
                    int from = Math.Max(0, snap.Count - 200);
                    for (int i = from; i < snap.Count; i++) sb.AppendLine(snap[i].ToString());
                }

                File.AppendAllText(CrashLogPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static void WriteStartupPoint(long ms)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Logs);
                var line = Json.Serialize(new
                {
                    ts = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                    ms,
                    note = "main-window-shown"
                }, false);
                File.AppendAllText(AppPaths.StartupLog, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
