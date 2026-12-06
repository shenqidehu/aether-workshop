# 迁移交接（HANDOFF）

> **给新会话的 agent**：本文件是新会话接手本项目的唯一入口。你没有上一轮对话的上下文，
> 读这一份 + [docs/11](docs/11-新需求方案-v0.6.md) 就能全速开工，不必再问用户"项目是什么"。
>
> 最后更新：2026-12-06 · 上一轮会话在 P1 完成后、R1–R6 开工前迁移。

---

## 0. 三十秒了解

**银狼 · 以太工坊**（Silver Wolf · Aether Workshop，短名 `SWT`）是一个
**Windows 7 SP1 x64 桌面工具箱**，为「每次开机被还原（冰点类）」的机房环境设计。

核心形态：**免安装、双击启动、3 秒完成、幂等重放**。

```
用户开机 → 双击 SWToolbox.exe → 点「执行」→ 上一轮的所有个性化重新落地 → 结束
```

因为它跑在还原环境里，所以架构只有一条铁律：
**只记录「意图」不记录「结果」**。C 盘每次被抹，配置和素材放 D 盘，重启后重放一遍。

| 项 | 值 |
|---|---|
| 工作目录 | `D:\deepseekproject\P1` |
| 分支 | `main` |
| 技术栈 | **.NET 6.0.36 self-contained + WPF**（.NET 7+ 从未支持 Win7，.NET 8+ 要 Win10 1607+） |
| 目标框架 | `net6.0-windows`，RID `win-x64` |
| 目标机 | 希沃交互一体机 / Win7 SP1 / i3-i5 4-6 代 / Intel HD 4400-4600 / **4 GB RAM** / 128 GB SSD / **1920×1080** / 红外触摸 |
| 当前版本 | Shell `0.6.0`（已发 tag `v0.6.0`）；4 个内置协议：美化 `0.4.0` / 优化 `0.6.0` / 诊断 `0.1.0` / starter-kit `0.2.0` |

---

## 1. 环境与构建

**开发机**：Win11 build 26300，i5-13500H，15.7 GB RAM，VMware Workstation 17，无 Visual Studio。
绿色版 SDK 在 `D:\dotnet-sdk6`（6.0.428）。

```powershell
# 构建整个解决方案（v0.6 起有 sln，9 个项目：src 8 个 + tools 1 个）
$env:DOTNET_ROOT="D:\dotnet-sdk6"
& "D:\dotnet-sdk6\dotnet.exe" build AetherWorkshop.sln -c Debug

# 自测（注意运行目录是 net6.0-windows，不是 net6.0）
cd tools\Aether.SelfTest\bin\Debug\net6.0-windows
.\Aether.SelfTest.exe

# 发布
.\tools\publish.ps1 -Output publish/win-x64 -Zip
```

**自测输出目录**：真正的输出在 `net6.0-windows`。
`net6.0\`（不带 `-windows`）是早期 TargetFramework 变更留下的空壳，已在 v0.6 清理时删掉。
**如果它又出现了，说明某个项目的 `TargetFramework` 被改错了** —— 这不是残留，是新问题。

**Win7 虚拟机**（只用于版本最终测试，见 §5.3）：
```
D:\vm\win7-dev\vm\win7-dev.vmx   2 vCPU（⚠️ ≥4 会 BSOD 0x5D）  3 GB RAM
账号 aaa / 123456   机器名 WIN7DEV
```
**往 VM 里送文件只有一条路走得通**：

```powershell
# 主机：起一个 HTTP 服务（绑 0.0.0.0，VM 走 NAT 网段访问）
cd publish ; python -m http.server 8000 --bind 0.0.0.0
# 客户机：certutil 拉（写到 C:\Users\aaa\ 下，写 D:\ 根会 Access denied）
certutil -urlcache -split -f http://192.168.200.1:8000/aether-workshop-v0.6.0-win7-x64.zip C:\Users\aaa\swt.zip
```

以下两条**实测走不通，别再试**：
- `copyFileFromHostToGuest` —— 报「您没有对此文件的访问权限」，GUI 与 nogui 模式都一样
- 共享文件夹 —— 报 `The specified path is invalid`，即使 `.vmx` 里设了
  `isolation.tools.hgfs.disable = "FALSE"` 且 `vmhgfs` 服务 RUNNING 也不行

`vmrun start` 前台会挂住，必须 `Start-Process -PassThru`；`runProgramInGuest` 不可用。
VNC 注入命令时**不要带引号**，VNC 通道会吞掉 `"`。

