using System;
using Aether.Core.Config;
using Aether.Core.Logging;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>IContext 的默认实现。Shell 层创建一份，传给所有协议。</summary>
    public sealed class AetherContext : IContext
    {
        public PathResolver Paths { get; }
        public ConfigStore Config { get; }
        public LogService Log { get; }
        public bool IsElevated { get; }
        public string SessionId { get; set; } = string.Empty;
        public IRenderInfo Render { get; }

        public AetherContext(PathResolver paths, ConfigStore config, LogService log, IRenderInfo render)
        {
            Paths = paths ?? throw new ArgumentNullException(nameof(paths));
            Config = config ?? throw new ArgumentNullException(nameof(config));
            Log = log ?? throw new ArgumentNullException(nameof(log));
            Render = render;
            IsElevated = Elevation.IsAdmin;
        }
    }
}
