using System;
using Aether.Capabilities.Http;
using Aether.Capabilities.Icon;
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
                lock (_lock) { return _http ??= new HttpService(new LogSinkAdapter(_log)); }
            }
        }

        public void Dispose()
        {
            try { _http?.Dispose(); } catch { }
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
