using System;
using System.Collections.Generic;
using Aether.Capabilities.Archive;
using Aether.Capabilities.Crypto;
using Aether.Capabilities.Http;
using Aether.Capabilities.Icon;
using Aether.Capabilities.Image;
using Aether.Capabilities.Process;
using Aether.Capabilities.Registry;
using Aether.Capabilities.Shell;
using Aether.Capabilities.Wallpaper;
using Aether.Core.Config;
using Aether.Core.Logging;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>
    /// IContext 的默认实现。Shell 层创建一份，传给所有协议。
    /// 能力对象全部延迟创建：没用到就不初始化，省启动时间。
    /// </summary>
    public sealed class AetherContext : IContext, IDisposable
    {
        private readonly LogService _log;
        private readonly object _lock = new object();

        private RegistryService _registry;
        private ShellService _shell;
        private IconService _icon;
        private WallpaperService _wallpaper;
        private ProcessService _processes;
        private HttpService _http;
        private ArchiveService _archive;
        private CryptoService _crypto;
        private ImageService _image;
        private MirrorService _mirror;
        private ILogSink _sink;

        public PathResolver Paths { get; }
        public ConfigStore Config { get; }
        public LogService Log => _log;
        public bool IsElevated { get; }
        public string SessionId { get; set; } = string.Empty;
        public IRenderInfo Render { get; }

        /// <summary>能力层与协议模块共用的日志出口。</summary>
        public ILogSink LogSink => _sink ??= new LogSinkAdapter(_log);

        public AetherContext(PathResolver paths, ConfigStore config, LogService log, IRenderInfo render)
        {
            Paths = paths ?? throw new ArgumentNullException(nameof(paths));
            Config = config ?? throw new ArgumentNullException(nameof(config));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            Render = render;
            IsElevated = Elevation.IsAdmin;
        }

        // ---------------------------------------------------------------- 能力

        public RegistryService Registry
        {
            get
            {
                if (_registry != null) return _registry;
                lock (_lock) { return _registry ??= new RegistryService(new LogSinkAdapter(_log)); }
            }
        }

        public ShellService Shell
        {
            get
            {
                if (_shell != null) return _shell;
                lock (_lock) { return _shell ??= new ShellService(new LogSinkAdapter(_log)); }
            }
        }

        public IconService Icon
        {
            get
            {
                if (_icon != null) return _icon;
                lock (_lock) { return _icon ??= new IconService(new LogSinkAdapter(_log)); }
            }
        }

        public WallpaperService Wallpaper
        {
            get
            {
                if (_wallpaper != null) return _wallpaper;
                lock (_lock) { return _wallpaper ??= new WallpaperService(new LogSinkAdapter(_log), Registry); }
            }
        }

        public ProcessService Processes
        {
            get
            {
                if (_processes != null) return _processes;
                lock (_lock) { return _processes ??= new ProcessService(new LogSinkAdapter(_log)); }
            }
        }

        public HttpService Http
        {
            get
            {
                if (_http != null) return _http;
                lock (_lock)
                {
                    // 把 Mirror / Crypto 显式传进去，保证协议层拿到的和 HttpClient 用的是同一份
                    return _http ??= new HttpService(new LogSinkAdapter(_log), Mirror, Crypto);
                }
            }
        }

        // ---- v0.5.0 扩充 ----

        public ArchiveService Archive
        {
            get
            {
                if (_archive != null) return _archive;
                lock (_lock) { return _archive ??= new ArchiveService(new LogSinkAdapter(_log)); }
            }
        }

        public CryptoService Crypto
        {
            get
            {
                if (_crypto != null) return _crypto;
                lock (_lock) { return _crypto ??= new CryptoService(new LogSinkAdapter(_log)); }
            }
        }

        public MirrorService Mirror
        {
            get
            {
                if (_mirror != null) return _mirror;
                lock (_lock) { return _mirror ??= new MirrorService(new LogSinkAdapter(_log)); }
            }
        }

        public ImageService Image
        {
            get
            {
                if (_image != null) return _image;
                lock (_lock) { return _image ??= new ImageService(new LogSinkAdapter(_log)); }
            }
        }

        public void Dispose()
        {
            try { _http?.Dispose(); } catch { }
        }

        // ---------------------------------------------------------------- 权限

        /// <summary>
        /// 权限查询入口。ProtocolManager 在 Discover 之后注入：
        /// 传入协议 id，返回该协议实际获得的权限集；不认识的 id 返回 null。
        /// </summary>
        public Func<string, IReadOnlyCollection<string>> PermissionResolver { get; set; }

        /// <summary>已登记的权限集数量，供诊断中心展示用。</summary>
        public int PermissionRegistryCount { get; set; }

        public bool Permits(string protocolId, string permission)
        {
            if (string.IsNullOrWhiteSpace(permission)) return true;

            var resolver = PermissionResolver;
            // 没注入解析器 = 没有模块管辖概念（自测、独立工具），放行
            if (resolver == null) return true;

            if (string.IsNullOrWhiteSpace(protocolId)) return true;

            IReadOnlyCollection<string> granted;
            try { granted = resolver(protocolId); }
            catch { return true; }

            // 没登记的协议 = 宿主内部调用，放行（见 IContext.Permits 注释）
            if (granted == null) return true;

            foreach (var g in granted)
            {
                if (string.IsNullOrWhiteSpace(g)) continue;
                var t = g.Trim();
                if (t == "*" || string.Equals(t, permission.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 某协议当前的授予集，供执行链压进 <see cref="Aether.Foundation.ProtocolScope"/>。
        /// 返回 null 表示"不受管辖"（没注入解析器、或该协议没登记）。
        ///
        /// W7 新增。IContext 接口不变 —— 只有默认实现 <see cref="AetherContext"/> 提供这个方法，
        /// 执行链按类型判断取用。
        /// </summary>
        public IReadOnlyCollection<string> GrantedFor(string protocolId)
        {
            var resolver = PermissionResolver;
            if (resolver == null || string.IsNullOrWhiteSpace(protocolId)) return null;
            try { return resolver(protocolId); }
            catch { return null; }
        }
    }

    /// <summary>把 Core 的 LogService 适配成 Foundation 的 ILogSink。</summary>
    internal sealed class LogSinkAdapter : ILogSink
    {
        private readonly LogService _log;
        public LogSinkAdapter(LogService log) { _log = log; }

        public void Trace(string msg) => _log?.Trace(msg);
        public void Debug(string msg) => _log?.Debug(msg);
        public void Info(string msg) => _log?.Info(msg);
        public void Warn(string msg) => _log?.Warn(msg);
        public void Error(string msg, Exception ex = null) => _log?.Error(msg, null, null, ex);
    }
}
