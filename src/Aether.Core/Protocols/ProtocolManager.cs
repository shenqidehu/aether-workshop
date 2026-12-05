using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Aether.Core.Execution;
using Aether.Core.Logging;
using Aether.Foundation;

namespace Aether.Core.Protocols
{
    /// <summary>
    /// 扫描 modules\ 目录，加载 protocol.json 与协议实现。
    /// 加载失败不能拖垮整个程序 —— 失败的模块标红显示在 UI 上。
    /// </summary>
    public sealed class ProtocolManager
    {
        private readonly LogService _log;
        private readonly PathResolver _paths;
        private readonly List<ProtocolManifest> _manifests = new List<ProtocolManifest>();
        private readonly Dictionary<string, IProtocol> _protocols =
            new Dictionary<string, IProtocol>(StringComparer.OrdinalIgnoreCase);

        /// <summary>协议 id → 实际权限集。Discover 之后由 EvaluatePermissions 填。</summary>
        private readonly Dictionary<string, IReadOnlyCollection<string>> _permissions =
            new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);

        public ProtocolManager(LogService log, PathResolver paths = null)
        {
            _log = log;
            _paths = paths;
            Actions = ActionRegistry.CreateDefault();
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        /// <summary>指令表。声明式协议用它执行动作；诊断中心也会读它列出能力。</summary>
        public ActionRegistry Actions { get; }

        public IReadOnlyList<ProtocolManifest> Manifests => _manifests;
        public IReadOnlyDictionary<string, IProtocol> Protocols => _protocols;

        public IProtocol Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            _protocols.TryGetValue(id, out var p);
            return p;
        }

