using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Aether.Capabilities.Icon;
using Aether.Capabilities.Image;
using Aether.Foundation;

namespace Aether.Capabilities.Asset
{
    /// <summary>
    /// 本地素材在清单里的投影。
    ///
    /// 字段与 Protocols.Beautify 的 CatalogItem 一一对应，但这里不能直接返回
    /// Catalog —— Catalog / CatalogItem 定义在 Beautify 程序集，而 Beautify 反过来
    /// 依赖 Capabilities。依赖方向不允许倒过来，所以由 ViewModel 做一次零成本映射。
    /// </summary>
    public sealed class AssetItem
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;

        /// <summary>相对 data/assets/&lt;kind&gt;/ 的文件名，如 local-1a2b3c4d.jpg</summary>
        public string File { get; set; } = string.Empty;

        public string Thumb { get; set; } = string.Empty;

        public int Width { get; set; }
        public int Height { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new List<string>();

        public string SizeText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : string.Empty;

        public override string ToString() => $"{Id} {Name}";
    }

    /// <summary>与 <see cref="AssetItem"/> 配套的清单容器，结构对齐 Beautify 的 Catalog。</summary>
    public sealed class AssetCatalog
    {
        public int Version { get; set; } = 1;
        public string Updated { get; set; } = string.Empty;
        public List<AssetItem> Items { get; set; } = new List<AssetItem>();

        public string StaleReason { get; set; } = string.Empty;

        public bool IsStale => !string.IsNullOrEmpty(StaleReason);
    }

    /// <summary>data/config/assets-local.json 里的一条记录。</summary>
    public sealed class LocalAssetRecord
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string File { get; set; } = string.Empty;

        /// <summary>导入时用户选中的原始路径（诊断与重新导入用）。</summary>
        public string SourcePath { get; set; } = string.Empty;

        /// <summary>导入时间，本地时间 yyyy-MM-dd HH:mm:ss。</summary>
        public string ImportedAt { get; set; } = string.Empty;

        /// <summary>源文件 sha256（不是落盘 JPG/ICO 的哈希，用来判断「同一张图再导入一次」）。</summary>
        public string Sha256 { get; set; } = string.Empty;

