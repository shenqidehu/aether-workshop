using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Config;
using Aether.Core.Execution;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>
    /// 声明式协议：modules\&lt;id&gt;\protocol.json + actions.json，没有 dll。
    ///
    /// 生命周期与 native 协议完全一致（Validate → Plan → Execute × N → Probe），
    /// 差别只在 ExecuteAsync 不写 switch，而是把动作转交给 ActionRegistry。
    ///
    /// 视图是可选的：manifest 里写了 view 就走反射创建（和 native 一样），
    /// 没写就是纯动作模块，界面上显示"该协议没有独立界面"。
    /// </summary>
    public sealed class DeclarativeProtocol : ProtocolBase
    {
        private readonly ProtocolManifest _manifest;
        private readonly ActionRegistry _registry;
        private readonly ActionPlanFile _plan;
        private readonly ILogSink _log;

        /// <summary>protocol.json 的 config.schema 解析结果；未声明时为 null。</summary>
        private readonly ConfigSchema _schema;

        /// <summary>schema 自身的结构问题（作者写错了）。空表示合法或未声明。</summary>
        private readonly List<SchemaIssue> _schemaIssues;

        public DeclarativeProtocol(ProtocolManifest manifest, ActionRegistry registry,
                                   ActionPlanFile plan, ILogSink log = null)
        {
            _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _plan = plan;
            _log = log ?? NullLogSink.Instance;

            // schema 在构造期就解析一次：加载期写错的东西不该拖到执行期才被发现。
            // 解析失败不影响模块加载 —— 由 ValidateAsync 报字段级错误，用户看得到原因。
            ConfigSchema.TryLoad(_manifest.Config, _manifest.Directory,
                                 out _schema, out _schemaIssues);
        }

        public override ProtocolManifest Manifest => _manifest;

        public ActionPlanFile Plan => _plan;

        /// <summary>配置 schema；模块没声明时为 null（配置界面据此显示"无需配置"）。</summary>
        public ConfigSchema Schema => _schema;

        /// <summary>schema 自身的结构错误。</summary>
        public IReadOnlyList<SchemaIssue> SchemaIssues => _schemaIssues;

        /// <summary>
        /// 生效配置：配置文件里已有的值优先，缺的字段用 schema default 补齐。
        ///
        /// 为什么要补：${cfg.x} 在字段缺失时展开成空串，
        /// 而空串进了 Convert.ToInt32 就是一个运行期异常 —— 正是 docs/09 §C-3 要消灭的那类报错。
        /// </summary>
        public JsonElement EffectiveConfig(IContext ctx)
        {
            JsonElement raw = default;
            try { raw = ctx.Config.GetRaw(_manifest.Id); }
            catch { }

            if (_schema == null) return raw;
            return _schema.MergeDefaults(raw);
        }

        // ---------------------------------------------------------------- 体检

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            var problems = new List<string>();

            // 0. config.schema —— 两类问题分开报：
            //    · schema 写错（type 名拼错、required 指向不存在的属性）→ 模块作者的问题
            //    · 数据不符合 schema（配置文件被手改坏）→ 数据的问题
            //    混成一条只会让人去改错地方。
            if (_schemaIssues.Count > 0)
            {
                foreach (var issue in _schemaIssues)
                    problems.Add("config.schema 非法：" + issue.Describe());
            }
            else if (_schema != null)
            {
                var check = SchemaValidator.Check(_schema, EffectiveConfig(ctx));
                if (!check.Ok)
                {
                    foreach (var issue in check.Issues)
                        problems.Add("配置不符合 schema：" + issue.Describe());
                }
            }

            if (_plan == null || _plan.Actions == null || _plan.Actions.Count == 0)
            {
                problems.Add("actions.json 没有可执行的动作");
            }
            else
            {
                // 1. 指令必须存在
                foreach (var s in _plan.Actions)
                {
                    if (!_registry.Supports(s.Type))
                        problems.Add($"第 {s.Id} 步用了未知指令 {s.Type}");
                }

                // 2. when 表达式必须能解析
                foreach (var s in _plan.Actions)
                {
                    if (string.IsNullOrWhiteSpace(s.When)) continue;
                    if (!ExprEval.Check(s.When, out var err))
                        problems.Add($"第 {s.Id} 步的 when 语法错误：{err}");
                }

                // 3. requires.admin 与当前权限
                if (_manifest.Requires?.Admin == true && !ctx.IsElevated)
                    problems.Add("该协议需要管理员权限，请以管理员身份重新启动工具箱");

                // 3b. requires.minOs / requires.dotnet —— 与 ProtocolManager 的预检同源，
                //     这里再挡一次，防止界面被强开时落到运行期才炸
                var minOs = ParseRequireVersion(_manifest.Requires?.MinOs);
                if (minOs != null && Env.OSVersion < minOs)
                    problems.Add($"需要 Windows {_manifest.Requires.MinOs} 或更高" +
                                 $"（当前 {Env.OSVersion.Major}.{Env.OSVersion.Minor}）");

                var minDotnet = ParseRequireVersion(_manifest.Requires?.Dotnet);
                if (minDotnet != null)
                {
                    var cur = Environment.Version;
                    if (cur.Major < minDotnet.Major ||
                        (cur.Major == minDotnet.Major && cur.Minor < minDotnet.Minor))
                    {
                        problems.Add($"需要 .NET {_manifest.Requires.Dotnet} 或更高（当前 {cur.Major}.{cur.Minor}）");
                    }
                }

                // 4. requires.paths 里声明的依赖文件
                var paths = _manifest.Requires?.Paths;
                if (paths != null)
                {
                    foreach (var p in paths)
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        var full = PathExpander.ExpandFull(p, ctx, _manifest.Id);
                        if (!File.Exists(full) && !Directory.Exists(full))
                            problems.Add($"缺少依赖：{full}");
                    }
                }

                // 5. 动作超出授予权限：说清哪一步会被拒，而不是让用户跑到那一步才知道
                var derived = _manifest.DerivedPermissions;
                if (derived != null && derived.Count > 0)
                {
                    var missing = Permissions.Missing(derived, _manifest.EffectivePermissions);
                    if (missing.Count > 0)
                    {
                        problems.Add("动作超出已授予权限，执行时会被拒：" +
                                     string.Join("、", missing.Select(p => $"{p}（{Permissions.Describe(p)}）")));
                    }
                }
            }

            if (problems.Count == 0) return Task.FromResult(ValidateResult.Pass());

            var r = ValidateResult.Reject(problems[0]);
            for (int i = 1; i < problems.Count; i++) r.Problems.Add(problems[i]);
            return Task.FromResult(r);
        }

        /// <summary>
        /// "6.1" / "6" / "6.0.0" → Version。
        /// 空或写错返回 null —— 一个笔误不该把整个模块锁死在"不可用"。
        /// </summary>
        private static Version ParseRequireVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw.Trim();
            var parts = s.Split('.');
            if (parts.Length == 1) s += ".0.0";
            else if (parts.Length == 2) s += ".0";
            return Version.TryParse(s, out var v) ? v : null;
        }

        // ---------------------------------------------------------------- 计划

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
        {
            var list = new List<PlannedAction>();
            if (_plan?.Actions == null) return Task.FromResult<IReadOnlyList<PlannedAction>>(list);

            foreach (var s in _plan.Actions)
            {
                list.Add(new PlannedAction
                {
                    Id = s.Id,
                    Type = s.Type,
                    Description = s.DisplayText,
                    Args = s.Args ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
                    Optional = s.Optional,
                    IsRisky = s.Risky,
                    When = s.When,
                    Owner = _manifest.Id
                });
            }

            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        // ---------------------------------------------------------------- 执行

        public override async Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            if (action == null) return ActionResult.Fail("动作为空");

            // when 在执行期求值，而不是在计划期过滤掉 ——
            // 这样日志里能写出"跳过，因为 …"，而不是让这一步凭空消失。
            if (!string.IsNullOrWhiteSpace(action.When))
            {
                if (!ExprEval.Eval(action.When, ctx, _manifest.Id, out var err))
                {
                    if (!string.IsNullOrEmpty(err))
                    {
                        _log.Warn($"第 {action.Id} 步的 when 求值出错：{err}，按不满足处理");
                        return ActionResult.Skip($"条件求值出错（{err}），已跳过");
                    }
                    return ActionResult.Skip($"条件不满足：{action.When}");
                }
            }

            return await _registry.InvokeAsync(action, ctx, _manifest.Id, ct).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------- 探测

        /// <summary>
        /// manifest 里写了 probeWhen 就用它判断是否已生效；
        /// 没写就返回 Unknown —— 声明式协议无法自己推断状态，如实说不知道比乱猜好。
        /// </summary>
        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
        {
            var probe = _manifest.ProbeWhen;
            if (string.IsNullOrWhiteSpace(probe))
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.Unknown, "声明式协议未声明 probeWhen"));

            if (ExprEval.Eval(probe, ctx, _manifest.Id, out var err))
                return Task.FromResult(ProtocolStateResult.Of(ProtocolState.Applied, "探针成立"));

            return Task.FromResult(ProtocolStateResult.Of(
                ProtocolState.NotApplied, string.IsNullOrEmpty(err) ? "探针不成立" : err));
        }
    }
}
