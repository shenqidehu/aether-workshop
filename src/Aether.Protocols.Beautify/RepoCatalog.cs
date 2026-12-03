using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Capabilities.Http;
using Aether.Capabilities.Icon;
using Aether.Foundation;

namespace Aether.Protocols.Beautify
{
    /// <summary>仓库清单里的一条资源。</summary>
    public sealed class CatalogItem
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;

        /// <summary>相对仓库资源目录的文件路径，如 images/001.jpg</summary>
        public string File { get; set; } = string.Empty;

        /// <summary>可选的独立缩略图路径；没有就本地生成。</summary>
        public string Thumb { get; set; } = string.Empty;

        public int Width { get; set; }
        public int Height { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new List<string>();

        /// <summary>供 UI 显示的分辨率文本。</summary>
        public string SizeText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : string.Empty;

        public override string ToString() => $"{Id} {Name}";
    }

    public sealed class Catalog
    {
        public int Version { get; set; } = 1;
        public string Updated { get; set; } = string.Empty;
        public List<CatalogItem> Items { get; set; } = new List<CatalogItem>();

        /// <summary>非空时说明这份清单是从本地缓存读出来的，可能不是最新。</summary>
        public string StaleReason { get; set; } = string.Empty;

        public bool IsStale => !string.IsNullOrEmpty(StaleReason);
    }

    /// <summary>
    /// 资源仓库访问层。
    ///
    /// 三种降级路径（教室网络不稳，必须都能工作）：
    ///   1. 网络正常      → 拉最新 manifest.json
    ///   2. 网络失败但有缓存 → 用缓存的 manifest，标记 stale
    ///   3. 全失败          → 用本地已下载资产扫出来的清单
    /// </summary>
    public sealed class RepoCatalogService
    {
        public const string KindWallpaper = "wallpapers";
        public const string KindIcon = "icons";

        private readonly ILogSink _log;
        private readonly HttpService _http;
        private readonly IconService _icon;
        private readonly RepoConfig _repo;

        public RepoCatalogService(ILogSink log, HttpService http, IconService icon, RepoConfig repo)
        {
            _log = log ?? NullLogSink.Instance;
            _http = http;
            _icon = icon;
            _repo = repo ?? new RepoConfig();
        }

        // ---------------------------------------------------------------- 路径

        public static string AssetDir(string kind)
            => kind == KindIcon ? AppPaths.Icons : AppPaths.Wallpapers;

        public static string ManifestCachePath(string kind)
            => Path.Combine(AppPaths.RepoCache, kind + ".manifest.json");

        private string DirFor(string kind)
            => kind == KindIcon ? _repo.IconDir : _repo.WallpaperDir;

        public string ManifestUrl(string kind)
            => $"{_repo.RawBase}/{DirFor(kind)}/manifest.json";

        public string AssetUrl(string kind, CatalogItem item)
            => $"{_repo.RawBase}/{DirFor(kind)}/{item.File.TrimStart('/')}";

        // ---------------------------------------------------------------- 清单

        /// <summary>拉清单。forceRefresh=false 时优先用未过期的缓存。</summary>
        public async Task<Catalog> LoadCatalogAsync(string kind, bool forceRefresh,
                                                    CancellationToken ct = default)
        {
            var cachePath = ManifestCachePath(kind);

            if (!forceRefresh && IsCacheFresh(cachePath))
            {
                var cached = Json.LoadFile<Catalog>(cachePath);
                if (cached != null && cached.Items.Count > 0)
                {
                    _log.Info($"使用缓存的 {kind} 清单（{cached.Items.Count} 项）");
                    return cached;
                }
            }

            try
            {
                var bytes = await _http.GetBytesAsync(ManifestUrl(kind), MirrorService.ModeAuto, ct)
                                       .ConfigureAwait(false);
                if (bytes != null && bytes.Length > 0)
                {
                    var text = System.Text.Encoding.UTF8.GetString(bytes);
                    var cat = Json.Deserialize<Catalog>(text);
                    if (cat != null && cat.Items != null && cat.Items.Count > 0)
                    {
                        Normalize(kind, cat);
                        try
                        {
                            Directory.CreateDirectory(AppPaths.RepoCache);
                            Json.SaveFile(cachePath, cat);
                        }
                        catch { }
                        _log.Info($"拉取 {kind} 清单成功：{cat.Items.Count} 项");
                        return cat;
                    }
                    _log.Warn($"{kind} 清单内容为空或格式不对");
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"拉取 {kind} 清单失败：{ex.Message}");
            }

            // 降级 1：过期缓存
            var stale = Json.LoadFile<Catalog>(cachePath);
            if (stale != null && stale.Items.Count > 0)
            {
                stale.StaleReason = "网络不可用，使用本地缓存清单";
                _log.Warn($"使用过期缓存清单：{kind}（{stale.Items.Count} 项）");
                return stale;
            }

            // 降级 2：扫本地已下载资产
            var local = ScanLocalAssets(kind);
            local.StaleReason = "网络不可用且无缓存，仅显示本地已下载资源";
            _log.Warn($"清单不可用，退回本地扫描：{kind}（{local.Items.Count} 项）");
            return local;
        }