---

## 2. 架构（只写接手必需的）

```
Aether.Foundation     net6.0         AppPaths / PathResolver / Json / Env / Result / Elevation
Aether.Capabilities   net6.0         12 个能力服务（见 §2.2）
Aether.Core           net6.0         IProtocol / ProtocolManager / ExecutionEngine / ActionRegistry
Aether.Sdk            net6.0         第三方模块开发包（Plan builder + 指令名自查）
Aether.Shell          net6.0-windows 宿主：SWToolbox.exe，MVVM，动态加载模块
Aether.Protocols.*    net6.0-windows 4 个内置协议（美化 / 优化 / 诊断 / 开箱配置）
```

依赖方向：**`Foundation ← Capabilities ← Core ← Shell`**。
Foundation / Capabilities / Core / Sdk **不得引用 WPF**。

### 2.1 双轨模块

| 轨道 | 形态 | 加载方式 |
|---|---|---|
| `native` | C# 类库实现 `IProtocol`，产出 `modules/<id>/*.dll` | `Assembly.LoadFrom` + 反射找 `IProtocol` |
| `declarative` | 只有 `protocol.json` + `actions.json` | 由 `DeclarativeProtocol` 解释执行，**无 dll** |

声明式轨道有 **27 条内置指令**（`ActionRegistry.CreateDefault()`），配 `ExprEval` 条件表达式
与 `PathExpander` 路径占位符（`${DATA}` `${CACHE}` `${DOWNLOADS}` 等）。

### 2.2 十二个能力服务

`ArchiveService` `LocalAssetService` `CryptoService` `HttpService` + `MirrorService`（镜像降级）
`IconService` `ImageService` `ProcessService` `RegistryService`（写前自动快照）
`ShellService`（快捷方式 / 关联 / NotifyChanged）`UpdateService`（更新器）`WallpaperService`

> 没有 `DiagService`。诊断能力由 `Aether.Protocols.Diagnostics` 协议自己实现，不在能力层。

### 2.3 权限系统（v0.5.1 起，已完成）

12 个权限词 + `*`，三道闸门：

1. **指令级**：`ActionRegistry.InvokeAsync` 执行前查 `Permissions.RequiredFor(type)`
2. **参数级**：`FileActions.CheckOutOfRoots`（越界删要 `fs.write.system`）、
   `RegistryActions.CheckHiveWrite`（写 HKLM 要 `registry.write.hklm`）
3. **体检级**：`DeclarativeProtocol.ValidateAsync` 第 5 条，执行前就说清哪一步会被拒

声明式模块的权限**从动作推导**，不是作者自述：`实际集 = 推导集 ∩ 声明集`。

语义细节：未注册的协议 id → 放行（模块必须经 `ProtocolManager` 才可达）；
权限词拼错 → `LoadError`；声明式没写 `permissions` → 用推导集 + Warn。

### 2.4 关键路径

