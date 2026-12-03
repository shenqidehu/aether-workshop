using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Http;
using Aether.Capabilities.Shell;
using Aether.Capabilities.Wallpaper;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Protocols.Beautify
{
    /// <summary>
    /// 桌面美化协议。
    ///
    /// 定位：这个协议不负责"让用户挑"，只负责"把挑好的落下去"。
    /// 挑选在 UI 里做（写配置），执行时把配置里的意图重放到系统上。
    /// 于是重启被还原后，点一次执行就能恢复全部个性化。
    ///
    /// 幂等性：
    ///   壁纸已经在位 → 仍然重设一次（几十毫秒，保证样式也对）
    ///   图标已经在位 → 跳过（省 COM 调用）
    ///   资源文件缺失 → 现场从仓库补下载，失败则该步跳过不阻断
    /// </summary>
    public sealed class BeautifyProtocol : ProtocolBase
    {
        private ProtocolManifest _manifest;
        private BeautifyConfig _cfg;
        private RepoCatalogService _repo;

        public override ProtocolManifest Manifest
        {
            get
            {
                if (_manifest == null)
                {
                    var path = Path.Combine(AppPaths.Modules, "desktop-beautify", "protocol.json");
                    _manifest = Json.LoadFile<ProtocolManifest>(path) ?? new ProtocolManifest
                    {
                        Id = "desktop-beautify",
                        Name = "桌面美化",
                        Subtitle = "壁纸 · 图标 · 资源仓库"
                    };
                }
                return _manifest;
            }
        }

        public BeautifyConfig Config => _cfg ??= BeautifyConfig.Load();

        public RepoCatalogService Repo(IContext ctx)
        {
            if (_repo == null)
            {
                _repo = new RepoCatalogService(ctx.LogSink, ctx.Http, ctx.Icon, Config.Repo);
            }
            return _repo;
        }

        /// <summary>配置被 UI 改过后调用，让协议重新读盘。</summary>
        public void ReloadConfig() => _cfg = null;

        // ------------------------------------------------------------ 体检

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            var free = Env.FreeSpaceMB(AppPaths.Root);
            if (free >= 0 && free < 50)
            {
                return Task.FromResult(ValidateResult.Reject(
                    $"工具箱所在盘只剩 {free} MB，壁纸和图标需要至少 50 MB 空间"));
            }

            var cfg = Config;
            if (!cfg.Wallpaper.Enabled && !cfg.Icons.Enabled)
            {
                return Task.FromResult(ValidateResult.Reject(
                    "壁纸和图标都关掉了，没有可执行的内容。先在美化页选好壁纸或图标。"));
            }

            return Task.FromResult(ValidateResult.Pass());
        }

        // ------------------------------------------------------------ 计划

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            var list = new List<PlannedAction>();

            // ---- 壁纸 ----
            if (cfg.Wallpaper.Enabled)
            {
                var name = string.IsNullOrWhiteSpace(cfg.Wallpaper.ItemId)
                    ? "当前壁纸" : cfg.Wallpaper.ItemId;

                list.Add(new PlannedAction
                {
                    Id = "wallpaper",
                    Type = "beautify.wallpaper",
                    Description = "应用壁纸：" + name,
                    Optional = true,
                    Args =
                    {
                        ["itemId"] = cfg.Wallpaper.ItemId ?? string.Empty,
                        ["localPath"] = cfg.Wallpaper.LocalPath ?? string.Empty,
                        ["style"] = cfg.Wallpaper.Style ?? "Fill"
                    }
                });
            }

            // ---- 图标 ----
            if (cfg.Icons.Enabled && cfg.Icons.Assignments.Count > 0)
            {
                List<DesktopLinkInfo> links = null;
                try { links = ctx.Shell.EnumerateDesktopLinks(); }
                catch (Exception ex) { ctx.Log.Warn("枚举桌面快捷方式失败：" + ex.Message); }

                int i = 0;
                foreach (var a in cfg.Icons.Assignments)
                {
                    i++;
                    var hit = MatchLink(a, links);

                    list.Add(new PlannedAction
                    {
                        Id = "icon-" + i,
                        Type = "beautify.icon",
                        Description = $"替换图标：{a.LinkFileName} → {a.IconId}",
                        Optional = true,
                        Args =
                        {
                            ["linkFileName"] = a.LinkFileName ?? string.Empty,
                            ["lnkPath"] = hit?.LinkPath ?? a.LinkPath ?? string.Empty,
                            ["iconId"] = a.IconId ?? string.Empty,
                            ["localPath"] = a.LocalPath ?? string.Empty
                        }
                    });
                }
            }

            // ---- 收尾 ----
            if (list.Count > 0)
            {
                list.Add(new PlannedAction
                {
                    Id = "refresh",
                    Type = "beautify.refresh",
                    Description = "刷新图标缓存"
                });
            }

            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        /// <summary>
        /// 按文件名匹配桌面快捷方式。
        /// 用文件名而不是绝对路径，是因为还原后用户名可能变（C:\Users\aaa → 其他）。
        /// </summary>
        private static DesktopLinkInfo MatchLink(IconAssignment a, List<DesktopLinkInfo> links)
        {
            if (a == null) return null;

            if (links != null && !string.IsNullOrWhiteSpace(a.LinkFileName))
            {
                foreach (var l in links)
                {
                    if (string.Equals(Path.GetFileName(l.LinkPath), a.LinkFileName,
                                      StringComparison.OrdinalIgnoreCase))
                    {
                        return l;
                    }
                }
            }

            // 兜底：上次记录的绝对路径还在
            if (!string.IsNullOrWhiteSpace(a.LinkPath) && File.Exists(a.LinkPath))
            {
                if (links != null)
                {
                    foreach (var l in links)
                    {
                        if (string.Equals(l.LinkPath, a.LinkPath, StringComparison.OrdinalIgnoreCase))
                            return l;
                    }
                }
                return new DesktopLinkInfo
                {
                    LinkPath = a.LinkPath,
                    FileName = Path.GetFileNameWithoutExtension(a.LinkPath),
                    DisplayName = Path.GetFileNameWithoutExtension(a.LinkPath)
                };
            }

            return null;
        }

        // ------------------------------------------------------------ 执行

        public override async Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            switch (action.Type)
            {
                case "beautify.wallpaper": return await DoWallpaperAsync(action, ctx, ct);
                case "beautify.icon":      return await DoIconAsync(action, ctx, ct);
                case "beautify.refresh":   return DoRefresh(ctx);
                default:
                    return ActionResult.Fail("未知动作类型：" + action.Type);
            }
        }

        private async Task<ActionResult> DoWallpaperAsync(PlannedAction action, IContext ctx,
                                                          CancellationToken ct)
        {
            var cfg = Config;
            var itemId = ArgStr(action, "itemId");
            var localPath = ArgStr(action, "localPath");

            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            {
                ctx.Log.Info($"壁纸本地缺失，尝试从仓库补下载：{itemId}");
                localPath = await EnsureWallpaperAsync(itemId, ctx, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            {
                return ActionResult.Fail("壁纸文件不存在，且无法从仓库获取");
            }

            var style = ParseStyle(ArgStr(action, "style"));
            var applied = ctx.Wallpaper.Apply(localPath, style);
            if (string.IsNullOrWhiteSpace(applied))
            {
                return ActionResult.Fail("设置壁纸失败（SystemParametersInfo 返回失败）");
            }

            // Apply 可能因为格式转换换了路径，写回配置保证下次重放直接命中
            if (!string.Equals(applied, cfg.Wallpaper.LocalPath, StringComparison.OrdinalIgnoreCase))
            {
                cfg.Wallpaper.LocalPath = applied;
                cfg.Save();
            }

            return ActionResult.Success($"已应用 {Path.GetFileName(applied)}（{style}）");
        }

        private async Task<ActionResult> DoIconAsync(PlannedAction action, IContext ctx,
                                                     CancellationToken ct)
        {
            var cfg = Config;
            var lnkPath = ArgStr(action, "lnkPath");
            var fileName = ArgStr(action, "linkFileName");
            var iconId = ArgStr(action, "iconId");
            var iconPath = ArgStr(action, "localPath");

            if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            {
                return ActionResult.Fail($"快捷方式不存在：{fileName}");
            }

            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            {
                ctx.Log.Info($"图标本地缺失，尝试从仓库补下载：{iconId}");
                iconPath = await EnsureIconAsync(iconId, ctx, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            {
                return ActionResult.Fail($"图标文件不存在：{iconId}");
            }

            var a = cfg.Icons.Find(fileName);

            // 第一次替换前把原图标记下来，供回滚
            if (a != null && string.IsNullOrWhiteSpace(a.OriginalIconPath))
            {
                var orig = ctx.Shell.GetIconLocation(lnkPath, out var origIdx);
                if (!string.IsNullOrWhiteSpace(orig))
                {
                    a.OriginalIconPath = orig;
                    a.OriginalIconIndex = origIdx;
                }
            }

            if (!ctx.Shell.SetIcon(lnkPath, iconPath, 0))
            {
                return ActionResult.Fail($"写入快捷方式失败：{fileName}");
            }

            // 记录实际命中的路径与图标位置，下次重放直接用
            if (a != null)
            {
                a.LinkPath = lnkPath;
                a.LocalPath = iconPath;
                cfg.Save();
            }

            return ActionResult.Success($"{fileName} ← {Path.GetFileName(iconPath)}");
        }

        private static ActionResult DoRefresh(IContext ctx)
        {
            ctx.Shell.NotifyChanged();
            return ActionResult.Success("图标缓存已刷新");
        }

        // ------------------------------------------------------------ 探测

        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            var r = new ProtocolStateResult();
            int total = 0, applied = 0;

            // ---- 壁纸 ----
            if (cfg.Wallpaper.Enabled)
            {
                total++;
                var ok = false;
                try
                {
                    ok = !string.IsNullOrWhiteSpace(cfg.Wallpaper.LocalPath)
                         && ctx.Wallpaper.IsApplied(cfg.Wallpaper.LocalPath);
                }
                catch { }

                r.Items["wallpaper"] = ok ? ProtocolState.Applied : ProtocolState.NotApplied;
                if (ok) applied++;
            }

            // ---- 图标 ----
            if (cfg.Icons.Enabled)
            {
                List<DesktopLinkInfo> links = null;
                try { links = ctx.Shell.EnumerateDesktopLinks(); } catch { }

                foreach (var a in cfg.Icons.Assignments)
                {
                    total++;
                    var hit = MatchLink(a, links);
                    var ok = false;

                    if (hit != null && !string.IsNullOrWhiteSpace(a.LocalPath))
                    {
                        try
                        {
                            var cur = ctx.Shell.GetIconLocation(hit.LinkPath, out var idx);
                            ok = string.Equals(cur, a.LocalPath, StringComparison.OrdinalIgnoreCase)
                                 && idx == 0;
                        }
                        catch { }
                    }

                    var key = "icon:" + a.LinkFileName;
                    r.Items[key] = ok ? ProtocolState.Applied : ProtocolState.NotApplied;
                    if (ok) applied++;
                }
            }

            if (total == 0)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.NotApplied, "还没有选择任何美化项"));
            }

            if (applied == total)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.Applied, $"{applied}/{total} 项已生效"));
            }

            if (applied > 0)
            {
                return Task.FromResult(ProtocolStateResult.Of(
                    ProtocolState.Partial, $"{applied}/{total} 项已生效"));
            }

            return Task.FromResult(ProtocolStateResult.Of(
                ProtocolState.NotApplied, $"0/{total} 项生效"));
        }

        // ------------------------------------------------------------ 回滚

        public override Task<RollbackResult> RollbackAsync(IContext ctx, CancellationToken ct)
        {
            var cfg = Config;
            int restored = 0;

            foreach (var a in cfg.Icons.Assignments)
            {
                if (string.IsNullOrWhiteSpace(a.LinkPath) || !File.Exists(a.LinkPath)) continue;
                try
                {
                    if (string.IsNullOrWhiteSpace(a.OriginalIconPath))
                    {
                        // 原本就是系统默认图标
                        if (ctx.Shell.ResetIcon(a.LinkPath)) restored++;
                    }
                    else if (ctx.Shell.SetIcon(a.LinkPath, a.OriginalIconPath, a.OriginalIconIndex))
                    {
                        restored++;
                    }
                }
                catch (Exception ex)
                {
                    ctx.Log.Warn($"还原图标失败 {a.LinkFileName}: {ex.Message}");
                }
            }

            ctx.Shell.NotifyChanged();

            return Task.FromResult(new RollbackResult
            {
                Ok = restored > 0,
                RestoredCount = restored,
                Message = restored > 0
                    ? $"已还原 {restored} 个图标（壁纸需手动改回）"
                    : "没有可还原的项"
            });
        }

        // ------------------------------------------------------------ 资源补充

        private async Task<string> EnsureWallpaperAsync(string itemId, IContext ctx, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(itemId)) return null;

            var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindWallpaper, itemId);
            if (local != null) return local;

            try
            {
                var repo = Repo(ctx);
                var cat = await repo.LoadCatalogAsync(RepoCatalogService.KindWallpaper, false, ct)
                                      .ConfigureAwait(false);
                var item = cat.Items.Find(x => string.Equals(x.Id, itemId, StringComparison.OrdinalIgnoreCase));
                if (item == null)
                {
                    ctx.Log.Warn($"仓库清单里没有这个壁纸：{itemId}");
                    return null;
                }
                return await repo.EnsureAssetAsync(RepoCatalogService.KindWallpaper, item, null, ct)
                                 .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ctx.Log.Warn($"补下载壁纸失败：{ex.Message}");
                return null;
            }
        }

        private async Task<string> EnsureIconAsync(string iconId, IContext ctx, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(iconId)) return null;

            var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindIcon, iconId);
            if (local != null) return local;

            try
            {
                var repo = Repo(ctx);
                var cat = await repo.LoadCatalogAsync(RepoCatalogService.KindIcon, false, ct)
                                      .ConfigureAwait(false);
                var item = cat.Items.Find(x => string.Equals(x.Id, iconId, StringComparison.OrdinalIgnoreCase));
                if (item == null)
                {
                    ctx.Log.Warn($"仓库清单里没有这个图标：{iconId}");
                    return null;
                }
                return await repo.EnsureAssetAsync(RepoCatalogService.KindIcon, item, null, ct)
                                 .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ctx.Log.Warn($"补下载图标失败：{ex.Message}");
                return null;
            }
        }

        // ------------------------------------------------------------ 辅助

        private static string ArgStr(PlannedAction a, string key)
        {
            if (a?.Args == null) return string.Empty;
            return a.Args.TryGetValue(key, out var v) ? (v?.ToString() ?? string.Empty) : string.Empty;
        }

        private static WallpaperService.WallpaperStyle ParseStyle(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return WallpaperService.WallpaperStyle.Fill;
            if (Enum.TryParse<WallpaperService.WallpaperStyle>(s, true, out var v)) return v;
            return WallpaperService.WallpaperStyle.Fill;
        }
    }
}
