using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Aether.Foundation;

namespace Aether.Capabilities.Update
{
    /// <summary>
    /// 生成 update.cmd（docs/11 §6.2）。
    ///
    /// 约束全部来自目标机，不是偏好：
    ///   · Win7 SP1 没有 curl（1803+ 才有）→ 只用 cmd 内置命令 + tasklist + robocopy + start
    ///   · 自带 updater.exe 要 self-contained（+60 MB）或框架依赖（目标机跑不起来）→ 用脚本
    ///   · 中文 Win7 的控制台代码页是 GBK → 脚本内容必须全是 ASCII，否则中文注释会变乱码，
    ///     乱码出现在 rem 行还算客气，出现在路径里就直接找不到文件
    ///   · 正在运行的 exe 无法覆盖自身 → 脚本先轮询 PID 等宿主退出，再动文件
    ///
    /// 脚本自己算根目录（%~dp0..\..），所以**路径不出现在脚本文本里** ——
    /// 安装路径带中文也不会被 ASCII 编码破坏。
    /// </summary>
    public static class UpdateScript
    {
        public const string FileName = "update.cmd";

        /// <summary>默认等宿主退出的秒数（docs/11 §6.2 的 30 s）。</summary>
        public const int DefaultWaitSeconds = 30;

        /// <summary>脚本放在 update 根下，即在 data\ 里 —— 它不会被 /MIR 替换掉。</summary>
        public static string ScriptPathIn(string root)
            => Path.Combine(root ?? AppPaths.Root, "data", "update", FileName);

        /// <summary>
        /// 生成脚本正文。参数只用来拼命令行，不写进正文（正文里的路径全部由 %~dp0 推出来）。
        /// </summary>
        public static string Build(string fromVer, string toVer, int pid,
                                   string exeName = "SWToolbox.exe",
                                   int waitSeconds = DefaultWaitSeconds)
        {
            var wait = waitSeconds <= 0 ? DefaultWaitSeconds : waitSeconds;

            var sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("setlocal EnableExtensions EnableDelayedExpansion\r\n");
            sb.Append("rem ------------------------------------------------------------------\r\n");
            sb.Append("rem  Aether Workshop self-update helper. ASCII only, Win7 native.\r\n");
            sb.Append("rem  args: %1 pid  %2 fromVer  %3 toVer  %4 exeName\r\n");
            sb.Append("rem ------------------------------------------------------------------\r\n");
            sb.Append("for %%I in (\"%~dp0..\\..\") do set \"ROOT=%%~fI\"\r\n");
            sb.Append("set \"UPD=%ROOT%\\data\\update\"\r\n");
            sb.Append("set \"PIDW=%~1\"\r\n");
            sb.Append("set \"FROM=%~2\"\r\n");
            sb.Append("set \"TO=%~3\"\r\n");
            sb.Append("set \"EXE=%~4\"\r\n");
            sb.Append("if \"%EXE%\"==\"\" set \"EXE=SWToolbox.exe\"\r\n");
            sb.Append("set \"PAY=%UPD%\\staging\\%TO%\\payload\"\r\n");
            sb.Append("set \"BAK=%UPD%\\backup\\%FROM%\"\r\n");
            sb.Append("set \"RES=%UPD%\\last-result.txt\"\r\n");
            sb.Append("echo running>\"%RES%\"\r\n");
            sb.Append("\r\n");
            sb.Append("rem 1. wait for the running host to exit (max " + wait + " s)\r\n");
            sb.Append("if \"%PIDW%\"==\"\" goto gone\r\n");
            sb.Append("if \"%PIDW%\"==\"0\" goto gone\r\n");
            sb.Append("set /a N=0\r\n");
            sb.Append(":wait\r\n");
            sb.Append("tasklist /FI \"PID eq %PIDW%\" /NH 2>nul | find \"%PIDW%\" >nul\r\n");
            sb.Append("if errorlevel 1 goto gone\r\n");
            sb.Append("set /a N+=1\r\n");
            sb.Append("if !N! GEQ " + wait + " goto timeout\r\n");
            sb.Append("ping -n 2 127.0.0.1 >nul\r\n");
            sb.Append("goto wait\r\n");
            sb.Append("\r\n");
            sb.Append(":timeout\r\n");
            sb.Append("echo timeout>\"%RES%\"\r\n");
            sb.Append("exit /b 2\r\n");
            sb.Append("\r\n");
            sb.Append(":gone\r\n");
            sb.Append("rem 2. sanity: the staged payload must look complete\r\n");
            sb.Append("if not exist \"%PAY%\\SWToolbox.exe\" (echo nopayload>\"%RES%\" & exit /b 3)\r\n");
            sb.Append("\r\n");
            sb.Append("rem 3. backup the current install dir (data\\ is excluded)\r\n");
            sb.Append("if exist \"%BAK%\" goto havebak\r\n");
            sb.Append("robocopy \"%ROOT%\" \"%BAK%\" /MIR /R:1 /W:1 /XD \"%ROOT%\\data\" /XD data /NFL /NDL /NJH /NJS /NP >nul\r\n");
            sb.Append("if errorlevel 8 (echo backupfail>\"%RES%\" & exit /b 4)\r\n");
            sb.Append(":havebak\r\n");
            sb.Append("\r\n");
            sb.Append("rem 4. replace: /MIR also removes files the new version dropped\r\n");
            sb.Append("robocopy \"%PAY%\" \"%ROOT%\" /MIR /R:1 /W:1 /XD \"%ROOT%\\data\" /XD data /NFL /NDL /NJH /NJS /NP >nul\r\n");
            sb.Append("if errorlevel 8 goto rollback\r\n");
            sb.Append("rem 4b. the new tree must still be bootable, otherwise undo the whole copy\r\n");
            sb.Append("if not exist \"%ROOT%\\%EXE%\" goto rollback\r\n");
            sb.Append("if not exist \"%ROOT%\\Aether.Core.dll\" goto rollback\r\n");
            sb.Append("if not exist \"%ROOT%\\Aether.Foundation.dll\" goto rollback\r\n");
            sb.Append("\r\n");
            sb.Append("rem 5. launch the new version\r\n");
            sb.Append("echo ok>\"%RES%\"\r\n");
            sb.Append("start \"\" \"%ROOT%\\%EXE%\"\r\n");
            sb.Append("exit /b 0\r\n");
            sb.Append("\r\n");
            sb.Append(":rollback\r\n");
            sb.Append("echo rollback>\"%RES%\"\r\n");
            sb.Append("robocopy \"%BAK%\" \"%ROOT%\" /MIR /R:1 /W:1 /XD \"%ROOT%\\data\" /XD data /NFL /NDL /NJH /NJS /NP >nul\r\n");
            sb.Append("if errorlevel 8 exit /b 6\r\n");
            sb.Append("exit /b 5\r\n");

            return sb.ToString();
        }

