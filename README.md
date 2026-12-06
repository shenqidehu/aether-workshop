# 银狼 · 以太工坊

> **Silver Wolf · Aether Workshop**
> 在每次重启都会被还原的机器上，一次点击、三秒之内，把桌面、图标、默认程序、文件关联全部重建到你喜欢的样子 —— 并告诉你为什么失败。

![主界面](docs/m1-executed.png)

<p>
  <img alt="platform" src="https://img.shields.io/badge/platform-Windows%207%20SP1%2B-0078D6?style=flat-square">
  <img alt="runtime" src="https://img.shields.io/badge/.NET-6.0.36%20self--contained-512BD4?style=flat-square">
  <img alt="ui" src="https://img.shields.io/badge/UI-WPF-A855F7?style=flat-square">
  <img alt="size" src="https://img.shields.io/badge/size-64.89%20MB-22D3EE?style=flat-square">
  <img alt="startup" src="https://img.shields.io/badge/startup-~1%20s-34D399?style=flat-square">
  <img alt="version" src="https://img.shields.io/badge/version-v0.6.0-A855F7?style=flat-square">
  <img alt="license" src="https://img.shields.io/badge/license-MIT-34D399?style=flat-square">
</p>
<p>
  <a href="https://github.com/shenqidehu/aether-workshop/actions/workflows/build-release.yml"><img alt="build" src="https://github.com/shenqidehu/aether-workshop/actions/workflows/build-release.yml/badge.svg"></a>
  <a href="https://github.com/shenqidehu/aether-workshop/releases/latest"><img alt="release" src="https://img.shields.io/github/v/release/shenqidehu/aether-workshop?style=flat-square&color=A855F7"></a>
</p>
<p>
  <a href="https://github.com/shenqidehu/aether-workshop"><img alt="GitHub" src="https://img.shields.io/badge/GitHub-shenqidehu%2Faether--workshop-181717?style=flat-square&logo=github&logoColor=white"></a>
  <a href="https://atomgit.com/shenqidehu/aether-workshop"><img alt="AtomGit" src="https://img.shields.io/badge/AtomGit-shenqidehu%2Faether--workshop-6D28D9?style=flat-square"></a>
</p>

