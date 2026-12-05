using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Execution.Actions;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Core.Execution
{
    /// <summary>一条指令的执行委托。protocolId 用于展开 ${cfg.x}。</summary>
    public delegate Task<ActionResult> ActionHandler(
        PlannedAction action, IContext ctx, string protocolId, CancellationToken ct);

    /// <summary>
    /// 指令表。声明式协议里的每个 type 在这里找实现。
    ///
    /// 设计取舍：不做插件式注册（第三方往表里塞新指令）。
    /// 原因是——指令集是本产品的对外契约，可以随便扩就等于没有契约；
    /// 真需要新能力应该做成一个 native 协议，而不是往公共指令集里加私有动词。
    /// </summary>
    public sealed class ActionRegistry
    {
        private readonly Dictionary<string, ActionHandler> _handlers =
            new Dictionary<string, ActionHandler>(StringComparer.OrdinalIgnoreCase);

        public void Register(string type, ActionHandler handler)
        {
            if (string.IsNullOrWhiteSpace(type) || handler == null) return;
            _handlers[type.Trim()] = handler;
        }

        public bool Supports(string type)
            => !string.IsNullOrWhiteSpace(type) && _handlers.ContainsKey(type.Trim());

        public ActionHandler Get(string type)
            => (!string.IsNullOrWhiteSpace(type) && _handlers.TryGetValue(type.Trim(), out var h)) ? h : null;

        public IReadOnlyCollection<string> Types => _handlers.Keys;

        public int Count => _handlers.Count;

        /// <summary>
        /// 执行一步。未知 type 返回失败而不是抛异常 ——
        /// 声明式协议的 actions.json 可能来自仓库，不能让它把整个执行流程打断。
        /// </summary>
        public async Task<ActionResult> InvokeAsync(
            PlannedAction action, IContext ctx, string protocolId, CancellationToken ct)
        {
            if (action == null) return ActionResult.Fail("动作为空");

            var handler = Get(action.Type);
            if (handler == null)
            {
                return ActionResult.Fail(
                    $"未知指令 {action.Type}。可用指令见 docs/09 §3.1 或 Aether.Core.Execution.ActionsRegistry");
            }

            // 权限闸门：指令 → 权限的映射是唯一入口，所有协议（含内置）都过这道关。
            // 参数相关的追加权限（fs.delete 越界、reg.set 写 HKLM）由指令自己再查一次。
            var denied = CheckPermissions(action, ctx, protocolId);
            if (denied != null) return denied;

            try
            {
                ct.ThrowIfCancellationRequested();

                // W7：指令实现内部会调能力层（壁纸 / 注册表 / 进程 / 快捷方式），
                // 能力层靠 ProtocolScope 判权限。这里再压一次，保证"直接调
                // ActionRegistry、不经 ExecutionEngine"的路径（自测、诊断）也受管辖。
                var granted = ResolveGranted(ctx, protocolId);
                using (ProtocolScope.Enter(protocolId, granted))
                {
                    var r = await handler(action, ctx, protocolId, ct).ConfigureAwait(false);
                    return r ?? ActionResult.Success();
                }
            }
            catch (OperationCanceledException)
            {
                return ActionResult.Cancel();
            }
            catch (Exception ex)
            {
                ctx?.Log?.Error($"指令 {action.Type} 执行异常：{ex.Message}", protocolId, action.Type, ex);
                return ActionResult.Fail($"{action.Type} 失败：{ex.Message}", ex);
            }
        }

        /// <summary>
        /// 取某协议当前的授予集，供 <see cref="ProtocolScope"/> 使用。
        /// 返回 null = 不受管辖（没注入权限解析器、或该协议没登记）。
        /// </summary>
        private static IReadOnlyCollection<string> ResolveGranted(IContext ctx, string protocolId)
            => ctx is AetherContext ac ? ac.GrantedFor(protocolId) : null;

        /// <summary>
        /// 权限校验。返回 null 表示放行，非 null 是需要返回给上层的失败结果。
        /// 抽成独立方法是为了让"拒绝"只有一种写法，日志与文案不会各处漂移。
        /// </summary>
        private static ActionResult CheckPermissions(PlannedAction action, IContext ctx, string protocolId)
        {
            if (ctx == null) return null;   // 悲观：没有上下文就没法判定，但这种情况只会出现在纯单测里

            var required = Permissions.RequiredFor(action.Type);
            if (required.Count == 0) return null;

            var missing = new List<string>();
            foreach (var p in required)
            {
                if (!ctx.Permits(protocolId, p)) missing.Add(p);
            }
            if (missing.Count == 0) return null;

            var detail = string.Join("、", missing.Select(p => $"{p}（{Permissions.Describe(p)}）"));
            try
            {
                ctx.Log?.Warn($"{action.Type} 被拒绝：协议 {protocolId} 缺少权限 {string.Join("、", missing)}",
                              protocolId, action.Type);
            }
            catch { }

            return ActionResult.Fail($"权限不足，已拒绝执行 {action.Type}：缺少 {detail}");
        }

        /// <summary>注册全部内置指令（27 条）。</summary>
        public static ActionRegistry CreateDefault()
        {
            var r = new ActionRegistry();

            // 文件系统
            r.Register("fs.copy",      FileActions.Copy);
            r.Register("fs.move",      FileActions.Move);
            r.Register("fs.delete",    FileActions.Delete);
            r.Register("fs.ensureDir", FileActions.EnsureDir);
            r.Register("fs.hash",      FileActions.Hash);

            // 网络
            r.Register("http.get",     NetActions.Get);
            r.Register("http.multi",   NetActions.Multi);

            // 压缩
            r.Register("archive.extract", ArchiveActions.Extract);

            // 注册表 / 关联 / 环境变量
            r.Register("reg.set",        RegistryActions.Set);
            r.Register("reg.delete",     RegistryActions.Delete);
            r.Register("reg.read",       RegistryActions.Read);
            r.Register("assoc.set",      RegistryActions.SetAssociation);
            r.Register("browser.default", RegistryActions.SetDefaultBrowser);
            r.Register("env.set",        RegistryActions.SetEnv);

            // 桌面 / 快捷方式 / 图标
            r.Register("shell.wallpaper",     ShellActions.Wallpaper);
            r.Register("shell.wallpaper.restore", ShellActions.RestoreWallpaper);
            r.Register("shell.lnk.setIcon",   ShellActions.LnkSetIcon);
            r.Register("shell.lnk.setTarget", ShellActions.LnkSetTarget);
            r.Register("shell.lnk.create",    ShellActions.LnkCreate);
            r.Register("shell.notify",        ShellActions.Notify);
            r.Register("icon.convert",        ShellActions.IconConvert);

            // 图片
            r.Register("image.convert", ImageActions.Convert);

            // 进程 / 服务
            r.Register("proc.kill",    ProcessActions.Kill);
            r.Register("proc.wait",    ProcessActions.Wait);
            r.Register("proc.list",    ProcessActions.List);
            r.Register("service.stop", ProcessActions.StopService);

            // 诊断
            r.Register("diag.snapshot", DiagActions.Snapshot);

            return r;
        }
    }
}
