# 协议目录

每个子目录是一个协议（模块）。主程序启动时扫描这里，读 `protocol.json` 并加载实现。

**加一个协议不需要改主程序任何一行代码。**

---

## 最小结构

```
modules/my-protocol/
├─ protocol.json
└─ MyProtocol.dll
```

## protocol.json

```jsonc
{
  "id": "my-protocol",
  "name": "我的协议",
  "subtitle": "一句话说明",
  "version": "1.0.0",
  "author": "YG",
  "accent": "#A855F7",
  "order": 100,
  "type": "native",
  "entry": "MyProtocol.dll",
  "view": "MyNamespace.MyProtocolView",

  "requires": {
    "admin": false,
    "minOs": "6.1",
    "dotnet": "6.0",
    "paths": []
  },

  "permissions": ["fs.write.data", "registry.write.hkcu"]
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | ✅ | 唯一标识，kebab-case，同时是配置文件名 |
| `name` | ✅ | 显示名 |
| `order` | | 导航排序，小的在前 |
| `type` | ✅ | `native`（C# dll）。`declarative`（纯 JSON 指令）**尚未实现**，写这种类型会被标红，见 [docs/09](../docs/09-扩展能力总览与扩展方案.md) |
| `entry` | native 必填 | dll 文件名，与本目录同级 |
| `view` | | UserControl 的完整类型名，留空则显示占位页 |
| `accent` | | 主题强调色 |
| `permissions` | | 声明该协议会碰什么。**当前只作声明，不校验**（校验在 v0.5.1 落地） |
| `requires` | | `admin` / `minOs` / `dotnet` / `paths`。**当前只作声明，不预检** |

权限词表（与三个现有协议的 manifest 一致）：

| 权限 | 覆盖 |
|---|---|
| `fs.write.data` | 只写 `${DATA}` 下的配置/缓存/日志 |
| `fs.write.system` | 任意路径写（安装类协议才要） |
| `registry.write.hkcu` | HKCU 写 |
| `registry.write.hklm` | HKLM 写，需管理员 |
| `process.kill` | 结束进程 |
| `shell.shortcut` | 创建/改 `.lnk` |
| `shell.assoc` | 改文件关联 |
| `desktop.wallpaper` | 换壁纸 |
| `net.http` | 出网 |

## 实现 IProtocol

引用 `Aether.Core.dll` 和 `Aether.Foundation.dll`（从主程序目录拿）。

```csharp
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Protocols;
using Aether.Foundation;

namespace MyNamespace
{
    public sealed class MyProtocol : ProtocolBase
    {
        private ProtocolManifest _manifest;

        public override ProtocolManifest Manifest =>
            _manifest ??= Json.LoadFile<ProtocolManifest>(
                System.IO.Path.Combine(AppPaths.Modules, "my-protocol", "protocol.json"));

        // 环境体检：管理员？路径在？依赖软件装了？
        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ValidateResult.Pass());

        // 生成计划。只对"未应用"的项生成 Action。
        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(
            IContext ctx, CancellationToken ct)
        {
            var list = new List<PlannedAction>
            {
                new PlannedAction
                {
                    Id = "step-1",
                    Type = "fs.ensureDir",
                    Description = "确保目录存在",
                    Args = { ["path"] = "${DATA}\\my-protocol" }
                }
            };
            return Task.FromResult<IReadOnlyList<PlannedAction>>(list);
        }

        // 执行单步
        public override Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            try
            {
                switch (action.Type)
                {
                    case "fs.ensureDir":
                        var p = ctx.Paths.Expand((string)action.Args["path"]);
                        System.IO.Directory.CreateDirectory(p);
                        return Task.FromResult(ActionResult.Success(p));

                    default:
                        return Task.FromResult(ActionResult.Fail("未知动作：" + action.Type));
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(ActionResult.Fail(ex.Message, ex));
            }
        }

