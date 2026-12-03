using System;

namespace Aether.Foundation
{
    public enum ResultStatus
    {
        Ok = 0,
        Skipped = 1,
        Failed = 2,
        Cancelled = 3
    }

    /// <summary>单个 Action 的执行结果。</summary>
    public sealed class ActionResult
    {
        public ResultStatus Status { get; set; } = ResultStatus.Ok;
        public string Message { get; set; } = string.Empty;
        public object Detail { get; set; }
        public long ElapsedMs { get; set; }
        public Exception Error { get; set; }

        public bool Ok => Status == ResultStatus.Ok;
        public bool Skipped => Status == ResultStatus.Skipped;
        public bool Failed => Status == ResultStatus.Failed;

        public static ActionResult Success(string msg = null) =>
            new ActionResult { Status = ResultStatus.Ok, Message = msg ?? "OK" };

        public static ActionResult Skip(string reason) =>
            new ActionResult { Status = ResultStatus.Skipped, Message = reason ?? "skipped" };

        public static ActionResult Fail(string msg, Exception ex = null) =>
            new ActionResult { Status = ResultStatus.Failed, Message = msg ?? "failed", Error = ex };

        public static ActionResult Cancel() =>
            new ActionResult { Status = ResultStatus.Cancelled, Message = "cancelled" };

        public override string ToString() => $"[{Status}] {Message} ({ElapsedMs}ms)";
    }

    /// <summary>协议环境体检结果。</summary>
    public sealed class ValidateResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
        public System.Collections.Generic.List<string> Problems { get; } = new System.Collections.Generic.List<string>();

        public static ValidateResult Pass() => new ValidateResult { Ok = true };

        public static ValidateResult Reject(string reason, params string[] extra)
        {
            var r = new ValidateResult { Ok = false, Message = reason };
            if (!string.IsNullOrEmpty(reason)) r.Problems.Add(reason);
            if (extra != null) r.Problems.AddRange(extra);
            return r;
        }
    }

    /// <summary>当前系统上这个协议的生效状态。</summary>
    public enum ProtocolState
    {
        Unknown = 0,
        NotApplied = 1,
        Partial = 2,
        Applied = 3
    }

    public sealed class ProtocolStateResult
    {
        public ProtocolState State { get; set; } = ProtocolState.Unknown;
        public string Summary { get; set; } = string.Empty;

        /// <summary>逐项状态，key 是子项 id，value 是该项状态。</summary>
        public System.Collections.Generic.Dictionary<string, ProtocolState> Items { get; }
            = new System.Collections.Generic.Dictionary<string, ProtocolState>(StringComparer.OrdinalIgnoreCase);

        public static ProtocolStateResult Of(ProtocolState s, string summary = null) =>
            new ProtocolStateResult { State = s, Summary = summary ?? string.Empty };
    }

    public sealed class RollbackResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
        public int RestoredCount { get; set; }
    }

    /// <summary>单步进度，供 UI 绑定。</summary>
    public sealed class StepProgress
    {
        public int Index { get; set; }
        public int Total { get; set; }
        public string ActionId { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        public double Percent => Total <= 0 ? 0 : Math.Min(100.0, Index * 100.0 / Total);
    }
}
