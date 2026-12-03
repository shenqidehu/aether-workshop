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
                Host = AppHost.Create();

                var win = new MainWindow(Host);
                MainWindow = win;
                win.Show();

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