| 路径 | 含义 |
|---|---|
| `AppPaths.Root` | `AppContext.BaseDirectory` |
| `AppPaths.Data` | `D:\Tools\SWT\data\`（**永不进 %LOCALAPPDATA%**，C 盘会被还原） |
| `AppPaths.Modules` | `<Root>\modules\` |
| `AppPaths.Config` | `data\config\` |
| `AppPaths.Backup` | `data\backup\`（注册表快照、壁纸原图基准） |
| `AppPaths.Assets` | `data\assets\`（运行时下载的素材落这里） |
| `AppPaths.Wallpapers` / `Icons` | `data\assets\wallpapers\` / `data\assets\icons\` |
| `AppPaths.ThemeDir` | `<Root>\assets\theme\`（**注意：这个在 Root 下，不在 data 下**） |

---

## 3. 已完成（P0 + P1，commit `dc5e290`，已随 v0.5.1 推送）

### 3.1 P0：声明式轨道

| 交付 | 文件 |
|---|---|
| 27 条指令注册表 | `src/Aether.Core/Execution/ActionRegistry.cs` |
| 9 组指令实现 | `src/Aether.Core/Execution/Actions/*.cs` |
| 条件表达式求值 | `src/Aether.Core/Execution/ExprEval.cs`（468 行） |
| 路径占位符展开 | `src/Aether.Core/Execution/PathExpander.cs`（243 行） |
| 声明式协议执行体 | `src/Aether.Core/Protocols/DeclarativeProtocol.cs` |
| 计划构造器 | `src/Aether.Core/Protocols/ActionPlan.cs` |
| 首个声明式示例 | `modules/starter-kit/`（6 个动作） |
| PNG→多尺寸 ICO | `src/Aether.Capabilities/Image/ImageService.cs` |

### 3.2 P1：权限闸门 + SDK + 模板

| 交付 | 文件 |
|---|---|
| 权限词表与推导 | `src/Aether.Core/Execution/Permissions.cs`（268 行） |
| 协议 SDK | `src/Aether.Sdk/`（`Aether.Sdk.props` + `SdkInfo` + `ActionPlanBuilder`） |
| 新建协议脚手架 | `tools/new-protocol.ps1`（445 行，带 BOM） |
| 壁纸备份/还原 | `src/Aether.Capabilities/Wallpaper/WallpaperService.cs`（`BackupOriginal` / `Restore` / `IsCurrentBroken`） |
| `requires` 预检 | `ProtocolManager.EvaluateRequires()` → `Usable` / `UnavailableReason` |
| 不可用态 UI | 导航置灰 + `⊙ 原因` + 「当前环境不满足运行条件」卡片 |

### 3.3 验证证据（P0+P1 收尾时实测，可复现）

```
构建        Shell / Sdk / SelfTest 均 0 警告 0 错误
自测        直接测试 8/0 · 模块 4/0 · 美化 5/0 · 优化 4/0 · 声明式 14/0 → 全部通过
            （v0.6.0 已增至 10/4/5/4/20 = 43 项，见 §5.2）
关键断言    ✔ Registry 27 条指令全部注册
            ✔ PermMap 27 条指令全部有权限映射 · 12 个权限词
            ✔ PermDeny 缺 fs.write.data 时被拒；授予后放行
            ✔ Requires minOs 99.0 → 置灰
            ✔ Sdk SDK 0.5.0 · 指令集 1.1.0 · 1 个错误名被查出
            ✔ WallpaperBak 备份 1 次 · 幂等 · 目标 1753847479581.jpg · 样式 10
UI 实测     桌面美化「作用范围：写入工具箱数据目录、访问网络、创建或修改桌面快捷方式、更换桌面壁纸」
            开箱配置（manifest 未写 permissions）自动推出 4 项 ← 推导链路通
            越权模块 → 校验未通过：动作超出已授予权限，执行时会被拒：net.http（访问网络）
```

### 3.4 上一轮修掉的真实事故

`WallpaperService.Apply()` 原本不记录原壁纸，`Clear()` 只回纯色 → 设错一次就**没有任何回退路径**。
上一轮把桌面指到了 `bin\...\data\cache\wp-01.jpg`，清理 data 目录后注册表成死链，桌面黑屏。
已从 `HKCU\...\Explorer\Wallpapers\BackgroundHistoryPath1` 找到原图并还原，
并补了 `BackupOriginal` / `Restore` / `IsCurrentBroken` 与第 27 条指令 `shell.wallpaper.restore`。

**教训**：任何「改系统状态」的能力必须有配套的备份与还原，否则一次误操作就不可逆。

---

## 4. 待办（W 系列）

**唯一主线是 [docs/12-总方案-W系列路线图.md](docs/12-总方案-W系列路线图.md)。**
旧的 M1–M8 / P0–P4 / R1–R6 三套编号已合并为 W 编号，映射表在 docs/12 §6。
详设分散在 docs/10（UI）、docs/11（R 系列）、docs/09（扩展），docs/12 是索引与排期。

```
v0.5.1  ✅ 已完成  扩展轨道（P0+P1，commit dc5e290）
v0.6.0  ✅ 已发布  地基重构（W1–W7，tag v0.6.0）
v0.7.0            协议补齐（W8 诊断中心 / W9 下载中心 + W13a 启动进程能力）
v0.8.0            系统补齐（W9c 系统更新与驱动 / W9e 依赖解析）
v1.0.0            生态与发布（W10 市场 / W11 编排 / W12 打磨）
v1.1.0            智能层（W13 AI 助手协议，接 win7-agent）
```

> **v1.1.0 是另一条产品线接进来，不是第五个功能协议。** 详见 docs/12 §5。
> 前置缺口：`ProcessService` 十个公开方法全是「查」和「杀」，**没有启动进程的能力**，
> 权限词也只有 `process.kill`。W13a 要先补能力方法 + 权限词，否则 AI 助手连子进程都拉不起来。

> **仓库边界（v0.7 起生效，见 docs/12 §8.5）**：本体只做基础功能。
> 以后新加的扩展协议一律独立仓库 `swt-mod-<id>`，通过下载中心安装，不往主仓库里塞。
> 已内置的美化 / 优化 / 诊断**不追溯迁移**——它们和本体同版本发布、共享测试套件。
> **下载中心本身是本体**：通道不能是扩展，否则成了「先装扩展才能装扩展」。
> 扩展协议引用 `Aether.Sdk` 即可，不得引用 `Aether.Shell`，`ProjectReference` 必须带 `Private="false"`。

### v0.6.0 七个工作包

| W | 名称 | 一句话 | 旧编号 | 独占文件 |
|---|---|---|---|---|
| **W1** | 项目结构整理 | 建 sln（**现在没有**）+ `Directory.Build.props` + 素材归并 `assets/` + docs 归档 | R4 | 仓库根、`*.sln`、`.editorconfig`、`.gitignore`、`docs/archive/` |
| **W2** | UI 重置与动效 | `docs/10` B1–B5 + `Themes/{Tokens,Controls,Effects.*}.xaml` + `RenderInfo` 接线 + 字形安全 | R2 | `Shell/Themes/**`、`MainWindow.xaml(.cs)`、`App.xaml(.cs)`、三协议 `Views/*.xaml` |
| **W3** | 配置系统 | `config.schema` 校验 + 按 schema 自动生成配置界面 | P2-a | `Core/Config/**`、`DeclarativeProtocol.cs` |
| **W4** | 优化协议重置 | 360 从「杀进程」改「压制+共存」四层；顺序 A→B→浏览器→视频→C；失败报 `Skip` | R1（重做 M4） | `Protocols.Optimize/**`、`Capabilities/Process/**`、`tools/probe-360.ps1`、`docs/06` |
| **W5** | 本地素材与图标提取 | `LocalAssetService` + `IconService.ExtractFromFile` 四级回退提原生尺寸帧 | R3 | `Capabilities/Asset/**`、`Capabilities/Icon/**`、`Capabilities/Image/**` |
| **W6** | 协议包与更新器 | `protocol.json` 加 `update` 段 + `ModuleInstaller` 延迟替换 + 本体自更新 | R6 + R5 | `Core/Modules/**`、`Capabilities/Update/**`、`ProtocolManifest.cs`、`updates.json` |
| **W7** | 权限收口 | native 私有动作纳入管辖 + 权限可撤销 + 指令表自动生成 | docs/09 §9.5 | `Core/Execution/**`、`tools/` |

### 派发顺序

```
S1  三线并行（无依赖）
    A5  W1 项目整理
    A3  W2a 三件套（Tokens + Controls + Effects，约 30 min）
    A4  W6a UpdateSpec + ModuleInstaller 骨架
    → W2a 完成后广播：此后 XAML 全归 A3，A1/A2 只改 .cs

S2  三线并行（依赖 W2a）
    A1  W4 优化重置
    A2  W5 本地素材 + exe 图标
    A4  W6b UpdateService + PackageInstaller + update.cmd

S3  收口
    A3  W2b 全量视觉 + 动效挂载
    A3  W3 配置系统（复用 W2 控件）
    A1  W7 权限收口（必须等 W4 落定，两者都改 ProcessService）

S4  集成验证（本机）
S5  Win7 VM + 360 最终测试 → tag v0.6.0 → 推送（用户确认后）
```

**W7 必须在 W4 之后**：两者都改 `ProcessService`，并行会冲突。

---

## 5. 硬约束（违反即返工）

### 5.1 三条构建禁令（实测踩出来的）

| ❌ 禁止 | 原因 |
|---|---|
| `InvariantGlobalization=true` | WPF 字体缓存会崩 |
| `PublishTrimmed` | WPF 官方禁用，NETSDK1168 |
| `PublishSingleFile` | 解压到 `%TEMP%`，还原环境每次重解压 |

### 5.2 编码与平台

- `.ps1` / `.csproj` / `.props` **必须 UTF-8 BOM**（Win7 的 PowerShell 5.1 会把无 BOM 的中文读成乱码）
- 新增 `.cs` 保持**无 BOM**（与现有基线一致）
- `global.json` 钉 SDK `6.0.100` / `rollForward: latestFeature`
- 发布包**绝不能含 `data/`**（运行态数据不随包分发），CI 有断言

### 5.3 测试分层（用户 2026-12-06 新规定）

| 阶段 | 环境 | 内容 |
|---|---|---|
| **初级测试**（每次改动） | **本机 Win11 26300** | `dotnet build` 0/0 · `Aether.SelfTest` 全绿 · UI Automation 驱动关键路径 |
| **集成测试**（S4） | 本机 | 四个协议各跑一次重放 · 主题漂移检查 · 触控尺寸检查 |
| **版本最终测试**（S5） | **Win7 SP1 VM** | 启动 → 四协议 → 美化重放 → 优化重放 → **装 360 验证 W4 四层结构** |

**不要再每改一行就起 VM。** 本机能验的都在本机验；VM 只做最终一关。

### 5.4 设计令牌

```
以太紫 #A855F7   以太青 #22D3EE   警示粉 #F472B6   成功绿 #34D399
底色 #0A0A10     卡片 #14141F
```
W2 之后这些必须全部走 `Themes/Colors.xaml` 的 key，XAML 里**不得出现 `#RRGGBB` 字面量**。
（`Colors.xaml` 管颜色，`Tokens.xaml` 管尺寸 / 字号 / 间距 / 圆角，两个文件职责不重叠。）

### 5.5 已拒绝的设计（不要再提）

| 想法 | 为什么不做 |
|---|---|
| 给每个能力方法加权限断言 | 能力方法不知道 `protocolId`，签名侵入太大。指令层 + 两个参数级闸门已覆盖声明式全部动作 |
| 权限不足就拒绝加载模块 | 用户连原因都看不到。改为削权限 + Warn + `Validate` 里报 |
| 「先告警不拦截」过渡期 | 内置 manifest 补齐后自测全绿，没有过渡必要 |
| `Aether.Sdk` 做类型再导出 | Roslyn `global using` 不传播到引用者，做不到 |
| 真热重载协议 | .NET 无法卸载程序集。只做「延迟替换 + 提示重启」 |

---

## 6. 模型与子 Agent

**当前可用路由**（v0.6.0 迁移后实测）：

```
list_subagent_models()          → w（WorkBuddy 网关）· workg（guo）
list_subagent_models("workg")   → workg/deepseek-v4.1-flash · workg/minimax-m4
```

**MiniMax M4 已可用。** provider id 是 **`workg`**，不是 `guo` ——
`guo` 只是 provider 的显示名，传进 `provider=` 参数会报 `not allowed for this Session`。

分工：美术 / 视觉类任务派 `workg/minimax-m4`；代码与文档任务走 `workg/deepseek-v4.1-flash`。

**美术 agent 的任务书只发硬性要求，不发设计内容**（用户明确要求）。硬性要求原文见
[docs/11 §8.3](docs/11-新需求方案-v0.6.md)。不给配色、布局、风格、圆角策略、任何「应该看起来像 X」的描述。

---

## 7. 接手后的第一步检查（约 3 分钟）

1. **确认版本与提交状态**
   ```powershell
   git log --oneline -3      # 最新应是 v0.6.0 之后的提交
   git status --short        # 应只有 win7-agent/ 未跟踪（用户自己的目录，别动）
   ```

2. **本机基线复验**
   ```powershell
   $env:DOTNET_ROOT="D:\dotnet-sdk6"
   & "D:\dotnet-sdk6\dotnet.exe" build AetherWorkshop.sln -c Debug
   cd tools\Aether.SelfTest\bin\Debug\net6.0-windows; .\Aether.SelfTest.exe
   ```
   期望：**0 警告 0 错误**；自测 **43 项全绿**（10 直接 + 4 模块 + 5 美化 + 4 优化 + 20 声明式）。

3. **看主线**：`docs/12` 是唯一路线图。当前状态是 **v0.6.0 已发布、v0.7.0 未开工**。

4. **不要做的事**：
   - 不要重新读一遍全部源码再问用户「要做什么」
   - 不要动 `modules/` 下的 dll（构建产物，改了没用）
   - 不要用 `repo_publish`（会把 `origin` 改写成 atomgit）

---

## 8. 已知陷阱清单（都是真踩过的）

| 陷阱 | 症状 | 解法 |
|---|---|---|
| Windows 路径进 JSON | `\t` 被解释成 TAB，路径静默变 `<TAB>mp-decl` | JSON 里双写 `\\`；`ExprEval` 的转义只认 `\'` `\"` `\\` |
| 模块目录长出宿主 dll | `Aether.Core.dll` 等 4 个被复制进 `modules/<id>/` | `ProjectReference Private="false"` 只管一层，必须加 `AetherSdk_StripHostAssemblies` target |
| 跑错自测目录 | 只跑部分测试，声明式整套静默消失 | 用 `net6.0-windows` 目录。`net6.0`（不带 -windows）是早期空壳，v0.6 清理时已删——**再出现就是某个项目的 TargetFramework 被改错了** |
| 测试断言写错 | 比代码错更危险，会把正确代码判成错 | 上一轮 3 个断言写错：备份未考虑已存在、`minOs:"10.0"` 在 Win11 能过、把权限名当指令名 |
| `AutomationProperties.Name` 放 DataTemplate 里 | 不生效，可访问名是 `Aether.Shell.ViewModels.NavItemViewModel` | 移到 `ItemContainerStyle` 的 Setter |
| `repo_publish` 到 AtomGit | 会把 `origin` 改写成 atomgit | `git remote set-url origin https://github.com/shenqidehu/aether-workshop.git` |
| Win7 VM 给 4 vCPU | BSOD `0x5D` | 最多 2 vCPU |
| 中文注释进 `.ps1` | Win7 PowerShell 5.1 读成乱码 | UTF-8 BOM |

---

## 9. 协作纪律（上一轮用户明确要求过）

- 每个阶段做完**暂停汇报**，不要一路冲到底
- **全部完成并检验后才推送**；中途只提交不 push（或都不做，等确认）
- 交付物先行，说明在后；不问「要不要我继续」，直接给下一步
- thinking 必须携带新信息（事实 / 推理 / 动作+原因 / 风险），不许出现纯确认词
- 用户偏好：直接执行 > 反问；具体可复制的命令 > 泛泛描述；表格 > 段落
