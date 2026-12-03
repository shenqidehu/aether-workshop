using System;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;

namespace Aether.Foundation
{
    /// <summary>管理员权限检测与提权重启。</summary>
    public static class Elevation
    {
        private static bool? _isAdmin;

        public static bool IsAdmin
        {
            get
            {
                if (_isAdmin.HasValue) return _isAdmin.Value;
                try
                {
                    using (var id = WindowsIdentity.GetCurrent())
                    {
                        var pr = new WindowsPrincipal(id);
                        _isAdmin = pr.IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch { _isAdmin = false; }
                return _isAdmin.Value;
            }
        }

        /// <summary>以管理员身份重启自己。调用方应在成功后立即退出当前进程。</summary>
        public static bool TryRestartElevated(string extraArgs = null)
        {
            try
            {
                var exe = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(exe)) exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(exe)) return false;

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppPaths.Root
                };
                if (!string.IsNullOrEmpty(extraArgs)) psi.Arguments = extraArgs;

                Process.Start(psi);
                return true;
            }
            catch
            {
                // 用户在 UAC 对话框点了"否"
                return false;
            }
        }
    }
}