        private bool IsCacheFresh(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (_repo.CacheMinutes <= 0) return false;
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
                return age.TotalMinutes < _repo.CacheMinutes;
            }
            catch { return false; }
        }

        private static void Normalize(string kind, Catalog cat)
        {
            foreach (var it in cat.Items)
            {
                if (string.IsNullOrWhiteSpace(it.Id))
                {
                    it.Id = Path.GetFileNameWithoutExtension(it.File ?? string.Empty);
                }
                if (string.IsNullOrWhiteSpace(it.Name)) it.Name = it.Id;
                it.Tags ??= new List<string>();
            }
            cat.Items.RemoveAll(x => string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.File));
        }

        /// <summary>扫本地资产目录，伪造一份清单，保证断网时 UI 不是空的。</summary>
        public static Catalog ScanLocalAssets(string kind)
        {
            var cat = new Catalog();
            var dir = AssetDir(kind);
            if (!Directory.Exists(dir)) return cat;

            string[] patterns = kind == KindIcon
                ? new[] { "*.ico" }
                : new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp" };

            foreach (var pat in patterns)
            {
                foreach (var f in Directory.GetFiles(dir, pat))
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    cat.Items.Add(new CatalogItem
                    {
                        Id = name,
                        Name = name,
                        File = Path.GetFileName(f),
                        Size = new FileInfo(f).Length
                    });
                }
            }

            cat.Updated = "本地";
            return cat;
        }

        // ---------------------------------------------------------------- 资产

        /// <summary>
        /// 确保资源已下载到本地，返回本地绝对路径。
        ///
        /// 落盘后的形态是「已适配 Win7」的：
        ///   壁纸 → JPG（≤1920 宽）
        ///   图标 → 多尺寸 ICO
        /// 这样每次重启重放时不需要再做格式转换，直接把路径塞给系统。
        /// </summary>
        public async Task<string> EnsureAssetAsync(string kind, CatalogItem item,
                                                   IProgress<DownloadProgress> progress = null,
                                                   CancellationToken ct = default)
        {
            if (item == null) return null;

            var dir = AssetDir(kind);
            Directory.CreateDirectory(dir);

            var baseName = SafeName(item.Id);
            var finalName = kind == KindIcon ? baseName + ".ico" : baseName + ".jpg";
            var localPath = Path.Combine(dir, finalName);

            if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
            {
                return localPath;
            }

            // 中转文件放 http 缓存目录，转换完就删
            Directory.CreateDirectory(AppPaths.HttpCache);
            var srcName = baseName + Path.GetExtension(item.File ?? ".jpg");
            var tmpPath = Path.Combine(AppPaths.HttpCache, srcName);

            var url = AssetUrl(kind, item);
            var opts = new DownloadOptions
            {
                ExpectedSha256 = string.IsNullOrWhiteSpace(item.Sha256) ? null : item.Sha256,
                Resume = true
            };

            var r = await _http.DownloadAsync(url, tmpPath, opts, progress, ct).ConfigureAwait(false);
            if (!r.Ok)
            {
                // 用户关窗口/切页导致的取消是正常收尾，不当失败记
                if (ct.IsCancellationRequested || r.Message == "已取消")
                {
                    _log.Debug($"资源下载已取消：{item.Id}");
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    return null;
                }

                _log.Warn($"资源下载失败：{item.Id} -> {r.Message}");
                return null;
            }

            try
            {
                if (kind == KindIcon)
                {
                    var ico = _icon.ConvertToIco(tmpPath, localPath);
                    if (ico == null)
                    {
                        _log.Warn($"图标转换失败：{item.Id}");
                        return null;
                    }
                    _log.Info($"图标就绪：{finalName}（{new FileInfo(localPath).Length / 1024} KB）");
                }
                else
                {
                    var jpg = ThumbService.ConvertToJpg(tmpPath, dir, 1920, 95, _log);
                    if (jpg == null)
                    {
                        _log.Warn($"壁纸转换失败：{item.Id}");
                        return null;
                    }
                    localPath = jpg;
                    _log.Info($"壁纸就绪：{Path.GetFileName(jpg)}（{new FileInfo(jpg).Length / 1024} KB）");
                }
            }
            catch (Exception ex)
            {
                _log.Error($"资源处理失败：{item.Id}", ex);
                return null;
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }

            return File.Exists(localPath) ? localPath : null;
        }

        /// <summary>已经下载过的本地路径，没有返回 null。用于不联网时快速判断。</summary>
        public static string FindLocalAsset(string kind, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var dir = AssetDir(kind);
            if (!Directory.Exists(dir)) return null;

            var name = SafeName(id);
            string[] exts = kind == KindIcon
                ? new[] { ".ico" }
                : new[] { ".jpg", ".jpeg", ".png", ".bmp" };

            foreach (var e in exts)
            {
                var p = Path.Combine(dir, name + e);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "unnamed";
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                s = s.Replace(c, '_');
            }
            return s;
        }
    }
}
