# 银狼 · 以太工坊 —— 文档索引

> 最后更新：2026-12-04 · 当前版本 **v0.4.2**

## 当前有效文档

| 文档 | 状态 | 说明 |
|---|---|---|
| **[03-总体设计方案-v3.md](03-总体设计方案-v3.md)** | ✅ **主文档（v3.1）** | 技术路线已定稿，含 PoC 实测结论 |
| [04-PoC验证结论.md](04-PoC验证结论.md) | ✅ 已完成 | Win7 SP1 x64 上的实测报告 |
| [05-M3-桌面美化.md](05-M3-桌面美化.md) | ✅ 已完成 | 美化协议：素材仓库、配置格式、降级链、协议视图宿主 |
| [06-M4-一键优化.md](06-M4-一键优化.md) | ✅ 已完成 | 优化协议：360 清理、默认浏览器、视频关联、注册表实测 |
| [07-本地检测记录-v0.4.1.md](07-本地检测记录-v0.4.1.md) | ✅ 已完成 | wp-13 全链路 8/8、UI 实测、两个写盘缺陷的修复 |
| [08-构建与发布流水线.md](08-构建与发布流水线.md) | ✅ 已完成 | GitHub Actions 自动编译发版、版本真源、发版清单、排障表 |
| [09-扩展能力总览与扩展方案.md](09-扩展能力总览与扩展方案.md) | ✅ 已完成 | 扩展链路七段盘点、11 条缺口、四阶段方案与工期；§8/§9 为 P0/P1 实施记录 |
| [10-UI优化方案.md](10-UI优化方案.md) | ✅ 已完成 | 13 项差距盘点、触控/字号/主题/档位/动效五条线、B1–B5 批次 |
| [11-新需求方案-v0.6.md](11-新需求方案-v0.6.md) | ✅ 已完成 | R1–R6 六项新需求的设计与拆解、子 agent 分工、测试分层、验收 12 条 |
| **[12-总方案-W系列路线图.md](12-总方案-W系列路线图.md)** | 🔑 **唯一主线** | M/P/R 三套编号合并为 W 编号，v0.6→v1.0 排期、依赖图、映射表、验收 |
| **[../HANDOFF.md](../HANDOFF.md)** | 🔑 **迁移入口** | 新会话接手必读：架构、构建命令、进度、硬约束、陷阱清单 |
| [01-总体设计方案.md](archive/01-总体设计方案.md) | 📦 历史 | v0.1，WinForms 方案，已作废（2026-12 归档） |
| [02-总体设计方案-v2.md](archive/02-总体设计方案-v2.md) | ⛔ 已作废 | v2.0，.NET Framework 4.8 方案，技术栈部分不适用（2026-12 归档） |

## 关键结论速查

| 项 | 结论 |
|---|---|
| 项目名 | 银狼 · 以太工坊（Silver Wolf · Aether Workshop）/ 短名 SWT |
| 当前版本 | **v0.4.2**（Shell 0.4.2 / 美化 0.3.1 / 优化 0.4.0 / 诊断 0.1.0） |
| CI | GitHub Actions 自动编译发版，推 tag `v*` 即产出 Release |
| 技术栈 | **.NET 6.0.36 self-contained + WPF**（不能用 .NET 7+，从未支持 Win7） |
| 体积 | 141.7 MB / 312 文件 |
| 启动 | Win7 VM 实测 **2621 ms**；本地 Release 765 ms（真机预计 3–5 s，预算 10 s） |
| 部署 | 整个目录放 `D:\Tools\SWT\`，D 盘不还原 → 运行时永远在 |
| 目标框架 | `net6.0-windows`，RID `win-x64` |
| 已实测 | Win7 SP1 x64 上完整运行，无缺 DLL，无 0x80070057 |
| 协议数 | 3 个（桌面美化 / 一键优化 / 诊断中心） |
| 素材仓库 | `assets/`（13 张壁纸含 `wp-13` 银狼·突袭 1024×1024 + 8 个图标；v0.6 起由根级 `wallpapers/`+`icons/` 归并） |
| 重放耗时 | 美化 37 ms（幂等）、优化 302 ms |
| 缓存占用 | 13 张壁纸 1.9 MB + 13 张缩略图 64 KB（4 GB 机器无压力） |

## 三条禁令（实测踩出来的）

1. ❌ `InvariantGlobalization=true` → WPF 字体缓存抛 `CultureNotFoundException`
2. ❌ `PublishTrimmed` → WPF 官方禁用，报 `NETSDK1168`
3. ❌ `PublishSingleFile` → 解压到 `%TEMP%\.net`，还原环境每次冷启动重解压

## 固定发布命令

本地与 CI 共用 `tools/publish.ps1`，不要各写一套：

```powershell
# 本地：产出 publish\win-x64 + zip + sha256
.\tools\publish.ps1 -Output publish\win-x64 -Zip