        public int Width { get; set; }
        public int Height { get; set; }
        public long Size { get; set; }
    }

    public sealed class LocalAssetIndex
    {
        public int Version { get; set; } = 1;
        public string Updated { get; set; } = string.Empty;
        public List<LocalAssetRecord> Items { get; set; } = new List<LocalAssetRecord>();
    }

    /// <summary>
    /// 本地素材导入（W5）。
    ///
    /// 落盘位置固定在 ToolboxRoot 下：
    ///   data/assets/wallpapers/local-&lt;sha8&gt;.jpg
    ///   data/assets/icons/local-&lt;sha8&gt;.ico
    ///   data/config/assets-local.json
    ///
    /// 为什么不能写 %LOCALAPPDATA%：目标机 C 盘每次关机都还原，写进去等于没导入。
    /// 与仓库下载的素材同目录，这样 RepoCatalogService.FindLocalAsset 不用任何改动
    /// 就能认出本地项（id 即文件名去掉扩展名）。
    /// </summary>
    public sealed class LocalAssetService
    {
        public const string KindWallpaper = "wallpapers";
        public const string KindIcon = "icons";
        public const string IndexFileName = "assets-local.json";

        /// <summary>图标统一按这套尺寸生成/校验。</summary>
        public static readonly int[] IconSizes = { 16, 24, 32, 48, 64, 128, 256 };

        private const int WallpaperMaxWidth = 1920;
        private const long WallpaperQuality = 95;

        private readonly ILogSink _log;
        private readonly IconService _icon;
        private readonly ImageService _image;
        private readonly object _gate = new object();

        public LocalAssetService(ILogSink log = null)
        {
            _log = log ?? NullLogSink.Instance;
            _icon = new IconService(_log);
            _image = new ImageService(_log);
        }

        // ---------------------------------------------------------------- 路径

        public static string IndexPath => Path.Combine(AppPaths.Config, IndexFileName);

        public static string DirFor(string kind) => IsIconKind(kind) ? AppPaths.Icons : AppPaths.Wallpapers;

        private static bool IsIconKind(string kind)
            => string.Equals(kind, KindIcon, StringComparison.OrdinalIgnoreCase)
               || string.Equals(kind, "icon", StringComparison.OrdinalIgnoreCase);

        private static string KindText(string kind) => IsIconKind(kind) ? KindIcon : KindWallpaper;

        // ---------------------------------------------------------------- 导入壁纸

        /// <summary>
        /// 导入一张本地壁纸：校验是图片 → 转 1920 宽 JPG（质量 95）→ local-&lt;sha8&gt;.jpg → 写索引。
        /// 同一张图重复导入是幂等的，返回已有记录。
        /// </summary>
        public AssetItem ImportWallpaper(string srcPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath))
                {
                    _log.Warn($"本地壁纸不存在：{srcPath}");
                    return null;
                }

                if (!_image.TryGetSize(srcPath, out var srcW, out var srcH) || srcW <= 0 || srcH <= 0)
                {
                    _log.Warn($"不是可识别的图片：{Path.GetFileName(srcPath)}");
                    return null;
                }

                var sha = Sha256File(srcPath);
                if (string.IsNullOrEmpty(sha)) return null;

                var id = "local-" + sha.Substring(0, 8);
                var dir = AppPaths.Wallpapers;
                Directory.CreateDirectory(dir);

                var fileName = id + ".jpg";
                var dest = Path.Combine(dir, fileName);

                if (!IsUsableJpg(dest))
                {
                    // ImageService.Convert 就是「等比缩到 1920 宽 + 质量 95 + 白底」，
                    // 与 ThumbService.ConvertToJpg(1920, 95) 同一套参数；区别只在于
                    // 这里能指定 local-<sha8>.jpg 这个文件名（ThumbService 强制用源名）。
                    if (!_image.Convert(srcPath, dest, WallpaperQuality, WallpaperMaxWidth))
                    {
                        _log.Warn($"本地壁纸转换失败：{Path.GetFileName(srcPath)}");
                        return null;
                    }
                }

                _image.TryGetSize(dest, out var w, out var h);

                var rec = new LocalAssetRecord
                {
                    Id = id,
                    Kind = KindWallpaper,
                    Name = Path.GetFileNameWithoutExtension(srcPath) ?? id,
                    File = fileName,
                    SourcePath = Path.GetFullPath(srcPath),
                    ImportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Sha256 = sha,
                    Width = w,
                    Height = h,
                    Size = new FileInfo(dest).Length
                };

                Upsert(rec);
                _log.Info($"导入本地壁纸：{rec.Name} → {fileName}（{w}×{h}，" +
                          $"{rec.Size / 1024} KB，源 {srcW}×{srcH}）");
                return ToItem(rec);
            }
            catch (Exception ex)
            {
                _log.Error($"导入本地壁纸失败：{srcPath}", ex);
                return null;
            }
        }

        // ---------------------------------------------------------------- 导入图标

        /// <summary>
        /// 导入一个本地图标，按扩展名分派：
        ///   .png/.jpg/.jpeg/.bmp/.gif → ConvertToIco（多尺寸，256 用 PNG 帧）
        ///   .ico                      → 校验帧后原样复制
        ///   .exe/.dll                 → ExtractFromFile 四级回退 → 原生帧 ICO
        ///   .lnk                      → ExtractFromLnk 拿目标 exe + 索引再走四级回退
        /// </summary>
        public AssetItem ImportIcon(string srcPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath))
                {
                    _log.Warn($"本地图标不存在：{srcPath}");
                    return null;
                }

                var ext = (Path.GetExtension(srcPath) ?? string.Empty).ToLowerInvariant();
                var sha = Sha256File(srcPath);
                if (string.IsNullOrEmpty(sha)) return null;

                var id = "local-" + sha.Substring(0, 8);
                var dir = AppPaths.Icons;
                Directory.CreateDirectory(dir);

                var fileName = id + ".ico";
                var dest = Path.Combine(dir, fileName);

                int w = 0, h = 0;
                bool ok;

                switch (ext)
                {
                    case ".png":
                    case ".jpg":
                    case ".jpeg":
                    case ".bmp":
                    case ".gif":
                        ok = !string.IsNullOrEmpty(_icon.ConvertToIco(srcPath, dest, IconSizes));
                        if (ok) w = h = LargestIcoSize(dest);
                        break;

                    case ".ico":
                        {
                            var frames = IconService.ReadIcoSizes(srcPath);
                            if (frames.Count == 0)
                            {
                                _log.Warn($"ICO 里没有可用帧：{Path.GetFileName(srcPath)}");
                                return null;
                            }
                            File.Copy(srcPath, dest, true);
                            ok = true;
                            w = h = MaxOf(frames);
                            break;
                        }

                    case ".exe":
                    case ".dll":
                        ok = ImportFromBinary(srcPath, dest, out w, out h);
                        break;

                    case ".lnk":
                        ok = ImportFromLink(srcPath, dest, out w, out h);
                        break;

                    default:
                        _log.Warn($"不支持的图标来源：{ext}（{Path.GetFileName(srcPath)}）");
                        return null;
                }

                if (!ok || !File.Exists(dest))
                {
                    _log.Warn($"本地图标导入失败：{Path.GetFileName(srcPath)}");
                    return null;
                }

                var rec = new LocalAssetRecord
                {
                    Id = id,
                    Kind = KindIcon,
                    Name = Path.GetFileNameWithoutExtension(srcPath) ?? id,
                    File = fileName,
                    SourcePath = Path.GetFullPath(srcPath),
                    ImportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Sha256 = sha,
                    Width = w,
                    Height = h,
                    Size = new FileInfo(dest).Length
                };

                Upsert(rec);
                _log.Info($"导入本地图标：{rec.Name} → {fileName}（{w}×{h}，" +
                          $"{rec.Size / 1024} KB，{ext}）");
                return ToItem(rec);
            }
            catch (Exception ex)
            {
                _log.Error($"导入本地图标失败：{srcPath}", ex);
                return null;
            }
        }

        private bool ImportFromBinary(string path, string dest, out int w, out int h)
        {
            var ex = _icon.ExtractFromFile(path, IconSizes);
            return SaveExtracted(ex, dest, out w, out h);
        }

        private bool ImportFromLink(string lnkPath, string dest, out int w, out int h)
        {
            var ex = _icon.ExtractFromLnk(lnkPath, IconSizes);
            return SaveExtracted(ex, dest, out w, out h);
        }

        /// <summary>
        /// 提取结果的落盘策略：原生帧够多（≥3 尺寸）就原样用，
        /// 原生帧不够才退回 ConvertToIco 从最大帧重采样 —— 重采样会丢掉 48 的锐度，
        /// 所以只在没有原生多帧的情况下用。
        /// </summary>
        private bool SaveExtracted(IconService.ExtractedIcon ex, string dest, out int w, out int h)
        {
            w = 0;
            h = 0;
            if (ex == null || !ex.Ok) return false;

            w = ex.Width;
            h = ex.Height;

            if (ex.Frames.Count >= 3 && File.Exists(ex.IcoPath))
            {
                File.Copy(ex.IcoPath, dest, true);
                return true;
            }

            if (!string.IsNullOrEmpty(ex.PngPath) && File.Exists(ex.PngPath))
            {
                var ico = _icon.ConvertToIco(ex.PngPath, dest, IconSizes);
                if (ico != null)
                {
                    w = h = LargestIcoSize(dest);
                    return true;
                }
            }

            return false;
        }

        // ---------------------------------------------------------------- 清单

        /// <summary>
        /// 返回本地导入的素材清单。文件被手工删掉的记录会被跳过（索引里留着，
        /// 下次同名导入会覆盖），这样 UI 里不会出现点了没反应的死条目。
        /// </summary>
        public AssetCatalog ListLocal(string kind)
        {
            var k = KindText(kind);
            var dir = DirFor(k);
            var cat = new AssetCatalog { Updated = "本地导入" };

            LocalAssetIndex idx;
            lock (_gate) idx = LoadIndex();

            foreach (var r in idx.Items)
            {
                if (!string.Equals(r.Kind, k, StringComparison.OrdinalIgnoreCase)) continue;

                var p = Path.Combine(dir, r.File);
                if (!File.Exists(p)) continue;

                var item = ToItem(r);
                try { item.Size = new FileInfo(p).Length; } catch { }

                if (k == KindIcon)
                {
                    var sizes = IconService.ReadIcoSizes(p);
                    if (sizes.Count > 0) item.Width = item.Height = MaxOf(sizes);
                }
                else if (_image.TryGetSize(p, out var w, out var h))
                {
                    item.Width = w;
                    item.Height = h;
                }

                cat.Items.Add(item);
            }

            return cat;
        }

        /// <summary>
        /// 删除本地素材：删文件 + 删索引。
        /// 不动已应用的桌面状态 —— 当前壁纸/快捷方式图标仍是它，也不回滚，
        /// 用户要还原走美化页的「还原默认图标」。
        /// </summary>
        public bool RemoveLocal(string kind, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            var k = KindText(kind);

            lock (_gate)
            {
                var idx = LoadIndex();
                LocalAssetRecord rec = null;
                foreach (var r in idx.Items)
                {
                    if (string.Equals(r.Kind, k, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        rec = r;
                        break;
                    }
                }

                if (rec == null)
                {
                    _log.Debug($"本地素材索引里没有 {id}");
                    return false;
                }

                var p = Path.Combine(DirFor(k), rec.File);
                try
                {
                    if (File.Exists(p)) File.Delete(p);
                }
                catch (Exception ex)
                {
                    _log.Warn($"删除本地素材文件失败 {rec.File}: {ex.Message}");
                    return false;
                }

                idx.Items.Remove(rec);
                SaveIndex(idx);
                _log.Info($"已移除本地素材：{rec.Name}（桌面已应用的状态保持不动）");
                return true;
            }
        }

        // ---------------------------------------------------------------- 索引

        private LocalAssetIndex LoadIndex()
        {
            var idx = Json.LoadFile<LocalAssetIndex>(IndexPath);
            if (idx == null) idx = new LocalAssetIndex();
            if (idx.Items == null) idx.Items = new List<LocalAssetRecord>();
            return idx;
        }

        private void SaveIndex(LocalAssetIndex idx)
        {
            idx.Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Json.SaveFile(IndexPath, idx);
        }

        private void Upsert(LocalAssetRecord rec)
        {
            lock (_gate)
            {
                var idx = LoadIndex();
                LocalAssetRecord old = null;
                foreach (var r in idx.Items)
                {
                    if (string.Equals(r.Id, rec.Id, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Kind, rec.Kind, StringComparison.OrdinalIgnoreCase))
                    {
                        old = r;
                        break;
                    }
                }
                if (old != null) idx.Items.Remove(old);
                idx.Items.Add(rec);
                SaveIndex(idx);
            }
        }

        private static AssetItem ToItem(LocalAssetRecord r)
        {
            return new AssetItem
            {
                Id = r.Id,
                Name = string.IsNullOrWhiteSpace(r.Name) ? r.Id : r.Name,
                File = r.File,
                Width = r.Width,
                Height = r.Height,
                Size = r.Size,
                Sha256 = r.Sha256,
                Note = "本地导入 · " + FileNameOf(r.SourcePath),
                Tags = new List<string> { "本地" }
            };
        }

        // ---------------------------------------------------------------- 辅助

        private string Sha256File(string path)
        {
            try
            {
                using var sha = SHA256.Create();
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
            catch (Exception ex)
            {
                _log.Warn($"计算 sha256 失败 {Path.GetFileName(path)}: {ex.Message}");
                return null;
            }
        }

        /// <summary>判断 JPG 是否完整：SOI(FF D8) + EOI(FF D9)。崩溃留下的半截文件不算。</summary>
        private static bool IsUsableJpg(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 4) return false;
                int b0 = fs.ReadByte(), b1 = fs.ReadByte();
                if (b0 != 0xFF || b1 != 0xD8) return false;
                fs.Seek(-2, SeekOrigin.End);
                int e0 = fs.ReadByte(), e1 = fs.ReadByte();
                return e0 == 0xFF && e1 == 0xD9;
            }
            catch { return false; }
        }

        private static int LargestIcoSize(string icoPath) => MaxOf(IconService.ReadIcoSizes(icoPath));

        private static int MaxOf(List<int> list)
        {
            int m = 0;
            if (list == null) return m;
            foreach (var s in list) if (s > m) m = s;
            return m;
        }

        private static string FileNameOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            try
            {
                var name = Path.GetFileName(path);
                return string.IsNullOrEmpty(name) ? path : name;
            }
            catch { return path; }
        }
    }
}
