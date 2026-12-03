using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Aether.PoC
{
    public partial class App : Application
    {
        private static readonly string LogPath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "poc-crash.log");

        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += OnDomainException;
            DispatcherUnhandledException += OnDispatcherException;
            TaskScheduler_Unobserved();

            Write("=== OnStartup OK ===");
            base.OnStartup(e);
        }

        private static void TaskScheduler_Unobserved()
        {
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, a) =>
            {
                Write("[Task] " + a.Exception);
                a.SetObserved();
            };
        }

        private void OnDomainException(object sender, UnhandledExceptionEventArgs e)
        {
            Write("[AppDomain] IsTerminating=" + e.IsTerminating + "\r\n" + e.ExceptionObject);
        }

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Write("[Dispatcher] " + e.Exception);
            MessageBox.Show(e.Exception.ToString(), "PoC 未处理异常");
            e.Handled = true;
        }

        public static void Write(string msg)
        {
            try
            {
                File.AppendAllText(LogPath,
                    "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + msg + "\r\n",
                    Encoding.UTF8);
            }
            catch { }
        }
    }
}
