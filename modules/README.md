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
  "author": "提瓦特闪光",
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
| `type` | ✅ | `native`（C# dll）或 `declarative`（纯 JSON，见下节） |
| `entry` | native 必填 | dll 文件名，与本目录同级 |
| `actions` | declarative 用 | 动作序列文件名，默认 `actions.json` |
| `probeWhen` | declarative 用 | 探针表达式；成立表示"已应用"。留空则状态永远是 Unknown |
| `view` | | UserControl 的完整类型名，留空则显示占位页。两种类型都可以有 |
| `accent` | | 主题强调色 |
| `permissions` | | 声明该协议会碰什么。**执行前会校验**，缺了就拒（见下节） |
| `requires` | | `admin` / `minOs` / `dotnet` / `paths` 全部在加载时预检，不满足则导航栏置灰并显示原因 |

权限词表（12 个，写错名字会在加载期被查出来）：

| 权限 | 覆盖 |
|---|---|
| `fs.write.data` | `${TOOLBOX}` `${DATA}` `${CACHE}` `${DOWNLOADS}` `${ASSETS}` 桌面 `${TEMP}` |
| `fs.write.system` | 上述之外任意路径写/删 |
| `registry.read` | HKCU / HKLM 读 |
| `registry.write.hkcu` | HKCU 写 |
| `registry.write.hklm` | HKLM 写，需管理员 |
| `process.kill` | 结束进程 |
| `service.stop` | 停止系统服务，需管理员 |
| `shell.shortcut` | 创建/改 `.lnk` |
| `shell.assoc` | 改文件关联 |
| `desktop.wallpaper` | 换壁纸 |
| `net.http` | 出网 |
| `admin` | 执行前提（不是能力），需要提权 |
| `*` | 通配。只给内置受信模块用 |

## 权限如何生效（v0.5.1 起）

三道闸门，任何一道拦下来都会在执行前给出可读的原因：

1. **指令级** —— 每条指令执行前查映射表。例如 `reg.set` 要求 `registry.write.hkcu`，
   没声明就返回"权限不足，已拒绝执行 reg.set：缺少 registry.write.hkcu（修改当前用户注册表）"。
2. **参数级** —— 少数指令的权限取决于参数：
   - `fs.copy` / `fs.move` / `fs.delete` 目标越界时要 `fs.write.system`，
     **只写 `"unsafe": true` 不够**
   - `reg.set` / `reg.delete` / `env.set(scope=machine)` 写 HKLM 时要 `registry.write.hklm`
3. **体检级** —— 声明式协议在 `Validate` 阶段就把"动作超出已授予权限"报出来，
   而不是等跑到那一步才失败。

**声明式协议不用自己算权限**：宿主会扫一遍 `actions.json` 用到的指令推导出所需权限，
再与 manifest 声明的取交集。

- 声明了没用到 → 不算数
- 用到了没声明 → 削掉，执行到那一步被拒，且体检阶段就会提示
- manifest 完全没写 `permissions` → 直接用推导集（老模块兼容）

所以声明式模块推荐**干脆不写 `permissions`** —— 写了反而可能写少。
`starter-kit` 就是这种：manifest 里没有 `permissions`，界面上显示的作用范围
是从 6 个动作自动推出来的。

## 声明式协议（v0.5.0 起）

纯 JSON，没有 dll，不用编译。适合"下载 → 解压 → 复制 → 写注册表 → 刷新"这类组合动作。

```
modules/my-json-protocol/
├─ protocol.json      "type": "declarative"
├─ actions.json       动作序列
└─ payload/           可选，随包带的文件
```

`actions.json`：

```jsonc
{
  "version": 1,
  "actions": [
    { "id": "prep", "type": "fs.ensureDir", "desc": "准备工作目录",
      "args": { "path": "${DATA}\\my-thing" } },

    { "id": "fetch", "type": "http.get", "desc": "下载资源包", "optional": true,
      "args": { "url": "${repo.raw}/payload/pack.zip",
                "to": "${DOWNLOADS}\\pack.zip",
                "sha256": "可选" } },

    { "id": "unzip", "type": "archive.extract", "desc": "解压",
      "when": "file.exists('${DOWNLOADS}\\pack.zip')",
      "args": { "zip": "${DOWNLOADS}\\pack.zip", "dest": "${DATA}\\my-thing" } },

    { "id": "apply", "type": "reg.set", "desc": "写一个配置项",
      "args": { "hive": "HKCU", "key": "Software\\MyThing",
                "name": "Installed", "value": "1", "type": "dword" } },

    { "id": "refresh", "type": "shell.notify", "desc": "刷新桌面",
      "args": { "scope": "assoc" } }
  ]
}
```

