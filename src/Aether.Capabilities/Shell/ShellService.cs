using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Aether.Foundation;

namespace Aether.Capabilities.Shell
{
    /// <summary>一个 .lnk 的可读写视图。</summary>
    public sealed class ShellLink : IDisposable
    {
        private IShellLinkW _link;
        private IPersistFile _file;
        private bool _dirty;

        public string LinkPath { get; private set; }

        public string TargetPath { get; private set; } = string.Empty;
        public string Arguments { get; private set; } = string.Empty;
        public string WorkingDirectory { get; private set; } = string.Empty;
        public string Description { get; private set; } = string.Empty;
        public string IconPath { get; private set; } = string.Empty;
        public int IconIndex { get; private set; }

        private ShellLink() { }

        // ---------------------------------------------------------------- 加载

        public static ShellLink Load(string lnkPath)
        {
            if (string.IsNullOrWhiteSpace(lnkPath)) throw new ArgumentNullException(nameof(lnkPath));
            if (!File.Exists(lnkPath)) throw new FileNotFoundException("快捷方式不存在", lnkPath);

            var sl = new ShellLink { LinkPath = lnkPath };
            sl._link = (IShellLinkW)new ShellLinkCoClass();
            sl._file = (IPersistFile)sl._link;

            sl._file.Load(lnkPath, ShellLinkNative.STGM_READ);
            sl.Refresh();
            return sl;
        }

        private void Refresh()
        {
            var sb = new StringBuilder(1024);

            _link.GetPath(sb, sb.Capacity, IntPtr.Zero, ShellLinkNative.SLGP_UNCPRIORITY);
            TargetPath = sb.ToString();

            sb.Clear();
            _link.GetArguments(sb, sb.Capacity);
            Arguments = sb.ToString();

            sb.Clear();
            _link.GetWorkingDirectory(sb, sb.Capacity);
            WorkingDirectory = sb.ToString();

            sb.Clear();
            _link.GetDescription(sb, sb.Capacity);
            Description = sb.ToString();

            sb.Clear();
            int idx;
            _link.GetIconLocation(sb, sb.Capacity, out idx);
            IconPath = sb.ToString();
            IconIndex = idx;
        }

        // ---------------------------------------------------------------- 修改

        public ShellLink SetIcon(string iconPath, int index = 0)
        {
            _link.SetIconLocation(iconPath ?? string.Empty, index);
            IconPath = iconPath ?? string.Empty;
            IconIndex = index;
            _dirty = true;
            return this;
        }

        public ShellLink SetTarget(string target, string args = null, string workDir = null)
        {
            if (target != null)
            {
                _link.SetPath(target);
                TargetPath = target;
            }
            if (args != null)
            {
                _link.SetArguments(args);
                Arguments = args;
            }
            if (workDir != null)
            {
                _link.SetWorkingDirectory(workDir);
                WorkingDirectory = workDir;
            }
            _dirty = true;
            return this;
        }

        public ShellLink SetDescription(string desc)
        {
            _link.SetDescription(desc ?? string.Empty);
            Description = desc ?? string.Empty;
            _dirty = true;
            return this;
        }

        // ---------------------------------------------------------------- 保存

        public bool Save()
        {
            if (!_dirty) return true;
            try
            {
                _file.Save(LinkPath, true);
                _dirty = false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool SaveAs(string newPath)
        {
            try
            {
                _file.Save(newPath, true);
                return true;
            }
            catch { return false; }
        }

        public void Dispose()
        {
            try { if (_file != null) Marshal.ReleaseComObject(_file); } catch { }
            try { if (_link != null) Marshal.ReleaseComObject(_link); } catch { }
            _file = null;
            _link = null;
        }
    }

    /// <summary>ShellLink COM 类的可创建实例（CLSID_ShellLink）。</summary>
    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    [ClassInterface(ClassInterfaceType.None)]
    internal class ShellLinkCoClass { }

    /// <summary>桌面 .lnk 的扫描结果。</summary>
    public sealed class DesktopLinkInfo
    {
        public string LinkPath { get; set; }
        public string FileName { get; set; }
        public string DisplayName { get; set; }
        public string TargetPath { get; set; }
        public string Arguments { get; set; }
        public string IconPath { get; set; }
        public int IconIndex { get; set; }
        public bool IsPublic { get; set; }
        public bool LoadError { get; set; }
        public string ErrorText { get; set; }

        public override string ToString() => DisplayName + " -> " + TargetPath;
    }

    /// <summary>
    /// 快捷方式能力：枚举桌面 .lnk、改图标、改目标、刷新图标缓存。
    /// </summary>
    public sealed class ShellService
    {
        private readonly ILogSink _log;

        public ShellService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
        }

        // ---------------------------------------------------------------- 桌面

        /// <summary>桌面目录（读注册表，因为可能被重定向）。</summary>
        public static string UserDesktop
        {
            get
            {
                try
                {
                    var p = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrEmpty(p)) return p;
                }
                catch { }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
            }
        }

        public static string PublicDesktop
        {
            get
            {
                try
                {
                    var p = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                    if (!string.IsNullOrEmpty(p)) return p;
                }
                catch { }
                return @"C:\Users\Public\Desktop";
            }
        }

        /// <summary>枚举两个桌面（当前用户 + 公共）上的所有 .lnk。</summary>
        public List<DesktopLinkInfo> EnumerateDesktopLinks()
        {
            var list = new List<DesktopLinkInfo>();
            Collect(Path.Combine(UserDesktop, "*.lnk"), false, list);
            if (!string.Equals(UserDesktop, PublicDesktop, StringComparison.OrdinalIgnoreCase))
            {
                Collect(Path.Combine(PublicDesktop, "*.lnk"), true, list);
            }
            return list;
        }

