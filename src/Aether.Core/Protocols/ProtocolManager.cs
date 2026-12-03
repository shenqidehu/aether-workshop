using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
        private readonly List<ProtocolManifest> _manifests = new List<ProtocolManifest>();
        private readonly Dictionary<string, IProtocol> _protocols =
            new Dictionary<string, IProtocol>(StringComparer.OrdinalIgnoreCase);

        public ProtocolManager(LogService log)
        {
            _log = log;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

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
            _log.Info($"协议加载完成：{_protocols.Count} 个可用，{_manifests.Count(m => m.LoadError)} 个失败");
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

            // ---- 声明式模块：暂时只登记，执行器后续实现 ----
            if (string.Equals(m.Type, "declarative", StringComparison.OrdinalIgnoreCase))
            {
                m.LoadError = true;
                m.LoadErrorText = "声明式执行器尚未实现（M2）";
                _manifests.Add(m);
                _log.Info($"登记声明式协议（未启用）：{m.Id}");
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