字段：

| 字段 | 必填 | 说明 |
|---|---|---|
| `id` | | 步骤标识，日志里显示。留空自动编号 |
| `type` | ✅ | 指令名，见下表 |
| `desc` / `description` | | 给人看的一句话 |
| `args` | | 指令参数，值为字符串时支持 `${VAR}` |
| `when` | | 条件表达式，不成立则跳过该步 |
| `optional` | | 失败是否继续。默认 `false`（中断整个计划） |
| `risky` | | UI 标红提示 |

### 27 条内置指令

<!-- BEGIN:action-table （由 ActionTableGenerator 生成，不要手改） -->
| 指令 | 主要参数 | 权限 | 分组 | 说明 |
|---|---|---|---|---|
| `fs.copy` | `from` `to` `overwrite` | `fs.write.data` | 文件系统 | 复制文件或目录 |
| `fs.move` | `from` `to` `overwrite` | `fs.write.data` | 文件系统 | 移动或重命名 |
| `fs.delete` | `path` `recursive` `unsafe` | `fs.write.data` | 文件系统 | 只允许删工具箱、桌面、TEMP 之下，见安全说明 |
| `fs.ensureDir` | `path` | `fs.write.data` | 文件系统 | 建目录，已存在则跳过 |
| `fs.hash` | `path` `sha256?` | — | 文件系统 | 算 SHA256；给了 sha256 就顺便校验 |
| `http.get` | `url` `to` `sha256?` `retries` `mirror` | `net.http` | 网络 | 镜像链 + 断点续传；已存在且校验通过则跳过 |
| `http.multi` | `items[]` | `net.http` | 网络 | 串行下多个 |
| `archive.extract` | `zip` `dest` `filter?` `stripTopLevel` | `fs.write.data` | 压缩 | 自动剥 GitHub 压缩包的顶层目录 |
| `reg.set` | `hive` `key` `name?` `value` `type` | `registry.write.hkcu` | 注册表与关联 | type：string / expandString / dword / default |
| `reg.delete` | `hive` `key` `name?` | `registry.write.hkcu` | 注册表与关联 | 不给 name 就删整项 |
| `reg.read` | `hive` `key` `name?` | `registry.read` | 注册表与关联 | 结果进日志 |
| `assoc.set` | `progId` `exe` `extensions[]` `args?` `cleanUserChoice` | `shell.assoc` `registry.write.hkcu` | 注册表与关联 | 文件关联，自动清 UserChoice |
| `browser.default` | `exe` `schemes[]` `args?` `progId?` | `registry.write.hkcu` | 注册表与关联 | 默认浏览器 |
| `env.set` | `name` `value` `scope` | `registry.write.hkcu` | 注册表与关联 | 写注册表后广播 WM_SETTINGCHANGE |
| `shell.wallpaper` | `path` `style` | `desktop.wallpaper` `registry.write.hkcu` | 桌面与图标 | style：fill / fit / stretch / center / tile |
| `shell.wallpaper.restore` | `force?` | `desktop.wallpaper` `registry.write.hkcu` | 桌面与图标 | 还原成首次换壁纸之前的样子；force=true 重新记录当前壁纸为基准 |
| `shell.lnk.setIcon` | `lnk` `icon` `index` | `shell.shortcut` | 桌面与图标 | PNG 会自动转 ICO |
| `shell.lnk.setTarget` | `lnk` `target` `args?` `workDir?` | `shell.shortcut` | 桌面与图标 | 改快捷方式指向 |
| `shell.lnk.create` | `lnk` `target` `args?` `icon?` `description?` | `shell.shortcut` | 桌面与图标 | 新建快捷方式 |
| `shell.notify` | `scope` `path?` | — | 桌面与图标 | scope：assoc / item / directory |
| `icon.convert` | `from` `to` `sizes[]` | `fs.write.data` | 桌面与图标 | PNG 转多尺寸 ICO |
| `image.convert` | `from` `to` `quality?` `maxWidth?` | `fs.write.data` | 图片 | PNG / JPG / BMP 互转，可缩放 |
| `proc.kill` | `names[]` `retries` | `process.kill` | 进程与服务 | 四级降级（Kill → taskkill /t → sc stop → 引导） |
| `proc.wait` | `names[]` `timeoutMs` | — | 进程与服务 | 等进程退出，超时即失败 |
| `proc.list` | `names[]?` | — | 进程与服务 | 结果进日志 |
| `service.stop` | `names[]` | `service.stop` `admin` | 进程与服务 | 需管理员 |
| `diag.snapshot` | `out?` | `fs.write.data` | 诊断 | 写一份环境快照 JSON |
<!-- END:action-table -->