        private void Collect(string pattern, bool isPublic, List<DesktopLinkInfo> list)
        {
            try
            {
                var dir = Path.GetDirectoryName(pattern);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

                foreach (var f in Directory.GetFiles(dir, "*.lnk"))
                {
                    var info = new DesktopLinkInfo
                    {
                        LinkPath = f,
                        FileName = Path.GetFileNameWithoutExtension(f),
                        DisplayName = Path.GetFileNameWithoutExtension(f),
                        IsPublic = isPublic
                    };

                    try
                    {
                        using var sl = ShellLink.Load(f);
                        info.TargetPath = sl.TargetPath;
                        info.Arguments = sl.Arguments;
                        info.IconPath = sl.IconPath;
                        info.IconIndex = sl.IconIndex;
                        if (!string.IsNullOrWhiteSpace(sl.Description)) info.DisplayName = sl.Description;
                    }
                    catch (Exception ex)
                    {
                        info.LoadError = true;
                        info.ErrorText = ex.Message;
                        _log.Warn($"读取快捷方式失败 {f}: {ex.Message}");
                    }

                    list.Add(info);
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"枚举桌面失败 {pattern}: {ex.Message}");
            }
        }

        // ---------------------------------------------------------------- 改图标

        public bool SetIcon(string lnkPath, string iconPath, int index = 0)
        {
            // W7：能力层权限断言（native 私有动作不经指令表，靠这里兜底）。
            if (!PermissionGuard.Allow(PermissionNames.ShellShortcut, "改快捷方式图标 " + lnkPath, _log))
                return false;

            try
            {
                using var sl = ShellLink.Load(lnkPath);
                sl.SetIcon(iconPath, index);
                var ok = sl.Save();
                if (ok) NotifyItem(lnkPath);
                return ok;
            }
            catch (Exception ex)
            {
                _log.Error($"改图标失败 {lnkPath}: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>把图标恢复成系统默认（清空 IconLocation）。</summary>
        public bool ResetIcon(string lnkPath)
        {
            if (!PermissionGuard.Allow(PermissionNames.ShellShortcut, "还原快捷方式图标 " + lnkPath, _log))
                return false;

            try
            {
                using var sl = ShellLink.Load(lnkPath);
                sl.SetIcon(string.Empty, 0);
                var ok = sl.Save();
                if (ok) NotifyItem(lnkPath);
                return ok;
            }
            catch (Exception ex)
            {
                _log.Error($"还原图标失败 {lnkPath}: {ex.Message}", ex);
                return false;
            }
        }

        /// <summary>读出当前图标位置，用于"是否已应用"的探测。</summary>
        public string GetIconLocation(string lnkPath, out int index)
        {
            index = 0;
            try
            {
                using var sl = ShellLink.Load(lnkPath);
                index = sl.IconIndex;
                return sl.IconPath;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- 新建

        public bool CreateShortcut(string lnkPath, string target, string args = null,
                                   string workDir = null, string iconPath = null, int iconIndex = 0)
        {
            if (!PermissionGuard.Allow(PermissionNames.ShellShortcut, "创建快捷方式 " + lnkPath, _log))
                return false;

            try
            {
                var dir = Path.GetDirectoryName(lnkPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var link = (IShellLinkW)new ShellLinkCoClass();
                try
                {
                    link.SetPath(target ?? string.Empty);
                    if (!string.IsNullOrEmpty(args)) link.SetArguments(args);
                    link.SetWorkingDirectory(string.IsNullOrEmpty(workDir)
                        ? (Path.GetDirectoryName(target) ?? string.Empty)
                        : workDir);
                    if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, iconIndex);

                    var file = (IPersistFile)link;
                    file.Save(lnkPath, true);
                    Marshal.ReleaseComObject(file);
                }
                finally
                {
                    Marshal.ReleaseComObject(link);
                }

                NotifyItem(lnkPath);
                return true;
            }
            catch (Exception ex)
            {
                _log.Error($"新建快捷方式失败 {lnkPath}: {ex.Message}", ex);
                return false;
            }
        }

        // ---------------------------------------------------------------- 刷新

        /// <summary>
        /// 让 Shell 失效图标与缩略图缓存。
        /// SHCNE_ASSOCCHANGED 是官方指定的做法，不需要重启 explorer。
        /// </summary>
        public void NotifyChanged()
        {
            try
            {
                ShellLinkNative.SHChangeNotify(ShellLinkNative.SHCNE_ASSOCCHANGED,
                                               ShellLinkNative.SHCNF_IDLIST,
                                               IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                _log.Warn("刷新图标缓存失败：" + ex.Message);
            }
        }

        /// <summary>只刷新某一个 .lnk，比全局刷新更轻。</summary>
        public void NotifyItem(string lnkPath)
        {
            try
            {
                ShellLinkNative.SHChangeNotify(ShellLinkNative.SHCNE_UPDATEITEM,
                                               ShellLinkNative.SHCNF_PATHW,
                                               lnkPath, IntPtr.Zero);
            }
            catch { }
        }

        public void NotifyDirectory(string dir)
        {
            try
            {
                ShellLinkNative.SHChangeNotify(ShellLinkNative.SHCNE_UPDATEDIR,
                                               ShellLinkNative.SHCNF_PATHW,
                                               dir, IntPtr.Zero);
            }
            catch { }
        }
    }
}
