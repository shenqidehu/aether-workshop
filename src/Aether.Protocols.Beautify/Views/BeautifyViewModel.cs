using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Aether.Capabilities.Asset;
using Aether.Capabilities.Http;
using Aether.Core.Mvvm;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace Aether.Protocols.Beautify.Views
{
    // ================================================================ 条目模型

    public sealed class WallpaperItemVm : ViewModelBase
    {
        public CatalogItem Item { get; }

        public WallpaperItemVm(CatalogItem item) { Item = item; }

        public string Id => Item?.Id ?? string.Empty;
        public string Name => Item?.Name ?? string.Empty;
        public string SizeText => Item?.SizeText ?? string.Empty;
        public string Note => Item?.Note ?? string.Empty;

        public string TagsText =>
            Item?.Tags == null || Item.Tags.Count == 0 ? string.Empty : string.Join(" · ", Item.Tags);

        private ImageSource _thumb;
        public ImageSource Thumb
        {
            get => _thumb;
            set
            {
                if (SetProperty(ref _thumb, value)) OnPropertyChanged(nameof(HasThumb));
            }
        }

        public bool HasThumb => _thumb != null;

        private bool _isCurrent;
        /// <summary>当前系统上生效的就是这张。</summary>
        public bool IsCurrent
        {
            get => _isCurrent;
            set => SetProperty(ref _isCurrent, value);
        }

        private bool _isFetching;
        public bool IsFetching
        {
            get => _isFetching;
            set => SetProperty(ref _isFetching, value);
        }
    }

    public sealed class IconItemVm : ViewModelBase
    {
        public CatalogItem Item { get; }

        public IconItemVm(CatalogItem item) { Item = item; }

        public string Id => Item?.Id ?? string.Empty;
        public string Name => Item?.Name ?? string.Empty;
        public string TagsText =>
            Item?.Tags == null || Item.Tags.Count == 0 ? string.Empty : string.Join(" · ", Item.Tags);

        private ImageSource _thumb;
        public ImageSource Thumb
        {
            get => _thumb;
            set
            {
                if (SetProperty(ref _thumb, value)) OnPropertyChanged(nameof(HasThumb));
            }
        }

        public bool HasThumb => _thumb != null;
    }

    public sealed class LinkItemVm : ViewModelBase
    {
        public string LinkPath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string TargetPath { get; set; } = string.Empty;

        private ImageSource _icon;
        public ImageSource Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        private string _assignedIconId = string.Empty;
        public string AssignedIconId
        {
            get => _assignedIconId;
            set
            {
                if (SetProperty(ref _assignedIconId, value)) OnPropertyChanged(nameof(IsAssigned));
            }
        }

        public bool IsAssigned => !string.IsNullOrEmpty(_assignedIconId);
    }

    // ================================================================ 主 ViewModel

    /// <summary>
    /// 美化页的全部状态。
    ///
    /// 分工：这里只负责"挑"和"改配置"，真正的落地交给 BeautifyProtocol。
    /// 用户在这里点"应用"，等于立刻跑一次该子项的执行；
    /// 重启后点工具箱的"执行"，协议按配置整体重放。
    /// </summary>
    public sealed class BeautifyViewModel : ViewModelBase, IDisposable
    {
        private const int ThumbWidth = 320;

        private readonly IContext _ctx;
        private readonly BeautifyProtocol _proto;
        private readonly Dispatcher _ui;

        private BeautifyConfig _cfg;
        private CancellationTokenSource _prefetchCts;

        /// <summary>本地素材导入（W5）。与仓库下载共用 data/assets 目录，不写 %LOCALAPPDATA%。</summary>
        private readonly LocalAssetService _localAssets;

        public BeautifyViewModel(IContext ctx, BeautifyProtocol proto)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _proto = proto ?? throw new ArgumentNullException(nameof(proto));
            _ui = Dispatcher.CurrentDispatcher;
            _cfg = proto.Config;
            _localAssets = new LocalAssetService(ctx.LogSink);

            RefreshCommand = new RelayCommand(_ => _ = LoadAsync(true), _ => !IsBusy);
            ApplyWallpaperCommand = new RelayCommand(_ => _ = ApplyWallpaperAsync(),
                _ => !IsBusy && SelectedWallpaper != null);
            ApplyIconCommand = new RelayCommand(_ => _ = ApplyIconAsync(),
                _ => !IsBusy && SelectedLink != null && SelectedIcon != null);
            ResetIconCommand = new RelayCommand(_ => ResetSelectedIcon(),
                _ => !IsBusy && SelectedLink != null);
            OpenAssetsCommand = new RelayCommand(_ => OpenFolder(AppPaths.Assets));
            OpenRepoCommand = new RelayCommand(_ => OpenUrl(
                $"https://github.com/{_cfg.Repo.Owner}/{_cfg.Repo.Repo}"));

            // v0.6 W5：本地素材导入。OpenFileDialog 是 Win7 上唯一稳定可用的选择器
            //（CommonOpenFileDialog / Vista 对话框在无 Aero 的机器上会退化）。
            ImportWallpaperCommand = new RelayCommand(_ => ImportWallpaper(), _ => !IsBusy);
            ImportIconCommand = new RelayCommand(_ => ImportIcon(), _ => !IsBusy);
        }

        // ---------------------------------------------------------------- 集合

        public ObservableCollection<WallpaperItemVm> Wallpapers { get; }
            = new ObservableCollection<WallpaperItemVm>();

        public ObservableCollection<IconItemVm> Icons { get; }
            = new ObservableCollection<IconItemVm>();

        public ObservableCollection<LinkItemVm> Links { get; }
            = new ObservableCollection<LinkItemVm>();

        public IReadOnlyList<string> StyleOptions { get; }
            = new[] { "Fill", "Fit", "Stretch", "Center", "Tile" };

        // ---------------------------------------------------------------- 页签

        private int _tab;
        public int Tab
        {
            get => _tab;
            set
            {
                if (SetProperty(ref _tab, value))
                {
                    OnPropertyChanged(nameof(IsWallpaperTab));
                    OnPropertyChanged(nameof(IsIconTab));
                }
            }
        }

        public bool IsWallpaperTab
        {
            get => _tab == 0;
            set { if (value) Tab = 0; }
        }

        public bool IsIconTab
        {
            get => _tab == 1;
            set { if (value) Tab = 1; }
        }

        // ---------------------------------------------------------------- 选中

        private WallpaperItemVm _selectedWallpaper;
        public WallpaperItemVm SelectedWallpaper
        {
            get => _selectedWallpaper;
            set
            {
                if (SetProperty(ref _selectedWallpaper, value))
                {
                    OnPropertyChanged(nameof(HasWallpaperSelection));
                    OnPropertyChanged(nameof(WallpaperHint));
                    RaiseCommands();
                }
            }
        }

        public bool HasWallpaperSelection => _selectedWallpaper != null;

        public string WallpaperHint => _selectedWallpaper == null
            ? "从上面选一张壁纸"
            : $"{_selectedWallpaper.Name}  {_selectedWallpaper.SizeText}";

        private IconItemVm _selectedIcon;
        public IconItemVm SelectedIcon
        {
            get => _selectedIcon;
            set
            {
                if (SetProperty(ref _selectedIcon, value))
                {
                    OnPropertyChanged(nameof(IconHint));
                    RaiseCommands();
                }
            }
        }

        private LinkItemVm _selectedLink;
        public LinkItemVm SelectedLink
        {
            get => _selectedLink;
            set
            {
                if (SetProperty(ref _selectedLink, value))
                {
                    OnPropertyChanged(nameof(IconHint));
                    RaiseCommands();
                }
            }
        }

        public string IconHint
        {
            get
            {
                var link = _selectedLink == null ? "未选快捷方式" : _selectedLink.FileName;
                var icon = _selectedIcon == null ? "未选图标" : _selectedIcon.Name;
                return $"{link}  ←  {icon}";
            }
        }

        // ---------------------------------------------------------------- 状态

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(BusyText));
                    RaiseCommands();
                }
            }
        }

        public string BusyText => IsBusy ? "处理中…" : string.Empty;

        private string _statusText = "正在准备…";
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private string _staleHint = string.Empty;
        public string StaleHint
        {
            get => _staleHint;
            set
            {
                if (SetProperty(ref _staleHint, value)) OnPropertyChanged(nameof(HasStaleHint));
            }
        }

        public bool HasStaleHint => !string.IsNullOrEmpty(_staleHint);

        private string _wallpaperStyle;
        public string WallpaperStyle
        {
            get => _wallpaperStyle ?? (_wallpaperStyle = _cfg.Wallpaper.Style ?? "Fill");
            set
            {
                if (SetProperty(ref _wallpaperStyle, value))
                {
                    _cfg.Wallpaper.Style = value;
                    _cfg.Save();
                }
            }
        }

        // ---------------------------------------------------------------- 命令

        public ICommand RefreshCommand { get; }
        public ICommand ApplyWallpaperCommand { get; }
        public ICommand ApplyIconCommand { get; }
        public ICommand ResetIconCommand { get; }
        public ICommand OpenAssetsCommand { get; }
        public ICommand OpenRepoCommand { get; }

        /// <summary>「从本地添加」壁纸（W5）。XAML 按钮绑定这两个命令。</summary>
        public ICommand ImportWallpaperCommand { get; }

        /// <summary>「从本地添加」图标，支持 .ico/.png/.jpg 与 .exe/.dll/.lnk 提取（W5）。</summary>
        public ICommand ImportIconCommand { get; }

        private void RaiseCommands()
        {
            (RefreshCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ApplyWallpaperCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ApplyIconCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ResetIconCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ImportWallpaperCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ImportIconCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        // ---------------------------------------------------------------- 加载

        /// <summary>视图构造后调用一次。失败不影响主程序。</summary>
        public void Start() => _ = LoadAsync(false);

        /// <summary>
        /// 宿主关闭窗口时调用：取消后台预取。
        ///
        /// 场景：用户点"同步仓库"后网格开始预取 13 张壁纸，每张约 1~2 秒。
        /// 如果这时直接关窗口，进程会在下载/写盘中途被拆掉。
        /// 取消 + ThumbService 的原子写，保证下次启动拿到的缓存一定是完整的。
        /// </summary>
        public void Dispose()
        {
            try { _prefetchCts?.Cancel(); } catch { }
            try { _prefetchCts?.Dispose(); } catch { }
            _prefetchCts = null;
        }

        private async Task LoadAsync(bool forceRefresh)
        {
            if (IsBusy) return;
            IsBusy = true;

            try
            {
                _prefetchCts?.Cancel();
                _prefetchCts = new CancellationTokenSource();

                StatusText = forceRefresh ? "正在从仓库拉取清单…" : "正在读取清单…";

                var repo = _proto.Repo(_ctx);
                var wpCat = await repo.LoadCatalogAsync(
                    RepoCatalogService.KindWallpaper, forceRefresh).ConfigureAwait(true);
                var icCat = await repo.LoadCatalogAsync(
                    RepoCatalogService.KindIcon, forceRefresh).ConfigureAwait(true);

                BuildWallpapers(wpCat);
                BuildIcons(icCat);
                LoadLinks();

                var stale = new List<string>();
                if (wpCat.IsStale) stale.Add("壁纸：" + wpCat.StaleReason);
                if (icCat.IsStale) stale.Add("图标：" + icCat.StaleReason);
                StaleHint = string.Join("；", stale);

                StatusText = $"壁纸 {Wallpapers.Count} 项 · 图标 {Icons.Count} 项 · 桌面快捷方式 {Links.Count} 个";

                _ = FillThumbsAsync(_prefetchCts.Token);
                _ = PrefetchAsync(_prefetchCts.Token);
            }
            catch (Exception ex)
            {
                StatusText = "加载失败：" + ex.Message;
                _ctx.Log.Error("美化页加载失败", null, null, ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void BuildWallpapers(Catalog wpCat)
        {
            Wallpapers.Clear();

            // 本地导入的排前面：用户自己选的通常就是想立刻用的那张
            foreach (var local in SafeListLocal(RepoCatalogService.KindWallpaper))
            {
                Wallpapers.Add(new WallpaperItemVm(ToCatalogItem(local)));
            }

            foreach (var item in wpCat.Items)
            {
                Wallpapers.Add(new WallpaperItemVm(item));
            }

            // 标出当前生效的那张
            var currentId = _cfg.Wallpaper.ItemId;
            if (!string.IsNullOrEmpty(currentId))
            {
                foreach (var vm in Wallpapers)
                {
                    if (string.Equals(vm.Id, currentId, StringComparison.OrdinalIgnoreCase))
                    {
                        vm.IsCurrent = true;
                        break;
                    }
                }
            }
        }

        private void BuildIcons(Catalog icCat)
        {
            Icons.Clear();

            foreach (var local in SafeListLocal(RepoCatalogService.KindIcon))
            {
                Icons.Add(new IconItemVm(ToCatalogItem(local)));
            }

            foreach (var item in icCat.Items)
            {
                Icons.Add(new IconItemVm(item));
            }
        }

        /// <summary>索引文件损坏或权限不足时不要拖垮整页加载。</summary>
        private IReadOnlyList<AssetItem> SafeListLocal(string kind)
        {
            try
            {
                var cat = _localAssets.ListLocal(kind);
                if (cat == null || cat.Items == null) return Array.Empty<AssetItem>();
                return cat.Items;
            }
            catch (Exception ex)
            {
                _ctx.Log.Warn($"读取本地素材清单失败（{kind}）：{ex.Message}");
                return Array.Empty<AssetItem>();
            }
        }

        /// <summary>本地素材投影成仓库清单的同构条目（Id/File/尺寸全部对齐）。</summary>
        private static CatalogItem ToCatalogItem(AssetItem a)
        {
            return new CatalogItem
            {
                Id = a.Id,
                Name = a.Name,
                File = a.File,
                Thumb = a.Thumb,
                Width = a.Width,
                Height = a.Height,
                Size = a.Size,
                Sha256 = a.Sha256,
                Note = a.Note,
                Tags = a.Tags == null ? new List<string>() : new List<string>(a.Tags)
            };
        }

        private void LoadLinks()
        {
            Links.Clear();
            try
            {
                foreach (var l in _ctx.Shell.EnumerateDesktopLinks())
                {
                    var vm = new LinkItemVm
                    {
                        LinkPath = l.LinkPath,
                        FileName = Path.GetFileName(l.LinkPath),
                        DisplayName = string.IsNullOrWhiteSpace(l.DisplayName) ? l.FileName : l.DisplayName,
                        TargetPath = l.TargetPath ?? string.Empty
                    };

                    var a = _cfg.Icons.Find(vm.FileName);
                    if (a != null) vm.AssignedIconId = a.IconId ?? string.Empty;

                    Links.Add(vm);
                }
            }
            catch (Exception ex)
            {
                _ctx.Log.Warn("枚举桌面快捷方式失败：" + ex.Message);
            }

            // 图标预览后台补，先不阻塞
            _ = FillLinkIconsAsync();
        }

        // ---------------------------------------------------------------- 缩略图

        /// <summary>已下载的资源直接生成缩略图，很快。</summary>
        private async Task FillThumbsAsync(CancellationToken ct)
        {
            foreach (var vm in Wallpapers.ToList())
            {
                if (ct.IsCancellationRequested) return;
                if (vm.HasThumb) continue;

                var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindWallpaper, vm.Id);
                if (local == null) continue;

                var path = await Task.Run(() => ThumbService.GetOrCreate(local, ThumbWidth), ct)
                                       .ConfigureAwait(true);
                if (path == null) continue;

                vm.Thumb = ImageUtil.Load(path, ThumbWidth);
            }

            foreach (var vm in Icons.ToList())
            {
                if (ct.IsCancellationRequested) return;
                if (vm.HasThumb) continue;

                var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindIcon, vm.Id);
                if (local == null) continue;

                vm.Thumb = ImageUtil.LoadIcon(local, 128);
                await Task.Yield();
            }
        }

        /// <summary>
        /// 后台串行预取没下载过的壁纸，每下完一张立刻点亮。
        /// 串行 + 200 ms 间隔是为了不把教室网络打满。
        /// </summary>
        private async Task PrefetchAsync(CancellationToken ct)
        {
            var repo = _proto.Repo(_ctx);

            foreach (var vm in Wallpapers.ToList())
            {
                if (ct.IsCancellationRequested) return;
                if (vm.HasThumb) continue;

                try
                {
                    var local = RepoCatalogService.FindLocalAsset(
                        RepoCatalogService.KindWallpaper, vm.Id);

                    if (local == null)
                    {
                        vm.IsFetching = true;
                        local = await repo.EnsureAssetAsync(
                            RepoCatalogService.KindWallpaper, vm.Item, null, ct).ConfigureAwait(true);
                        vm.IsFetching = false;
                    }

                    if (local == null) continue;

                    var path = await Task.Run(() => ThumbService.GetOrCreate(local, ThumbWidth), ct)
                                           .ConfigureAwait(true);
                    if (path != null) vm.Thumb = ImageUtil.Load(path, ThumbWidth);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _ctx.Log.Debug($"预取壁纸失败 {vm.Id}: {ex.Message}");
                }

                try { await Task.Delay(200, ct).ConfigureAwait(true); }
                catch (OperationCanceledException) { return; }
            }

            // 图标体积小，一起补
            foreach (var vm in Icons.ToList())
            {
                if (ct.IsCancellationRequested) return;
                if (vm.HasThumb) continue;

                try
                {
                    var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindIcon, vm.Id);
                    if (local == null)
                    {
                        local = await repo.EnsureAssetAsync(
                            RepoCatalogService.KindIcon, vm.Item, null, ct).ConfigureAwait(true);
                    }
                    if (local == null) continue;

                    vm.Thumb = ImageUtil.LoadIcon(local, 128);
                }
                catch (OperationCanceledException) { return; }
                catch { }
            }
        }

        private async Task FillLinkIconsAsync()
        {
            foreach (var vm in Links.ToList())
            {
                try
                {
                    var path = vm.LinkPath;
                    var img = await Task.Run(() => ImageUtil.LoadShellIcon(path, true))
                                         .ConfigureAwait(true);
                    vm.Icon = img;
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 应用壁纸

        private async Task ApplyWallpaperAsync()
        {
            var vm = SelectedWallpaper;
            if (vm == null || IsBusy) return;

            IsBusy = true;
            try
            {
                StatusText = $"正在准备壁纸：{vm.Name}";

                var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindWallpaper, vm.Id);
                if (local == null)
                {
                    vm.IsFetching = true;
                    local = await _proto.Repo(_ctx).EnsureAssetAsync(
                        RepoCatalogService.KindWallpaper, vm.Item, null).ConfigureAwait(true);
                    vm.IsFetching = false;
                }

                if (local == null)
                {
                    StatusText = "壁纸下载失败，检查网络或换一张";
                    return;
                }

                var applied = _ctx.Wallpaper.Apply(local, ParseStyle(WallpaperStyle));
                if (string.IsNullOrEmpty(applied))
                {
                    StatusText = "设置壁纸失败";
                    return;
                }

                _cfg.Wallpaper.Enabled = true;
                _cfg.Wallpaper.ItemId = vm.Id;
                _cfg.Wallpaper.LocalPath = applied;
                _cfg.Wallpaper.Style = WallpaperStyle;
                _cfg.Save();
                _proto.ReloadConfig();

                foreach (var other in Wallpapers) other.IsCurrent = false;
                vm.IsCurrent = true;

                if (!vm.HasThumb)
                {
                    var thumbPath = await Task.Run(() => ThumbService.GetOrCreate(local, ThumbWidth))
                                             .ConfigureAwait(true);
                    if (thumbPath != null) vm.Thumb = ImageUtil.Load(thumbPath, ThumbWidth);
                }

                StatusText = $"壁纸已应用：{vm.Name}（{WallpaperStyle}）";
            }
            catch (Exception ex)
            {
                StatusText = "应用壁纸失败：" + ex.Message;
                _ctx.Log.Error("应用壁纸失败", null, null, ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ---------------------------------------------------------------- 应用图标

        private async Task ApplyIconAsync()
        {
            var link = SelectedLink;
            var icon = SelectedIcon;
            if (link == null || icon == null || IsBusy) return;

            IsBusy = true;
            try
            {
                StatusText = $"正在准备图标：{icon.Name}";

                var local = RepoCatalogService.FindLocalAsset(RepoCatalogService.KindIcon, icon.Id);
                if (local == null)
                {
                    local = await _proto.Repo(_ctx).EnsureAssetAsync(
                        RepoCatalogService.KindIcon, icon.Item, null).ConfigureAwait(true);
                }

                if (local == null)
                {
                    StatusText = "图标下载失败，检查网络或换一个";
                    return;
                }

                // 第一次替换前记下原图标，供回滚
                var a = _cfg.Icons.Find(link.FileName);
                if (a == null)
                {
                    a = new IconAssignment { LinkFileName = link.FileName };
                    _cfg.Icons.Assignments.Add(a);
                }

                if (string.IsNullOrEmpty(a.OriginalIconPath))
                {
                    var orig = _ctx.Shell.GetIconLocation(link.LinkPath, out var idx);
                    if (!string.IsNullOrEmpty(orig))
                    {
                        a.OriginalIconPath = orig;
                        a.OriginalIconIndex = idx;
                    }
                }

                if (!_ctx.Shell.SetIcon(link.LinkPath, local, 0))
                {
                    StatusText = "写入快捷方式失败：" + link.FileName;
                    return;
                }

                a.IconId = icon.Id;
                a.LocalPath = local;
                a.LinkPath = link.LinkPath;

                _cfg.Icons.Enabled = true;
                _cfg.Save();
                _proto.ReloadConfig();

                link.AssignedIconId = icon.Id;
                link.Icon = await Task.Run(() => ImageUtil.LoadShellIcon(link.LinkPath, true))
                                     .ConfigureAwait(true);

                StatusText = $"{link.FileName} 的图标已换成 {icon.Name}";
            }
            catch (Exception ex)
            {
                StatusText = "替换图标失败：" + ex.Message;
                _ctx.Log.Error("替换图标失败", null, null, ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ResetSelectedIcon()
        {
            var link = SelectedLink;
            if (link == null) return;

            try
            {
                if (!_ctx.Shell.ResetIcon(link.LinkPath))
                {
                    StatusText = "还原失败：" + link.FileName;
                    return;
                }

                var a = _cfg.Icons.Find(link.FileName);
                if (a != null)
                {
                    _cfg.Icons.Assignments.Remove(a);
                    _cfg.Save();
                    _proto.ReloadConfig();
                }

                link.AssignedIconId = string.Empty;
                link.Icon = ImageUtil.LoadShellIcon(link.LinkPath, true);

                StatusText = $"{link.FileName} 已还原为默认图标";
            }
            catch (Exception ex)
            {
                StatusText = "还原失败：" + ex.Message;
            }
        }

        // ---------------------------------------------------------------- 本地素材导入（W5）

        /// <summary>
        /// 从本地选一张图导入壁纸：转 1920 宽 JPG 落到 data/assets/wallpapers/，
        /// 索引写 data/config/assets-local.json，然后直接把新条目插到网格最前面。
        /// </summary>
        private void ImportWallpaper()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择本地壁纸",
                Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dlg.ShowDialog() != true) return;

            StatusText = "正在导入壁纸…";
            var item = _localAssets.ImportWallpaper(dlg.FileName);
            if (item == null)
            {
                StatusText = "导入失败：这个文件不是可识别的图片";
                return;
            }

            var vm = new WallpaperItemVm(ToCatalogItem(item));
            Wallpapers.Insert(0, vm);

            try
            {
                var local = Path.Combine(AppPaths.Wallpapers, item.File);
                var thumb = ThumbService.GetOrCreate(local, ThumbWidth);
                if (thumb != null) vm.Thumb = ImageUtil.Load(thumb, ThumbWidth);
            }
            catch (Exception ex)
            {
                _ctx.Log.Debug($"本地壁纸缩略图失败：{ex.Message}");
            }

            SelectedWallpaper = vm;
            StatusText = $"已导入本地壁纸：{item.Name}（{item.SizeText}）";
        }

        /// <summary>
        /// 从本地选图标：图片走 ConvertToIco，.ico 原样复制，
        /// .exe/.dll/.lnk 走 IconService 的四级回退提取原生帧。
        /// </summary>
        private void ImportIcon()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择图标或程序（.ico/.png/.jpg/.exe/.dll/.lnk）",
                Filter = "图标与程序|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.exe;*.dll;*.lnk|所有文件|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dlg.ShowDialog() != true) return;

            StatusText = "正在提取图标…";
            var item = _localAssets.ImportIcon(dlg.FileName);
            if (item == null)
            {
                StatusText = "导入失败：这个文件里没取到可用图标";
                return;
            }

            var vm = new IconItemVm(ToCatalogItem(item));
            Icons.Insert(0, vm);

            try
            {
                var local = Path.Combine(AppPaths.Icons, item.File);
                vm.Thumb = ImageUtil.LoadIcon(local, 128);
            }
            catch (Exception ex)
            {
                _ctx.Log.Debug($"本地图标缩略图失败：{ex.Message}");
            }

            Tab = 1;
            SelectedIcon = vm;
            StatusText = $"已导入本地图标：{item.Name}（{item.SizeText}）";
        }

        // ---------------------------------------------------------------- 辅助

        private static Capabilities.Wallpaper.WallpaperService.WallpaperStyle ParseStyle(string s)
        {
            if (Enum.TryParse<Capabilities.Wallpaper.WallpaperService.WallpaperStyle>(s, true, out var v))
                return v;
            return Capabilities.Wallpaper.WallpaperService.WallpaperStyle.Fill;
        }

        private static void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }
}