        // 探测当前是否已生效
        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(ProtocolStateResult.Of(ProtocolState.NotApplied));
    }
}
```

## 能拿到的上下文

`IContext` 提供：

| 成员 | 说明 |
|---|---|
| `ctx.Paths.Expand("${DATA}")` | 路径变量展开（见 docs §7.5） |
| `ctx.Config.Get<T>(id)` / `Set` | 本协议的配置，存 `data\config\<id>.json` |
| `ctx.Log.Info/Warn/Error` | 结构化日志，自动进 UI 和文件 |
| `ctx.LogSink` | 窄接口版本，交给能力层用 |
| `ctx.IsElevated` | 是否管理员 |
| `ctx.Render` | 渲染档位（A/B/C/D）、Tier、DWM 状态 |

### 能力层（M2 起可用）

不用自己写 P/Invoke，这些都已封装好并带降级：

| 能力 | 主要方法 |
|---|---|
| `ctx.Registry` | `GetString/SetString/DeleteKey/KeyExists`，**每次写入前自动快照**，可 `Restore` |
| `ctx.Shell` | `EnumerateDesktopLinks/SetIcon/ResetIcon/GetIconLocation/CreateShortcut/NotifyChanged` |
| `ctx.Icon` | `ConvertToIco(png, ico)` → 7 帧（16/24/32/48/64/128/256） |
| `ctx.Wallpaper` | `Apply(path, style)` / `Current` / `IsApplied` |
| `ctx.Processes` | `Find/Kill`（四级降级：Kill → taskkill /t → sc stop → 引导） |
| `ctx.Http` | `GetStringAsync/GetBytesAsync/DownloadAsync`，自动走镜像链 + 断点续传 + SHA256 校验 |

**还没接进 `IContext` 的三个能力**（`Aether.Capabilities` 里有实现，协议层拿不到）：

| 能力 | 位置 | 什么时候接 |
|---|---|---|
| `ArchiveService` | `Archive/ArchiveService.cs`（`ExtractZip` / `ListEntries` / `CreateZip`） | v0.5.0，声明式轨道要用 |
| `CryptoService` | `Crypto/CryptoService.cs`（`Sha256File` / `VerifyFile`） | 同上 |
| `MirrorService` | `Http/MirrorService.cs`（`ResolveCandidates` / `ToJsdelivr`） | 同上。现在只能通过 `ctx.Http.Mirror` 间接拿到 |

## 带 UI 的协议

协议可以自带 WPF 界面。`protocol.json` 里填 `view`：

```jsonc
{
  "view": "MyNamespace.Views.MyProtocolView"
}
```

主程序会反射创建这个类型，如果它实现了 `IProtocolView` 就注入上下文：

```csharp
using System.Windows.Controls;
using Aether.Core.Protocols;

namespace MyNamespace.Views
{
    public partial class MyProtocolView : UserControl, IProtocolView
    {
        public MyProtocolView() => InitializeComponent();

        public void Initialize(IContext ctx, IProtocol protocol)
        {
            DataContext = new MyViewModel(ctx, protocol);
        }
    }
}
```

模块项目的 csproj 要加：

```xml
<TargetFramework>net6.0-windows</TargetFramework>
<UseWPF>true</UseWPF>
<CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>
```

**三个坑**（`Aether.Protocols.Beautify` 全踩过）：

| 坑 | 表现 | 解决 |
|---|---|---|
| 设了 `<UICulture>` | BAML 被编进卫星程序集，`InitializeComponent()` 找不到资源 | 不要设 |
| `async Main` + `[STAThread]` | 编译器的同步包装不继承 STAThread，构造 `UserControl` 抛「必须为 STA」 | 同步 `Main` 内部调 async |
| `ProjectReference` 加 `Private="false"` | 编译期引用了但运行期找不到 dll | 要直接 `new` 的类型必须让 dll 复制过去 |

MVVM 基类在 `Aether.Core.Mvvm`（`ViewModelBase` / `RelayCommand`），Core 不引用 WPF，模块可直接用。
注意 `RelayCommand` 不挂 WPF 的 `CommandManager`，改状态后要显式 `RaiseCanExecuteChanged()`。

**建议**：界面里重新定义一份配色，不要引用主程序的 `Themes/Colors.xaml` ——
模块自包含，主程序换主题不会把模块搞崩。

## 硬性要求

1. **幂等**：跑 1 次和 100 次结果一致
2. **只写 D 盘**：配置、缓存、产物全部落 `${DATA}`，绝不碰 `%LOCALAPPDATA%`
3. **逻辑层不引 WPF**：`IProtocol` 实现本身不依赖 UI，才能单测和降级。
   需要界面的部分单独放 `Views/`，走 `IProtocolView` 注入
4. **失败要能解释**：`ActionResult.Fail` 的 message 要写清"为什么"和"下一步怎么办"

## 当前状态

| 协议 | id | 版本 | 状态 |
|---|---|---|---|
| 桌面美化 | `desktop-beautify` | 0.3.1 | ✅ 带自绘界面，素材仓库 + 缩略图 + 原子写盘 |
| 一键优化 | `one-click-optimize` | 0.4.0 | ✅ 五步，360 四级降级已实测 |
| 诊断中心 | `diagnostics` | 0.1.0 | 🔧 骨架可用（5 步流水线），无独立视图，M5 补完整版 |
| 资源下载 | `downloader` | — | ⏳ M6，依赖 [docs/09](../docs/09-扩展能力总览与扩展方案.md) §3.2 的 `IContext` 补全 |

现成参考实现看 `src/Aether.Protocols.Beautify/`：
壁纸网格、逐 `.lnk` 换图标、断网三级降级、协议视图宿主、缩略图缓存全在里面。

想扩什么、现在扩不了什么、按什么顺序补，见
[docs/09-扩展能力总览与扩展方案.md](../docs/09-扩展能力总览与扩展方案.md)。