        /// <summary>
        /// 写 update.cmd。ASCII + CRLF 落盘；内容里出现非 ASCII 字符直接返回 null，
        /// 宁可让调用方失败，也不要生成一个在 GBK 控制台上乱码的脚本。
        /// </summary>
        public static string Write(string root, string fromVer, string toVer, int pid,
                                   string exeName = "SWToolbox.exe",
                                   int waitSeconds = DefaultWaitSeconds)
        {
            var text = Build(fromVer, toVer, pid, exeName, waitSeconds);
            if (!IsAscii(text)) return null;

            var path = ScriptPathIn(root);
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                // Build 里已经是 CRLF，这里原样写，避免二次转换改坏 > 重定向的空格
                File.WriteAllText(path, text, Encoding.ASCII);
                return path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>脚本正文是否全 ASCII。自测拿它守门。</summary>
        public static bool IsAscii(string text)
        {
            if (text == null) return false;
            foreach (var ch in text)
            {
                if (ch > 0x7E || (ch < 0x20 && ch != '\r' && ch != '\n' && ch != '\t'))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// 启动脚本的 ProcessStartInfo。主程序调用后应立刻退出，
        /// 让脚本的 PID 轮询尽快过关（否则要空等 30 s 才超时）。
        /// </summary>
        public static ProcessStartInfo BuildStartInfo(
            string scriptPath, string fromVer, string toVer, int pid,
            string exeName = "SWToolbox.exe")
        {
            var args = $"/c \"\"{scriptPath}\" {pid} {SanitizeToken(fromVer)} " +
                       $"{SanitizeToken(toVer)} {SanitizeToken(exeName)}\"";

            return new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? AppPaths.Root
            };
        }

        /// <summary>
        /// 版本号 / exe 名要塞进命令行，只允许安全字符：
        /// 引号、&amp;、|、^ 这类在 cmd 里有特殊含义，必须挡掉。
        /// </summary>
        private static string SanitizeToken(string v)
        {
            var s = (v ?? string.Empty).Trim();
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                var ok = (ch >= '0' && ch <= '9') ||
                         (ch >= 'a' && ch <= 'z') ||
                         (ch >= 'A' && ch <= 'Z') ||
                         ch == '.' || ch == '-' || ch == '_' || ch == '\\';
                sb.Append(ok ? ch : '_');
            }
            return sb.ToString();
        }
    }
}
