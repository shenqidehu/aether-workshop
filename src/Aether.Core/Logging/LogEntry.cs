using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Aether.Core.Logging
{
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
        Fatal = 5
    }

    /// <summary>一条结构化日志。字段与 docs §8.4 定义一致。</summary>
    public sealed class LogEntry
    {
        public DateTime Ts { get; set; } = DateTime.Now;
        public LogLevel Level { get; set; } = LogLevel.Info;
        public string Protocol { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public int Step { get; set; }
        public string Msg { get; set; } = string.Empty;
        public long Ms { get; set; }
        public object Detail { get; set; }

        [JsonIgnore]
        public string TimeText => Ts.ToString("HH:mm:ss.fff");

        [JsonIgnore]
        public string LevelText => Level switch
        {
            LogLevel.Trace => "TRACE",
            LogLevel.Debug => "DEBUG",
            LogLevel.Info  => "INFO",
            LogLevel.Warn  => "WARN",
            LogLevel.Error => "ERROR",
            LogLevel.Fatal => "FATAL",
            _ => "?"
        };

        public override string ToString()
        {
            var p = string.IsNullOrEmpty(Protocol) ? "" : $"[{Protocol}] ";
            var a = string.IsNullOrEmpty(Action) ? "" : $"{Action} ";
            return $"{TimeText} {LevelText,-5} {p}{a}{Msg}";
        }
    }

    /// <summary>固定容量环形缓冲，满了覆盖最旧的。UI 实时日志用。</summary>
    public sealed class RingBuffer<T>
    {
        private readonly T[] _items;
        private int _head;
        private int _count;
        private readonly object _lock = new object();

        public RingBuffer(int capacity)
        {
            if (capacity <= 0) capacity = 1;
            _items = new T[capacity];
        }

        public int Capacity => _items.Length;
        public int Count { get { lock (_lock) return _count; } }

        public void Add(T item)
        {
            lock (_lock)
            {
                _items[_head] = item;
                _head = (_head + 1) % _items.Length;
                if (_count < _items.Length) _count++;
            }
        }

        /// <summary>按时间顺序返回快照（最旧 -> 最新）。</summary>
        public List<T> Snapshot()
        {
            lock (_lock)
            {
                var list = new List<T>(_count);
                int start = _count < _items.Length ? 0 : _head;
                for (int i = 0; i < _count; i++)
                {
                    list.Add(_items[(start + i) % _items.Length]);
                }
                return list;
            }
        }

        public void Clear()
        {
            lock (_lock) { _head = 0; _count = 0; }
        }
    }
}