> **主仓** [GitHub](https://github.com/shenqidehu/aether-workshop) · **镜像** [AtomGit](https://atomgit.com/shenqidehu/aether-workshop) · **下载** [Releases](https://github.com/shenqidehu/aether-workshop/releases/latest)

---

## 为什么做这个

学校教室、企业培训室的机器常常装着**冰点还原**一类的还原软件：C 盘每次重启都回到出厂状态。

这意味着：

- 换的壁纸，重启没了
- 改的默认浏览器，重启没了
- 换的桌面图标，重启没了
- 装好的 .NET Framework，重启也没了

普通工具的做法是"设置一次，永久生效"——在这个环境里**物理上不存在**。

所以这个项目的定位不是「配置持久化工具」，而是 **「幂等重放器」**：

```
配置存 D 盘（不被还原）
      ↓
开机 → 双击 → 3 秒 → 点「全部重建」
      ↓
桌面、图标、默认程序、文件关联 全部回到你想要的样子
```

## 核心设计

### 1. 运行时跟着程序走

不依赖系统装的 .NET Framework（那东西在 C 盘，会被还原）。

用 **.NET 6 self-contained** 发布，把整个运行时（140 MB）打进程序目录，一起放在 **D 盘**。系统盘还原抹掉的是 C 盘的东西，D 盘原封不动 —— 运行时也就永远在。

> 已在 **Windows 7 SP1 Professional x64** 实测通过：进程正常启动、窗口正常渲染、无缺 DLL、无 `0x80070057`。详见 [PoC 验证结论](docs/04-PoC验证结论.md)。

### 2. 一切功能必须幂等

执行 1 次和执行 100 次结果完全一致，不产生累积副作用。

### 3. 状态可视化

每个子项显示 `●已应用 / ◐部分 / ○未应用`。重建时只动未应用的，进一步省时间。

### 4. 失败必须可解释

不只报错，要给「为什么」和「下一步怎么做」。诊断中心会记录完整时间线，一键导出报告包。

## 功能规划

以「协议」为单位的插件化架构。v0.6.0 内置四个：

| 协议 | 版本 | 做什么 | 状态 |
|---|---|---|---|
| **桌面美化** | 0.4.0 | 从素材仓库拉壁纸与图标，一键换壁纸；对桌面上每个 `.lnk` 单独换图标 | ✅ 可用 |
| **一键优化** | 0.6.0 | 退出 360 全家桶；默认浏览器改为带自定义 profile 的 Firefox；视频文件默认用 VLC 打开 | ✅ 可用 |
| **诊断中心** | 0.1.0 | 环境体检、三层日志、崩溃捕获、一键生成诊断报告包 | ✅ 可用 |
| **starter-kit** | 0.2.0 | 声明式协议示例（`protocol.json` + `actions.json`，不写 C#） | ✅ 示例 |
| **下载中心** | — | 统一获取通道：扩展协议 + 运行时依赖 + 系统更新 + 驱动 + 素材 + 自定义下载，Firefox 双向整合 | 🔭 v0.7.0 规划 |
| **AI 助手** | — | 接 `win7-agent`（**外部项目**，Win7 上的单文件 Python AI Agent），自然语言诊断与运维 | 🔭 v1.1.0 规划 |

「下载中心」（含原「资源下载」与「Firefox 联动」）已提升为完整协议，排在 v0.7.0，见 [路线图](#路线图)。

### 桌面美化怎么用

```
打开「桌面美化」 → 挑壁纸 / 挑图标 → 点「应用」
        ↓
配置写进 D:\Tools\SWT\data\config\desktop-beautify.json
        ↓
重启被还原后 → 点工具箱右下角「执行」→ 3 秒恢复
```

壁纸与图标来自本仓库的 [`assets/`](assets/) 目录（`assets/wallpapers/` + `assets/icons/`），
由 [`tools/make-assets.ps1`](tools/make-assets.ps1) 与 [`tools/make-brand-assets.py`](tools/make-brand-assets.py) 程序化生成，随时可以替换成自己的素材。
断网时自动降级到本地已下载的素材，不会卡住。

> 根级 `wallpapers/` 与 `icons/` 是 **v0.4.2 及更早版本的兼容副本**（旧版 `repo.json` 默认写死这两个目录名，没有回退链）。新版本一律读 `assets/`，这两份不要删。

<p align="center">
  <img src="docs/m3-beautify.png" width="49%" alt="壁纸页（Windows 11）">
  <img src="docs/vm-m3-win7.png" width="49%" alt="Win7 SP1 实测">
</p>

> 左：开发机上的壁纸网格；右：**Win7 SP1 x64 虚拟机实测**，壁纸已应用、协议执行 37 ms。

**实测数据**（Win7 VM）：首次拉取 12 张壁纸 + 8 个图标约 60 秒；
之后每次重启的幂等重放只需 **37 ms**。

## 技术栈

| 项 | 值 | 说明 |
|---|---|---|
| 运行时 | **.NET 6.0.36** self-contained | 最后一个官方支持 Win7 SP1 的版本 |
| UI | **WPF** | 大屏触控 + 矢量缩放 + 主题化 |
| 架构 | MVVM，五层分离 | View / ViewModel / Core / Capabilities / Foundation |
| 目标框架 | `net6.0-windows` | |
| RID | `win-x64` | |
| 发布体积 | **64.89 MB**（zip） | 解压后约 140 MB，含完整 .NET 运行时 |
| 启动 | **≥600 ms**（启动动画下限） | Win7 VM 实测 2.6 s（v0.4.2 数据） |

> ⚠️ **不能用 .NET 7+**。微软 2022-06-21 明确 "They will not be supported with .NET 7+"，.NET 7 从未支持 Win7。.NET 6 是唯一可选。

## 三条禁令

发布参数里**绝对不能**出现这三项，每一条都是实测踩出来的：

| 禁令 | 后果 |
|---|---|
| ❌ `InvariantGlobalization=true` | WPF 字体缓存抛 `CultureNotFoundException: en is an invalid culture identifier`，启动即崩 |
| ❌ `PublishTrimmed` | WPF 官方禁用，报 `NETSDK1168` |
| ❌ `PublishSingleFile` | 解压到 `%TEMP%\.net`，还原环境每次冷启动重解压 |

## 快速开始

需要 .NET 6 SDK。本机用的是绿色版，解压在 `D:\dotnet-sdk6`；CI 用 `actions/setup-dotnet` 装的 6.0.x。根目录 `global.json` 把 SDK 锁在 6.0.1xx+，防止误用更新的大版本编出 Win7 跑不了的产物。

```powershell
# Debug 构建
.\tools\build.ps1

# Release + self-contained（产出可直接拷到 Win7 的目录）
.\tools\publish.ps1

# 顺带打 zip + sha256（发版用，CI 走的就是这条）
.\tools\publish.ps1 -Output publish\win-x64 -Zip
```

脚本参数：

| 参数 | 作用 |
|---|---|
| `-Output` | 输出目录，默认 `publish\win-x64` |
| `-Rid` | 目标 RID，默认 `win-x64` |
| `-SdkRoot` | 指定 SDK 目录。不传时按 `DOTNET_ROOT` → `D:\dotnet-sdk6` → `PATH` 顺序探测 |
| `-Version` | 覆盖版本号（本地临时验证用；正式发版改 csproj） |
| `-Zip` | 产出 `publish\aether-workshop-v<版本>-win7-x64.zip` 与 `.sha256` |
| `-NoSmokeCheck` | 跳过关键文件检查 |

发布产物结构：

```
publish/win-x64/
├─ SWToolbox.exe            启动器
├─ Aether.Core.dll          应用层
├─ Aether.Foundation.dll    基础层
├─ SWToolbox.dll            主程序（AssemblyName 即 exe 名）
├─ hostfxr.dll              ┐
├─ hostpolicy.dll           │ .NET 6 运行时
├─ coreclr.dll              │ （约 60 个文件）
├─ PresentationFramework.dll│
├─ wpfgfx_cor3.dll          ┘
└─ modules/                 协议目录
```

整份目录拷到目标机的 `D:\Tools\SWT\` 即可运行，不需要装任何东西。

`-Zip` 产出的压缩包内部带一层 `aether-workshop-v<版本>-win7-x64/` 目录，解压即得一个可直接拷走的完整文件夹，不会散落一桌面。

## 自动发布（GitHub Actions）

编译和发版全部交给 CI，本地只负责验证。工作流：`.github/workflows/build-release.yml`。

### 触发规则

| 事件 | 行为 |
|---|---|
| push `main` | 编译 → 产物存档 30 天（**不发版**） |
| push tag `v*` | 校验版本一致性 → 编译 → 打 zip → 建 GitHub Release |
| pull_request → `main` | 编译（不发版） |
| 手动 dispatch | 编译；勾上 `release` 才发版 |

### 发版三步

```powershell
# 1. 改版本（唯一真源）
#    src/Aether.Shell/Aether.Shell.csproj → <Version>X.Y.Z</Version>
#    左下角 "构建 vX.Y.Z" 从程序集读取，不需要再动 XAML

# 2. 提交并推送
git add -A
git commit -m "release: vX.Y.Z —— ..."
git push origin main

# 3. 打 tag 触发发布
git tag vX.Y.Z
git push origin vX.Y.Z
```

tag 与 csproj 版本不一致时 CI 直接 fail 并说明差在哪，不会产出号不对的包。

> **`updates.json` 不用手改**。CI 打完包会用**实际产物**的 `sha256` / `size` 回填 `shell` 段并提交回 `main`（commit 带 `[skip ci]`）。本地 `publish.ps1 -Zip` 打的包与 CI 字节不同、哈希也不同，清单必须以 CI 回填的为准。

### 流水线做了什么

1. `windows-2022` + `actions/setup-dotnet` 装 .NET 6.0.x
2. 缓存 NuGet（含 self-contained 的 runtime pack，二次构建约省 2 分钟）
3. 读取版本并校验 tag 一致性（不一致直接 fail）
4. **全量构建校验**：`dotnet build AetherWorkshop.sln` 必须 0 警告 0 错误，并跑 `Aether.SelfTest`
5. `tools/publish.ps1 -Output publish/win-x64 -Zip` —— 与本地**同一份**脚本
6. 收集产物信息（文件名 / 大小 / SHA256 / 字节数）
7. **产物自检**：解压 zip 验目录结构与 `FileVersion`
8. `upload-artifact` 存档（保留 30 天）
9. tag 事件下 `gh release create --generate-notes`，资产名与校验值写进构建摘要
10. **回填 `updates.json`**：用实际产物的 `sha256` / `size` 改写 `shell` 段，提交回 `main`（带 `[skip ci]`，防循环触发）

### 为什么不在本地打包装箱

- self-contained + ReadyToRun 产物 zip 64.89 MB，不来回上传
- CI 环境干净，能回答"别人拿到源码能不能编出一样的东西"
- 三条禁令写在脚本里，CI 上没有人手滑加 `PublishTrimmed`

### AtomGit 侧

AtomGit 没有与 GitHub Actions 兼容的 CI，那边只做代码镜像；Actions 与 Release 徽章只对 GitHub 仓库生效。

## 目录结构

```
P1/
├─ .github/workflows/              CI：构建校验 + 自动发版 + 回填 updates.json
├─ global.json                     SDK 锁 6.0.x（防误用新版编出 Win7 跑不了的产物）
├─ Directory.Build.props           公共编译属性（LangVersion / 确定性构建 / 卫星语言）
├─ AetherWorkshop.sln              9 个项目（src 8 个 + tools 1 个）
├─ updates.json                    更新器清单（shell 段由 CI 回填）
├─ src/
│  ├─ Aether.Foundation/          基础层：路径变量、JSON、结果类型、环境、提权、ProtocolScope
│  ├─ Aether.Capabilities/        能力层：注册表 / 快捷方式 / 图标 / 壁纸 / 进程 / HTTP / 更新
│  ├─ Aether.Core/                应用层：协议管理、执行引擎、配置、日志、MVVM 基类
│  ├─ Aether.Sdk/                 协议开发 SDK（模块只依赖它 + Foundation/Capabilities）
│  ├─ Aether.Shell/               WPF 主程序
│  ├─ Aether.Protocols.Beautify/  桌面美化协议（含自绘 UI）
│  ├─ Aether.Protocols.Optimize/  一键优化协议
│  └─ Aether.Protocols.Diagnostics/  诊断中心协议
├─ modules/                       协议输出目录（运行时扫描这里；独立仓库的扩展协议也装到这里）
│  ├─ desktop-beautify/           ← src/Aether.Protocols.Beautify 构建产物
│  ├─ one-click-optimize/         ← src/Aether.Protocols.Optimize 构建产物
│  ├─ diagnostics/                ← 诊断协议；protocol.json 只此一份（无 src 侧真源）
│  └─ starter-kit/                声明式协议（protocol.json + actions.json，无 dll）
├─ assets/                        素材仓库（wallpapers/ + icons/，新版本读这里）
├─ wallpapers/  icons/            旧版本兼容副本（v0.4.2 及更早读这里，勿删）
├─ docs/                          设计文档（archive/ 为已作废的历史方案）
├─ tools/                         构建、发布、VM、环境检测、素材生成脚本
│  └─ Aether.SelfTest/            自测工具（进 sln，CI 会跑）
└─ poc/                           M0.5 可行性验证源码（已脱离 sln，仅存档）
```

> `bin/`、`obj/`、`publish/`、`build/`、`data/` 全部由 `.gitignore` 排除，随时可删可重建。

> **仓库边界（v0.7 起）**：本体只做基础功能。以后新加的扩展协议（如 AI 助手）走独立仓库
> `swt-mod-<id>`，由下载中心安装到 `modules/`，不往主仓库里塞。已内置的美化 / 优化 / 诊断
> 不追溯迁移——它们和本体同版本发布、共享测试套件。
> 下载中心本身是本体：通道不能是扩展，否则成了「先装扩展才能装扩展」。

**硬约束**：`Aether.Foundation` 与 `Aether.Core` **不引用 WPF**。这样降级到 WinForms 时只重写 View 层，其余全部复用。

## 加一个协议

不需要改主程序一行代码。支持两种形态：

- **native** —— C# DLL，实现 `Aether.Core.Protocols.IProtocol`
- **declarative** —— 只写 `protocol.json` + `actions.json`，由内置的 27 个 action 组合而成，不编译代码（见 `modules/starter-kit/`）

下面是 native 形态：

```
modules/my-protocol/
├─ protocol.json        清单
└─ MyProtocol.dll       实现 Aether.Core.Protocols.IProtocol
```

```jsonc
{
  "id": "my-protocol",
  "name": "我的协议",
  "type": "native",
  "entry": "MyProtocol.dll",
  "order": 100
}
```

生命周期：`Validate → Plan → Execute × N → Probe → 可选 Rollback`。

完整规范见 [modules/README.md](modules/README.md)；扩展能力的现状盘点、缺口清单和四阶段方案见 [docs/09-扩展能力总览与扩展方案.md](docs/09-扩展能力总览与扩展方案.md)。

## 文档

| 文档 | 说明 |
|---|---|
| **[docs/12-总方案-W系列路线图.md](docs/12-总方案-W系列路线图.md)** | 🔑 **唯一主线**：v0.6→v1.0 排期、依赖图、验收标准、实施记录 |
| **[HANDOFF.md](HANDOFF.md)** | 🔑 **接手入口**：架构、构建命令、进度、硬约束、陷阱清单 |
| [docs/03-总体设计方案-v3.md](docs/03-总体设计方案-v3.md) | 主方案：架构、扩展规范、四个功能设计、风险矩阵 |
| [docs/04-PoC验证结论.md](docs/04-PoC验证结论.md) | Win7 SP1 x64 实测报告 |
| [docs/05-M3-桌面美化.md](docs/05-M3-桌面美化.md) | 美化协议设计：仓库结构、配置格式、降级策略 |
| [docs/09-扩展能力总览与扩展方案.md](docs/09-扩展能力总览与扩展方案.md) | 扩展能力盘点、11 条缺口、四阶段扩展方案 |
| [docs/README.md](docs/README.md) | 文档索引 |
| [modules/README.md](modules/README.md) | 协议开发规范 |

## 路线图

M 编号（M0–M8）已在 v0.6 合并进 W 编号，完整排期见 [docs/12-总方案-W系列路线图.md](docs/12-总方案-W系列路线图.md)。

| 版本 | 内容 | 状态 |
|---|---|---|
| v0.4.2 | M0–M4：PoC 验证、骨架、能力层、桌面美化、一键优化 | ✅ |
| **v0.6.0** | **W1–W7 地基重构**：项目结构、主题三件套、配置系统、更新器、权限收口、品牌素材 | ✅ **当前** |
| v0.7.0 | 协议补齐：诊断中心完整版、**下载中心**（统一获取通道）+ 启动进程能力 | ⏳ |
| v0.8.0 | 系统补齐：系统更新与驱动检测引导、协议依赖解析 | ⏳ |
| v1.0.0 | 生态与发布：模块市场、热重载与编排、全矩阵测试 | ⏳ |
| v1.1.0 | 智能层：**AI 助手协议**（W13），接 `win7-agent` | 🔭 |

## 环境

| 项 | 值 |
|---|---|
| 目标机 | 希沃交互智能平板一体机（Windows 7 SP1） |
| 典型配置 | i3/i5 四代 + Intel 核显 + 4 GB + 1080p + 红外触摸 |
| 还原软件 | C 盘还原 / D 盘不还原 |
| 开发机 | Windows 11 + VMware Workstation 17 |

## 仓库地址

| 平台 | 地址 | 职责 |
|---|---|---|
| **GitHub**（主仓） | <https://github.com/shenqidehu/aether-workshop> | 源码唯一真源、Actions 自动编译、Release 安装包 |
| AtomGit（镜像） | <https://atomgit.com/shenqidehu/aether-workshop> | 国内网络下读代码、clone 更快的只读镜像 |

安装包只有 GitHub 有：

```text
https://github.com/shenqidehu/aether-workshop/releases/latest
```

AtomGit 没有与 GitHub Actions 兼容的 CI 引擎，也没有等价的 Releases 模块——那边的 tag 只用于代码同步，不发包。

## 许可

[MIT](LICENSE) © 2026 提瓦特闪光

可以自由使用、修改、分发、商用，唯一要求是保留版权声明与许可声明。

| 内容 | 许可 | 说明 |
|---|---|---|
| 源码（`src/`、`tools/`） | MIT | |
| 素材（`assets/`、`wallpapers/`、`icons/`） | MIT | 由 [`tools/make-assets.ps1`](tools/make-assets.ps1) 程序化生成（GDI+ 画渐变与几何图形，固定随机种子），**不含任何第三方版权素材** |
| 文档（`docs/`、各 `*.md`） | MIT | |
| 第三方依赖 | — | 仅 `System.Drawing.Common 6.0.0`（微软官方包，MIT） |

> 本项目**零第三方 NuGet 依赖**（除上面那一个微软官方包）。发布包里的 .NET 6 运行时与 WPF 由微软以 MIT 许可分发。
