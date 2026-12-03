using System;

namespace Aether.Foundation
{
    /// <summary>
    /// 极简日志接收器。定义在 Foundation，让 Capabilities 层能记日志
    /// 而不必反向依赖 Core（依赖顺序：Foundation ← Capabilities ← Core ← Shell）。
    /// </summary>
    public interface ILogSink
    {
        void Trace(string msg);
        void Debug(string msg);
        void Info(string msg);
        void Warn(string msg);
        void Error(string msg, Exception ex = null);
    }

    /// <summary>什么都不做的实现，给单元测试和默认参数用。</summary>
    public sealed class NullLogSink : ILogSink
    {
        public static readonly NullLogSink Instance = new NullLogSink();
        public void Trace(string msg) { }
        public void Debug(string msg) { }
        public void Info(string msg) { }
        public void Warn(string msg) { }
        public void Error(string msg, Exception ex = null) { }
    }
}