        public ProtocolManifest GetManifest(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var m in _manifests)
            {
                if (string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) return m;
            }
            return null;
        }

        // ---------------------------------------------------------------- 视图

        /// <summary>
        /// 创建协议自带的界面对象。
        /// 模块 manifest 里 "view" 写完整类型名，类型必须是 WPF UserControl。
        /// Core 不引用 WPF，因此这里返回 object，由 Shell 层判断与承载。
        /// 没有 view 字段、类型找不到、构造失败都返回 null（宿主显示占位页）。
        /// </summary>
        public object CreateView(string id, IContext ctx)
        {
            var m = GetManifest(id);
            if (m == null || string.IsNullOrWhiteSpace(m.View)) return null;

            var proto = Get(id);
            if (proto == null) return null;

            try
            {
                var type = proto.GetType().Assembly.GetType(m.View, false, false);
                if (type == null)
                {
                    // 退化：在已加载程序集里按短名找一遍，方便模块改名后仍能工作
                    type = FindTypeByShortName(proto.GetType().Assembly, m.View);
                }
                if (type == null)
                {
                    _log.Warn($"协议视图类型不存在：{id} -> {m.View}");
                    m.LoadErrorText = "找不到视图类型：" + m.View;
                    return null;
                }

                var view = Activator.CreateInstance(type);

                if (view is IProtocolView pv)
                {
                    pv.Initialize(ctx, proto);
                }

                _log.Info($"已创建协议视图：{id} -> {type.FullName}");
                return view;
            }
            catch (Exception ex)
            {
                _log.Error($"协议视图创建失败：{id} — {Flatten(ex)}", id, "view", ex);
                return null;
            }
        }

        /// <summary>把内层异常串起来，一行说清根因（反射和 XAML 加载经常套好几层）。</summary>
        private static string Flatten(Exception ex)
        {
            var sb = new System.Text.StringBuilder();
            var e = ex;
            int depth = 0;
            while (e != null && depth < 6)
            {
                if (sb.Length > 0) sb.Append(" <- ");
                sb.Append(e.GetType().Name).Append(": ").Append(e.Message);
                e = e.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        private static Type FindTypeByShortName(Assembly asm, string wanted)
        {
            try
            {
                var shortName = wanted.Contains(".")
                    ? wanted.Substring(wanted.LastIndexOf('.') + 1)
                    : wanted;

                foreach (var t in asm.GetTypes())
                {
                    if (!t.IsAbstract && t.Name == shortName) return t;
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------- 发现

        public void Discover()
        {
            _manifests.Clear();
            _protocols.Clear();

            var root = AppPaths.Modules;
            if (!Directory.Exists(root))
            {
                _log.Warn($"协议目录不存在：{root}");
                return;
            }

            var dirs = Directory.GetDirectories(root);
            _log.Info($"扫描到 {dirs.Length} 个协议目录");

            foreach (var dir in dirs)
            {
                LoadOne(dir);
            }

            _manifests.Sort((a, b) => a.Order.CompareTo(b.Order));

            EvaluatePermissions();
            EvaluateRequires();

            var usable = _manifests.Count(m => !m.LoadError && m.Usable);
            var unusable = _manifests.Count(m => !m.LoadError && !m.Usable);
            _log.Info($"协议加载完成：{_protocols.Count} 个可用" +
                      (unusable > 0 ? $"，{unusable} 个依赖不满足" : string.Empty) +
                      $"，{_manifests.Count(m => m.LoadError)} 个失败");
        }

        // ---------------------------------------------------------------- 权限与依赖预检

        /// <summary>某协议的实际权限集。未登记返回 null（表示不受管辖）。</summary>
        public IReadOnlyCollection<string> PermissionsOf(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return _permissions.TryGetValue(id, out var p) ? p : null;
        }

        /// <summary>
        /// 重新评估全部协议的授予集（含用户授权覆盖表），不需要重启、不重新加载 dll。
        ///
        /// 权限管理页撤销某项权限后调它 —— 下一次 Validate / Execute 立刻按新授予集判。
        /// </summary>
        public void ReloadPermissions()
        {
            EvaluatePermissions();
            _log.Info($"权限已重新评估：{_permissions.Count} 个协议" +
                      (PermissionOverrides.Load().Count > 0 ? "（含用户覆盖表）" : ""));
        }

        /// <summary>
        /// 把权限解析器接到上下文上。Shell 在 Discover 之后、跑协议之前调一次。
        /// 不调用的话上下文的 Permits 一律放行（回退到 v0.5.0 之前的行为）。
        /// </summary>
        public void Attach(IContext ctx)
        {
            if (ctx is AetherContext ac)
            {
                ac.PermissionResolver = PermissionsOf;
                ac.PermissionRegistryCount = _permissions.Count;
            }
        }

        /// <summary>
        /// 算每个模块的实际权限。
        ///
        /// native：用 manifest 声明，去掉错别字，非法名字直接标红。
        /// declarative：用"动作推导集"，再与 manifest 声明取交集 ——
        ///   声明了但没用到：不算数（不扩权）；
        ///   用到了但没声明：削掉（因此该模块执行到那一步会被拒并报缺权限）。
        ///   manifest 完全没写 permissions 时退回推导集并告警，避免老模块直接全废。
        /// </summary>
        private void EvaluatePermissions()
        {
            _permissions.Clear();

            foreach (var m in _manifests)
            {
                if (m.LoadError) continue;

                Permissions.Normalize(m.Permissions, out var declared, out var bad);
                if (bad.Count > 0)
                {
                    m.LoadError = true;
                    m.LoadErrorText = "permissions 含未知权限名：" + string.Join("、", bad);
                    _log.Warn($"协议 {m.Id} 权限名非法：{string.Join("、", bad)}");
                    continue;
                }

                IReadOnlyCollection<string> effective;

                if (m.DerivedPermissions != null && m.DerivedPermissions.Count > 0)
                {
                    if (declared.Count == 0)
                    {
                        effective = m.DerivedPermissions;
                        _log.Warn($"协议 {m.Id} 未声明 permissions，按动作推导放行：" +
                                  Permissions.Summarize(effective));
                    }
                    else
                    {
                        var inter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var p in m.DerivedPermissions)
                            if (declared.Contains(p, StringComparer.OrdinalIgnoreCase)) inter.Add(p);
                        effective = inter;

                        var denied = Permissions.Missing(m.DerivedPermissions, declared);
                        if (denied.Count > 0)
                        {
                            _log.Warn($"协议 {m.Id} 的动作超出声明权限，超出部分执行时会被拒：" +
                                      Permissions.Summarize(denied));
                        }
                    }
                }
                else
                {
                    effective = declared;
                }

                // W7：再叠一层用户授权覆盖表（data\config\permissions.json）。
                // 覆盖表里没有该协议 id → Effective 原样返回（向后兼容，老配置不受影响）；
                // 有该 id → 与上面算出的声明集取交集，被撤掉的权限执行时会被拒。
                var beforeOverride = effective.ToList();
                var afterOverride = PermissionOverrides.Effective(m.Id, beforeOverride);
                if (afterOverride.Count != beforeOverride.Count)
                {
                    var revoked = Permissions.Missing(beforeOverride, afterOverride);
                    _log.Info($"协议 {m.Id} 的用户授权撤销了 {revoked.Count} 项权限：" +
                              Permissions.Summarize(revoked));
                }
                effective = afterOverride;

                m.EffectivePermissions = effective;
                _permissions[m.Id] = effective;
            }
        }

        /// <summary>
        /// 依赖预检。不合格的模块在界面上置灰并给出原因，
        /// 而不是等用户点进去才在运行期炸。
        /// </summary>
        private void EvaluateRequires()
        {
            foreach (var m in _manifests)
            {
                m.Usable = true;
                m.UnavailableReason = string.Empty;

                if (m.LoadError) continue;

                var r = m.Requires ?? new RequiresSpec();

                if (r.Admin && !Elevation.IsAdmin)
                {
                    MarkUnusable(m, "需要管理员权限");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(r.MinOs) &&
                    Version.TryParse(NormalizeVersion(r.MinOs), out var minOs) &&
                    Env.OSVersion < minOs)
                {
                    MarkUnusable(m, $"需要 Windows {r.MinOs} 或更高（当前 " +
                                    $"{Env.OSVersion.Major}.{Env.OSVersion.Minor}）");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(r.Dotnet) &&
                    Version.TryParse(NormalizeVersion(r.Dotnet), out var minDotnet))
                {
                    var cur = Environment.Version;
                    if (cur.Major < minDotnet.Major ||
                        (cur.Major == minDotnet.Major && cur.Minor < minDotnet.Minor))
                    {
                        MarkUnusable(m, $"需要 .NET {r.Dotnet} 或更高（当前 {cur.Major}.{cur.Minor}）");
                        continue;
                    }
                }

                // ---- 以下两条来自 update 段（docs/11 §7.2），与上面的 minOs / dotnet 同处判定 ----

                // update.minShell：模块要求的最低宿主版本。不满足就置灰，
                // 理由和 minOs 一样 —— 用了新指令的模块在旧 Shell 上只会报「未知指令」，
                // 与其让用户点进去才炸，不如在列表上直接说清缺什么。
                var update = m.Update;
                if (update != null && HostInfo.IsShellOlderThan(update.MinShell))
                {
                    MarkUnusable(m, $"需要工具箱 {update.MinShell} 或更高（当前 {HostInfo.ShellVersionText}）");
                    continue;
                }

                // update.actionSet：指令集版本只告警，不拦截。
                // 这是文档的硬要求：actionSet 低于宿主时 Warn 即可，不进 Usable 判定。
                // 声明式模块缺指令会在加载期标红，native 模块由作者用 SdkInfo 自查，
                // 这里再拦一道只会让用户看到打不开的模块。
                if (update != null && HostInfo.IsActionSetOlderThan(update.ActionSet))
                {
                    _log.Warn($"协议 {m.Id} 要求指令集 {update.ActionSet}，" +
                              $"当前宿主 {HostInfo.ActionSetVersion}；仅告警，不置灰");
                }

                if (r.Paths != null && r.Paths.Count > 0)
                {
                    string missing = null;
                    foreach (var p in r.Paths)
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        var full = ExpandPath(p);
                        if (!File.Exists(full) && !Directory.Exists(full))
                        {
                            missing = p;
                            break;
                        }
                    }
                    if (missing != null)
                    {
                        MarkUnusable(m, $"缺少依赖：{missing}");
                        continue;
                    }
                }
            }
        }

        private void MarkUnusable(ProtocolManifest m, string reason)
        {
            m.Usable = false;
            m.UnavailableReason = reason;
            _log.Info($"协议 {m.Id} 依赖不满足：{reason}");
        }

        /// <summary>"6.1" 这种两段式补成三段，Version.TryParse 才认。</summary>
        private static string NormalizeVersion(string v)
        {
            var s = (v ?? string.Empty).Trim();
            if (s.Length == 0) return s;
            var parts = s.Split('.');
            if (parts.Length == 1) return s + ".0.0";
            if (parts.Length == 2) return s + ".0";
            return s;
        }

        private string ExpandPath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            if (_paths != null)
            {
                try { return _paths.ExpandFull(raw); } catch { }
            }
            try { return Environment.ExpandEnvironmentVariables(raw); }
            catch { return raw; }
        }

        private void LoadOne(string dir)
        {
            var manifestPath = Path.Combine(dir, "protocol.json");
            var dirName = Path.GetFileName(dir);

            if (!File.Exists(manifestPath))
            {
                _log.Warn($"缺少 protocol.json，跳过：{dirName}");
                return;
            }

            ProtocolManifest m;
            try
            {
                m = Json.LoadFile<ProtocolManifest>(manifestPath);
            }
            catch (Exception ex)
            {
                _log.Error($"protocol.json 解析失败：{dirName}", null, null, ex);
                _manifests.Add(new ProtocolManifest
                {
                    Id = dirName,
                    Name = dirName,
                    LoadError = true,
                    LoadErrorText = "manifest 解析失败：" + ex.Message,
                    Directory = dir
                });
                return;
            }

            if (m == null)
            {
                _log.Warn($"protocol.json 内容为空：{dirName}");
                return;
            }

            if (string.IsNullOrWhiteSpace(m.Id)) m.Id = dirName;
            m.Directory = dir;
            m.ManifestPath = manifestPath;

            // ---- 声明式模块：protocol.json + actions.json，没有 dll ----
            if (string.Equals(m.Type, "declarative", StringComparison.OrdinalIgnoreCase))
            {
                LoadDeclarative(m, dir);
                return;
            }

            // ---- 原生模块：加载 dll ----
            if (string.IsNullOrWhiteSpace(m.Entry))
            {
                m.LoadError = true;
                m.LoadErrorText = "manifest 缺少 entry 字段";
                _manifests.Add(m);
                return;
            }

            var dllPath = Path.Combine(dir, m.Entry);
            if (!File.Exists(dllPath))
            {
                m.LoadError = true;
                m.LoadErrorText = "找不到 " + m.Entry;
                _manifests.Add(m);
                _log.Warn($"协议 dll 缺失：{m.Id} -> {dllPath}");
                return;
            }

            try
            {
                var asm = Assembly.LoadFrom(dllPath);
                var type = FindProtocolType(asm);
                if (type == null)
                {
                    m.LoadError = true;
                    m.LoadErrorText = "dll 里没有找到 IProtocol 实现";
                    _manifests.Add(m);
                    _log.Warn($"协议 dll 无实现：{m.Id}");
                    return;
                }

                var instance = (IProtocol)Activator.CreateInstance(type);
                _protocols[m.Id] = instance;
                _manifests.Add(m);
                _log.Info($"已加载协议：{m.Name} ({m.Id}) v{m.Version}");
            }
            catch (Exception ex)
            {
                m.LoadError = true;
                m.LoadErrorText = ex.Message;
                _manifests.Add(m);
                _log.Error($"协议加载失败：{m.Id}", m.Id, null, ex);
            }
        }

        /// <summary>
        /// 加载声明式模块。动作序列解析失败只标红，不抛异常。
        /// 指令表用的是 ProtocolManager 持有的那一份（含全部 26 条内置指令）。
        /// </summary>
        private void LoadDeclarative(ProtocolManifest m, string dir)
        {
            var planFile = string.IsNullOrWhiteSpace(m.Actions) ? "actions.json" : m.Actions;
            var planPath = Path.Combine(dir, planFile);

            var plan = ActionPlanLoader.Load(planPath, out var err);
            if (plan == null)
            {
                m.LoadError = true;
                m.LoadErrorText = err;
                _manifests.Add(m);
                _log.Warn($"声明式协议加载失败：{m.Id} — {err}");
                return;
            }

            // 动作里出现未知指令 → 加载期就标红，而不是等用户点了才报
            var unknown = new System.Collections.Generic.List<string>();
            foreach (var s in plan.Actions)
            {
                if (!Actions.Supports(s.Type)) unknown.Add($"{s.Id}:{s.Type}");
            }

            var proto = new DeclarativeProtocol(m, Actions, plan, new LogSinkForManager(_log));
            _protocols[m.Id] = proto;

            // 权限不靠作者自述：从动作序列算一遍，Discover 末尾再与声明取交集
            m.DerivedPermissions = Permissions.DeriveFromActions(plan.Actions);

            if (unknown.Count > 0)
            {
                m.LoadError = true;
                m.LoadErrorText = "未知指令：" + string.Join("、", unknown);
                _manifests.Add(m);
                _log.Warn($"声明式协议 {m.Id} 含未知指令：{string.Join("、", unknown)}");
                return;
            }

            _manifests.Add(m);
            _log.Info($"已加载声明式协议：{m.Name} ({m.Id}) v{m.Version}，" +
                      $"{plan.Actions.Count} 个动作");
        }

        /// <summary>把 LogService 适配成 ILogSink，供声明式协议写日志。</summary>
        private sealed class LogSinkForManager : ILogSink
        {
            private readonly LogService _log;
            public LogSinkForManager(LogService log) { _log = log; }
            public void Trace(string msg) => _log?.Trace(msg);
            public void Debug(string msg) => _log?.Debug(msg);
            public void Info(string msg) => _log?.Info(msg);
            public void Warn(string msg) => _log?.Warn(msg);
            public void Error(string msg, Exception ex = null) => _log?.Error(msg, null, null, ex);
        }

        private static Type FindProtocolType(Assembly asm)
        {
            try
            {
                foreach (var t in asm.GetTypes())
                {
                    if (t.IsAbstract || t.IsInterface) continue;
                    if (typeof(IProtocol).IsAssignableFrom(t)) return t;
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                foreach (var t in ex.Types)
                {
                    if (t == null || t.IsAbstract || t.IsInterface) continue;
                    if (typeof(IProtocol).IsAssignableFrom(t)) return t;
                }
            }
            return null;
        }

        /// <summary>模块 dll 引用 Aether.Core / Aether.Foundation 时，从主程序目录解析。</summary>
        private Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var name = new AssemblyName(args.Name).Name;
                var candidate = Path.Combine(AppPaths.Root, name + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);

                candidate = Path.Combine(AppPaths.Modules, name + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
            }
            catch { }
            return null;
        }
    }
}
