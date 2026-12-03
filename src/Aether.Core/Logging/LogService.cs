using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Aether.Foundation;

namespace Aether.Core.Logging
{
    /// <summary>
    /// 三层日志：
    ///   1. 内存环形缓冲 5000 条  → UI 实时滚动，零磁盘 IO
    ///   2. data\logs\yyyyMMdd.jsonl → 日滚动，结构化
    ///   3. data\logs\sessions\&lt;id&gt;.jsonl → 单次执行全量
    /// 写入走后台队列，调用方不阻塞。
    /// </summary>
    public sealed class LogService : IDisposable
    {
        public const int RingCapacity = 5000;

        private readonly RingBuffer<LogEntry> _ring = new RingBuffer<LogEntry>(RingCapacity);
        private readonly BlockingCollection<LogEntry> _queue = new BlockingCollection<LogEntry>(4096);
        private readonly Thread _writer;
        private readonly object _fileLock = new object();

        private string _sessionFile;
        private volatile bool _disposed;
        private LogLevel _minLevel = LogLevel.Info;

        /// <summary>每条日志入队后触发。注意：在后台线程上触发，UI 层需自行 marshal。</summary>
        public event Action<LogEntry> EntryAdded;

        public LogService()
        {
            _writer = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "Aether.LogWriter"
            };
            _writer.Start();
        }

        public LogLevel MinLevel
        {
            get => _minLevel;
            set => _minLevel = value;
        }

        public IReadOnlyList<LogEntry> Snapshot() => _ring.Snapshot();

        public void ClearRing() => _ring.Clear();

        // ---------------------------------------------------------------- 写入

        public void Write(LogLevel level, string msg,
                          string protocol = null, string action = null,
                          int step = 0, long ms = 0, object detail = null)
        {
            if (level < _minLevel) return;

            var e = new LogEntry
            {
                Ts = DateTime.Now,
                Level = level,
                Protocol = protocol ?? string.Empty,
                Action = action ?? string.Empty,
                Step = step,
                Msg = msg ?? string.Empty,
                Ms = ms,
                Detail = detail
            };

            _ring.Add(e);
            try { _queue.TryAdd(e); } catch { }

            try { EntryAdded?.Invoke(e); } catch { }
        }

        public void Trace(string msg, string protocol = null, string action = null, object detail = null)
            => Write(LogLevel.Trace, msg, protocol, action, 0, 0, detail);

        public void Debug(string msg, string protocol = null, string action = null, object detail = null)
            => Write(LogLevel.Debug, msg, protocol, action, 0, 0, detail);

        public void Info(string msg, string protocol = null, string action = null, object detail = null)
            => Write(LogLevel.Info, msg, protocol, action, 0, 0, detail);

        public void Warn(string msg, string protocol = null, string action = null, object detail = null)
            => Write(LogLevel.Warn, msg, protocol, action, 0, 0, detail);

        public void Error(string msg, string protocol = null, string action = null,
                          Exception ex = null, object detail = null)
            => Write(LogLevel.Error, msg, protocol, action, 0, 0, detail ?? ex?.ToString());

        public void Fatal(string msg, string protocol = null, Exception ex = null)
            => Write(LogLevel.Fatal, msg, protocol, null, 0, 0, ex?.ToString());

        // ---- 带步骤号与耗时的重载（执行引擎用） ----

        public void Info(string msg, string protocol, string action, int step, long ms, object detail = null)
            => Write(LogLevel.Info, msg, protocol, action, step, ms, detail);

        public void Warn(string msg, string protocol, string action, int step, long ms, object detail = null)
            => Write(LogLevel.Warn, msg, protocol, action, step, ms, detail);

        public void Error(string msg, string protocol, string action, int step, long ms, object detail = null)
            => Write(LogLevel.Error, msg, protocol, action, step, ms, detail);

        // ---------------------------------------------------------------- 会话

        public string BeginSession(string protocolId)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Sessions);
                var id = Env.NewSessionId();
                var safe = string.IsNullOrEmpty(protocolId) ? "misc" : protocolId;
                _sessionFile = Path.Combine(AppPaths.Sessions, $"{id}-{safe}.jsonl");
                Info($"会话开始：{safe}", protocolId, null, new { sessionId = id });
                return id;
            }
            catch
            {
                return string.Empty;
            }
        }

        public void EndSession(string protocolId = null)
        {
            Info("会话结束", protocolId);
            _sessionFile = null;
        }

        // ---------------------------------------------------------------- 后台写

        private void WriterLoop()
        {
            foreach (var e in _queue.GetConsumingEnumerable())
            {
                if (_disposed) break;
                try { AppendToFile(AppPaths.LogFileToday, e); } catch { }
                if (_sessionFile != null)
                {
                    try { AppendToFile(_sessionFile, e); } catch { }
                }
            }
        }

        private void AppendToFile(string path, LogEntry e)
        {
            lock (_fileLock)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(path, Json.Serialize(e, false) + Environment.NewLine, new UTF8Encoding(false));
            }
        }

        // ---------------------------------------------------------------- 导出

        public string ExportRecent(int days = 3)
        {
            var sb = new StringBuilder();
            var logs = AppPaths.Logs;
            if (!Directory.Exists(logs)) return sb.ToString();

            var cutoff = DateTime.Now.Date.AddDays(-(days - 1));
            foreach (var f in Directory.GetFiles(logs, "*.jsonl"))
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (name.Length == 8 && DateTime.TryParseExact(name, "yyyyMMdd",
                            null, System.Globalization.DateTimeStyles.None, out var d))
                    {
                        if (d < cutoff) continue;
                    }
                    sb.AppendLine("### " + Path.GetFileName(f));
                    sb.AppendLine(File.ReadAllText(f));
                }
                catch { }
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _queue.CompleteAdding(); } catch { }
            try { _writer.Join(1500); } catch { }
            try { _queue.Dispose(); } catch { }
        }
    }
}