### 路径变量

`${TOOLBOX}` `${DATA}` `${CONFIG}` `${ASSETS}` `${CACHE}` `${DOWNLOADS}` `${BACKUP}` `${LOGS}` `${STATE}` `${MODULES}`
`${WINDIR}` `${SYSTEM32}` `${USERPROFILE}` `${TEMP}` `${FONTS}`
`${DESKTOP}` `${PUBLIC_DESKTOP}` `${STARTMENU}` `${APPDATA}` `${LOCALAPPDATA}`
`${env.任意环境变量}` `${cfg.配置项}` `${repo.raw}`

### when 表达式

支持比较（`==` `!=` `>` `>=` `<` `<=`）、逻辑（`&&` `||` `!`）、括号，以及这些只读函数：

| 函数 | 说明 |
|---|---|
| `file.exists(p)` / `dir.exists(p)` / `file.size(p)` | 文件系统 |
| `reg.exists(hive, key[, name])` / `reg.read(hive, key, name)` | 注册表 |
| `proc.running(name)` / `svc.running(name)` | 进程与服务 |
| `is.admin()` | 是否管理员 |
| `env(name)` / `cfg(path)` | 环境变量、本协议配置 |

字符串参数里的 `${VAR}` 会自动展开。函数名写错在加载期就被拒绝。

### fs.delete 的安全边界

只允许删除 `${TOOLBOX}` `${DATA}` `${CACHE}` `${DOWNLOADS}` `${ASSETS}` 桌面 `PUBLIC_DESKTOP` `${TEMP}` 之下的路径，盘符根目录一律拒绝。确需删除其他位置，要显式写 `"unsafe": true`。

这样即使 `actions.json` 是从仓库拉下来的，也不会出现一句 `fs.delete` 把系统目录删掉。

### 参考实现

[`modules/starter-kit/`](starter-kit/) —— 6 个动作，换壁纸 + 建桌面快捷方式 + 环境快照，零 C# 代码。

## 从零新建一个协议（v0.5.1 起）

```powershell
# 声明式：只有 JSON，不用编译，重启工具箱即生效
.\tools\new-protocol.ps1 -Id my-bundle -Name "我的合集" -Kind declarative

# 原生：生成 csproj + 协议类，可选 WPF 视图，加 -Build 直接编译
.\tools\new-protocol.ps1 -Id my-tool -Name "我的工具" -Kind native -WithView -Build
```

目录约定（与内置模块一致）：

| 类型 | 源码 | 产物 |
|---|---|---|
| declarative | `modules\<id>\` | 同左 |
| native | `src\Aether.Protocols.<Pascal>\` | dll 输出到 `modules\<id>\` |

原生模块项目只需要一行引用：

```xml
<Import Project="..\..\src\Aether.Sdk\Aether.Sdk.props" />
```

这一行带来 `Aether.Core` / `Aether.Capabilities` / `Aether.Foundation` 全部依赖，
并自动剔除宿主已有 dll（模块目录里不会长出 `Aether.Core.dll` 这类重复副本）。

`Aether.Sdk` 还提供两个真会用到的东西：

```csharp
// 1) 链式构造动作，省掉每次 6 行对象初始化
Plan.Make("shell.wallpaper", "wp", "my-tool")
    .Desc("更换壁纸").Arg("path", p).Risky().Build();

// 2) 指令名自查：把"打错字"变成加载期错误
var unknown = Plan.UnknownActions(plan);
if (unknown.Count > 0)
    return ValidateResult.Reject("使用了未知指令：" + string.Join("、", unknown));
