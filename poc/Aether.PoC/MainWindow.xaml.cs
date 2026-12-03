using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
using System.Runtime.InteropServices;

namespace Aether.PoC
{
    public partial class MainWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmIsCompositionEnabled(out bool enabled);

        private string _report = string.Empty;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _report = BuildReport();
                InfoText.Text = _report;
            }
            catch (Exception ex)
            {
                StatusText.Text = "FAILED";
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x72, 0xB6));
                SubStatusText.Text = "信息采集异常";
                InfoText.Text = ex.ToString();
            }

            StartBarAnimation();
        }

        private string BuildReport()
        {
            var sb = new StringBuilder();

            // ---- 运行时 ----
            sb.AppendLine("──────── 运行时 ────────");
            sb.AppendLine(Pad("时间")        + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine(Pad("OS")          + Environment.OSVersion.VersionString);
            sb.AppendLine(Pad("64 位系统")   + Environment.Is64BitOperatingSystem);
            sb.AppendLine(Pad("64 位进程")   + Environment.Is64BitProcess);
            sb.AppendLine(Pad("CLR 版本")    + Environment.Version);
            sb.AppendLine(Pad("进程架构")    + RuntimeInformation.ProcessArchitecture);
            sb.AppendLine(Pad("框架描述")    + RuntimeInformation.FrameworkDescription);
            sb.AppendLine(Pad("运行时目录")  + RuntimeEnvironment.GetRuntimeDirectory());
            sb.AppendLine(Pad("exe 路径")    + System.Reflection.Assembly.GetEntryAssembly().Location);
            sb.AppendLine(Pad("工作目录")    + Environment.CurrentDirectory);
            sb.AppendLine(Pad("是否 64 位 OS") + Environment.Is64BitOperatingSystem);

            // ---- 渲染 ----
            sb.AppendLine();
            sb.AppendLine("──────── 渲染 ────────");
            int tierRaw = (int)RenderCapability.Tier;
            int tierLvl = tierRaw >> 16;
            sb.AppendLine(Pad("Tier 原始值")  + "0x" + tierRaw.ToString("X8"));
            sb.AppendLine(Pad("Tier 层")      + tierLvl + (tierLvl >= 2 ? "（完全硬件加速）" : tierLvl == 1 ? "（部分硬件加速）" : "（软件渲染）"));
            sb.AppendLine(Pad("最大纹理尺寸") + RenderCapability.MaxHardwareTextureSize);
            sb.AppendLine(Pad("DWM 合成")     + DwmState());

            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                sb.AppendLine(Pad("DPI 缩放") + dpi.DpiScaleX.ToString("0.00") + " x " + dpi.DpiScaleY.ToString("0.00"));
            }
            catch { sb.AppendLine(Pad("DPI 缩放") + "读取失败"); }

            sb.AppendLine(Pad("主屏尺寸") + SystemParameters.PrimaryScreenWidth + " x " + SystemParameters.PrimaryScreenHeight);
            sb.AppendLine(Pad("虚拟屏尺寸") + SystemParameters.VirtualScreenWidth + " x " + SystemParameters.VirtualScreenHeight);

            // ---- 触摸 ----
            sb.AppendLine();
            sb.AppendLine("──────── 输入设备 ────────");
            try
            {
                int tc = Tablet.TabletDevices.Count;
                sb.AppendLine(Pad("Tablet 设备数") + tc + (tc > 0 ? "（支持触控/手写）" : "（无）"));
                for (int i = 0; i < tc; i++)
                {
                    sb.AppendLine("    [" + i + "] " + Tablet.TabletDevices[i].Name);
                }
            }
            catch { sb.AppendLine(Pad("Tablet 设备数") + "读取失败"); }

            // ---- 磁盘 ----
            sb.AppendLine();
            sb.AppendLine("──────── 磁盘 ────────");
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    if (!d.IsReady) continue;
                    sb.AppendLine("    " + d.Name.PadRight(6) +
                                  " 总 " + (d.TotalSize / 1024.0 / 1024 / 1024).ToString("N1") + " GB" +
                                  "  可用 " + (d.AvailableFreeSpace / 1024.0 / 1024 / 1024).ToString("N1") + " GB" +
                                  "  [" + d.DriveFormat + "]");
                }
                catch { }
            }

            // ---- 判定 ----
            sb.AppendLine();
            sb.AppendLine("──────── 判定 ────────");
            bool ok = Environment.Version.Major >= 6;
            sb.AppendLine(Pad("PoC 结论") + (ok ? "✔ .NET 6 运行时加载成功" : "✘ 运行时版本异常"));
            sb.AppendLine(Pad("渲染结论") + (tierLvl >= 1 ? "✔ 有硬件加速" : "⚠ 软件渲染（仍可用，但 UI 会降级）"));

            return sb.ToString();
        }

        private static string Pad(string k)
        {
            // 简单对齐：中文字符按 2 格算
            int width = 0;
            foreach (var c in k) width += (c > 0x7F) ? 2 : 1;
            int need = 26 - width;
            if (need < 1) need = 1;
            return k + new string(' ', need) + ": ";
        }

        private string DwmState()
        {
            try
            {
                bool enabled;
                int hr = DwmIsCompositionEnabled(out enabled);
                if (hr != 0) return "调用失败 hr=0x" + hr.ToString("X8");
                return enabled ? "开启（Aero）" : "关闭（Basic/Classic）";
            }
            catch (Exception ex)
            {
                return "异常: " + ex.Message;
            }
        }

        private void StartBarAnimation()
        {
            try
            {
                double max = BarCanvas.ActualWidth - BarDot.Width;
                if (max <= 10) max = 400;

                var anim = new DoubleAnimation
                {
                    From = 0,
                    To = max,
                    Duration = TimeSpan.FromSeconds(1.6),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                BarTransform.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            catch { }
        }

        private void WriteBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string path = Path.Combine(dir, "poc-result.txt");
                File.WriteAllText(path, _report, Encoding.UTF8);
                SubStatusText.Text = "✔ 已写入 " + path;
                SubStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            }
            catch (Exception ex)
            {
                SubStatusText.Text = "✘ 写入失败：" + ex.Message;
                SubStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x72, 0xB6));
            }
        }

        private void CopyBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_report);
                SubStatusText.Text = "✔ 已复制到剪贴板";
                SubStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            }
            catch (Exception ex)
            {
                SubStatusText.Text = "✘ 复制失败：" + ex.Message;
            }
        }
    }
}
