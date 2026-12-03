# 银狼 · 以太工坊

> Silver Wolf · Aether Workshop
> 在每次重启都会被还原的机器上，用一次点击、三秒之内，把桌面、图标、默认程序、文件关联全部重建到你喜欢的样子；并告诉你为什么失败。

---

## 这是什么

面向 **Windows 7 SP1 + 还原软件环境**（冰点还原等）的桌面个性化与优化工具箱。

核心设计前提：**C 盘每次重启被还原，D 盘不被还原**。所以工具箱不是"配置持久化工具"，而是 **"幂等重放器"** —— 配置和运行时全部放 D 盘，开机后点一次，几秒内把环境重建好。

## 技术栈

| 项 | 值 |
|---|---|
| 运行时 | .NET **6.0.36** self-contained（不能用 .NET 7+，从未支持 Win7） |
| UI | WPF |
| 架构 | MVVM，View / ViewModel / Core / Capabilities / Foundation 五层 |
| 目标框架 | `net6.0-windows` |
| RID | `win-x64` |
| 分发体积 | ≈ 141 MB / 299 文件 |
| 启动 | 实测 500 ms（Win11），Win7 预计 3–5 s |

## 目录结构

```
P1/
├─ src/
│  ├─ Aether.Foundation/     基础层：路径变量、JSON、结果类型、环境、提权（不引 WPF）
│  ├─ Aether.Core/           应用层：协议管理、执行引擎、配置、日志（不引 WPF）
│  └─ Aether.Shell/          WPF 主程序：导航壳、主题、ViewModel
├─ modules/                  协议目录（每个子目录一个协议）
├─ resources/                资源仓库（壁纸 / 图标，同时是功能一的默认数据源）
├─ docs/                     设计文档
├─ tools/                    构建、VM、环境检测脚本
└─ poc/                      M0.5 可行性验证（已完成，留作参考）
```

## 构建

需要 .NET 6 SDK。本机是绿色版，装在 `D:\dotnet-sdk6`。

```powershell
# Debug
.\tools\build.ps1

# Release + self-contained（产出可直接拷到 Win7 的目录）
.\tools\publish.ps1
```

手动构建：

```powershell
$env:DOTNET_ROOT = "D:\dotnet-sdk6"
& "D:\dotnet-sdk6\dotnet.exe" build src\Aether.Shell\Aether.Shell.csproj -c Debug
```

## 三条禁令

发布参数里**绝对不能**出现这三项，全部是实测踩出来的（见 [docs/03-总体设计方案-v3.md](docs/03-总体设计方案-v3.md) §3.6）：

| 禁令 | 后果 |
|---|---|
| ❌ `InvariantGlobalization=true` | WPF 字体缓存抛 `CultureNotFoundException`，启动即崩 |
| ❌ `PublishTrimmed` | WPF 官方禁用，报 `NETSDK1168` |
| ❌ `PublishSingleFile` | 解压到 `%TEMP%\.net`，还原环境每次冷启动重解压 |

## 开发状态

| 里程碑 | 内容 | 状态 |
|---|---|---|
| M0 | 方案评审 | ✅ |
| M0.5 | PoC 验证（.NET 6 SC + WPF 在 Win7 SP1 x64） | ✅ 通过 |
| **M1** | **骨架：Foundation + Core + WPF 壳 + 导航 + 主题 + 模块加载 + 日志** | ✅ **当前** |
| M2 | 能力层：Http/Mirror、Registry、Shell(lnk)、Icon、Wallpaper、Process | ⏳ |
| M3 | 桌面美化协议 | ⏳ |
| M4 | 一键优化协议 | ⏳ |
| M5 | 诊断中心协议 | ⏳ |
| M6 | 资源下载协议 | ⏳ |
| M7 | Firefox 联动 | ⏳ |
| M8 | 打磨 + 真机验证 + 打包 | ⏳ |

## 加一个协议

```
modules/my-protocol/
├─ protocol.json          清单（id / name / type / entry / view ...）
└─ MyProtocol.dll         原生模块：实现 Aether.Core.Protocols.IProtocol
```

不需要改主程序一行代码。详见 [docs/03-总体设计方案-v3.md](docs/03-总体设计方案-v3.md) §7。

## 文档

| 文档 | 说明 |
|---|---|
| [docs/README.md](docs/README.md) | 文档索引 |
| [docs/03-总体设计方案-v3.md](docs/03-总体设计方案-v3.md) | **主方案（v3.1）** |
| [docs/04-PoC验证结论.md](docs/04-PoC验证结论.md) | Win7 实测报告 |

## 许可

个人项目，未定。