```

`SdkInfo.ActionTypes` 是从真实的 `ActionRegistry` 读的，不是抄文档，不会漂移。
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
| `ctx.Archive` | `ExtractZip/ListEntries/CreateZip`（v0.5.0 接入） |
| `ctx.Crypto` | `Sha256File/VerifyFile/Sha256String`（v0.5.0 接入） |
| `ctx.Mirror` | `ResolveCandidates/ToJsDelivr/ToCodeloadZip`（v0.5.0 接入） |
| `ctx.Image` | `Convert/TryGetSize/LoadUnlocked`，PNG/JPG/BMP 互转（v0.5.0 新增） |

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

| 协议 | id | 类型 | 版本 | 状态 |
|---|---|---|---|---|
| 桌面美化 | `desktop-beautify` | native | 0.4.0 | ✅ 带自绘界面，素材仓库 + 缩略图 + 原子写盘 |
| 一键优化 | `one-click-optimize` | native | 0.6.0 | ✅ 五步，360 四层压制（压制+共存）已实测 |
| 开箱配置 | `starter-kit` | **declarative** | 0.2.0 | ✅ 纯 JSON 六步，声明式轨道参考实现；permissions 留空由动作自动推导 |
| 诊断中心 | `diagnostics` | native | 0.1.0 | 🔧 骨架可用（5 步流水线），无独立视图，W8 补完整版 |
| 下载中心 | `download-center` | native | — | ⏳ W9，v0.7 起做（原「资源下载」升级而来） |

前四个是**内置协议**，和本体同仓库、同版本节奏发布。下载中心是内置的分发基础设施——
通道本身不能是扩展，否则就成了「先装扩展才能装扩展」。

**以后新加的扩展协议一律走独立仓库**，见下节。

现成参考实现看 `src/Aether.Protocols.Beautify/`：
壁纸网格、逐 `.lnk` 换图标、断网三级降级、协议视图宿主、缩略图缓存全在里面。

想扩什么、现在扩不了什么、按什么顺序补，见
[docs/09-扩展能力总览与扩展方案.md](../docs/09-扩展能力总览与扩展方案.md)。

## 独立仓库的协议（v0.7 起）

本体只做基础功能。**新加的扩展协议不在主仓库里建**，走独立仓库 `swt-mod-<id>`，
由下载中心安装到 `modules/<id>/`。已内置的四个协议不追溯迁移。

完整约定见 [docs/12 §8.5](../docs/12-总方案-W系列路线图.md)，这里只列实际会踩的坑。

### SDK 怎么拿

上面那句 `<Import Project="..\..\src\Aether.Sdk\Aether.Sdk.props" />` 是**相对路径**，
只在主仓库里有效。独立仓库没有 `src/Aether.Sdk/` 这个目录，照抄必然报找不到文件。

三条路，按推荐顺序：

1. **NuGet 包**（W9f 要产出）：`<PackageReference Include="Aether.Sdk" Version="0.5.0" />`
2. **把 `Aether.Sdk.props` 复制进协议仓库**，改成绝对/环境变量路径
3. **手写 ProjectReference** 指向本地解压的 SDK，仅用于开发调试

在 W9f 产出 NuGet 包之前，新建独立仓库用第 2 条。

### 仓库结构

```
swt-mod-<id>/
├─ src/<Id>/<Id>.csproj      TargetFramework=net6.0（带视图才用 net6.0-windows + UseWPF）
├─ src/<Id>/protocol.json
├─ .github/workflows/build.yml
└─ README.md
```

### 两条硬约束

**不得引用 `Aether.Shell`。** 那是 WPF 宿主，引用它就把协议焊死在一个具体实现上。
要主题 token 就用 `pack://application:,,,/SWToolbox;component/Themes/...` 的 pack URI，
运行时由宿主解析，编译期不产生依赖。

**`ProjectReference` 必须带 `Private="false"`。** 否则宿主已有的 `Aether.*.dll` 会被打进
协议包，装上去就是两份同名程序集，加载时随机命中其中一个。`Aether.Sdk.props` 里的
`AetherSdk_StripHostAssemblies` target 已经统一剔除了一遍，独立仓库如果不用 props
就得自己写这个 target。

### 发版与索引

```
tag    v<version>
产物   mod-<id>-<version>.zip   （内含 protocol.json + dll，顶层不带目录）
索引   主仓库 updates.json 的 protocols[] 指向各仓库的 Release URL
```

版本兼容靠 `protocol.json` 的 `update.minShell` 与 `update.actionSet` 声明，
**不靠程序集绑定版本号**。