# 正式发版：推 tag 让 CI 编译（详见 08 文档）
git tag v0.4.3 ; git push origin v0.4.3
```

脚本内部实际执行的等价命令：

```powershell
$env:DOTNET_ROOT = "D:\dotnet-sdk6"
& "D:\dotnet-sdk6\dotnet.exe" publish <项目.csproj> `
    -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=none `
    -o <输出目录>
```

## 发布产物（v0.4.2）

| 项 | 值 |
|---|---|
| 目录 | `publish/win-x64/`（312 文件 / 141.7 MB） |
| 压缩包 | `aether-workshop-v0.4.2-win7-x64.zip`（63.6 MB，内含一层同名目录） |
| Release | <https://github.com/shenqidehu/aether-workshop/releases/tag/v0.4.2> |
| 本地 SHA256 | `FE3B88BF58B5C0A6CED3604408108F4990E2D96AEF4B4E65BF520B05CC819247` |
| CI SHA256 | `6F2C455D5C6784931F5871292E6E65D25EFF334DE718554D49C1A9CDFF734BE1` |
| 用法 | 解压到 `D:\Tools\SWT\`，双击 `SWToolbox.exe` |
| 校验 | `SWToolbox.exe` FileVersion `0.4.2.0`；`modules/desktop-beautify/protocol.json` = `0.3.1` |

两份 SHA256 不同是正常的：zip 条目记录了各自机器的文件时间戳。比对产物是否一致要看文件清单与 `FileVersion`，不看 zip 哈希。

发布包不含 `data/`：首次运行自动创建，之后所有可写状态都留在 D 盘，重启还原不受影响。

## 开发环境

| 项 | 位置 |
|---|---|
| .NET 6 SDK | `D:\dotnet-sdk6`（绿色解压，不污染系统） |
| 源码 | `src/`（Foundation / Capabilities / Core / Shell / Protocols.*） |
| 模块产物 | `modules/`（每个协议一个子目录） |
| 自测工具 | `tools/Aether.SelfTest/` |
| 图标生成 | `tools/make-app-icon.py`（Pillow，生成 7 帧 ICO） |
| 素材生成 | `tools/make-assets.ps1`（壁纸 + 图标仓库） |
| Win7 测试 VM | `D:\vm\win7-dev\vm\win7-dev.vmx` |
| VM 账号 | `aaa` / `123456`（已配自动登录） |
| VM 控制 | `tools/vnc-*.py`（VNC 通道，绕过 VMware 的合成输入过滤） |
| 共享文件夹 | `D:\vm\win7-dev\guest` → `\\vmware-host\Shared Folders\guest`（**仅 GUI 模式可用**） |
| 环境检测脚本 | `tools/check-env/`（给真机用） |

## 图片

| 图 | 说明 |
|---|---|
| [app-icon.png](app-icon.png) | 程序图标（银狼，紫底青边，7 帧 ICO） |
| [poc-window.png](poc-window.png) | PoC 在本机 Win11 运行 |
| [vm-poc-win7.png](vm-poc-win7.png) | **PoC 在 Win7 SP1 VM 运行（关键证据）** |
| [m3-beautify.png](m3-beautify.png) | M3 美化页（Win11） |
| [vm-m3-win7.png](vm-m3-win7.png) | M3 美化页（Win7 VM） |
| [vm-m3-wallpaper-applied.png](vm-m3-wallpaper-applied.png) | **M3 壁纸真实生效（Win7 桌面）** |
| [vm-m4-optimize.png](vm-m4-optimize.png) | M4 优化页（Win7 VM） |
| [vm-m4-ready.png](vm-m4-ready.png) | **M4 执行完成：三项均已就绪** |
| [vm-01.png](vm-01.png) | Win7 安装进行中 |
| [poc-screenshot.png](poc-screenshot.png) | 早期截图（被 DSH 窗口遮挡） |
