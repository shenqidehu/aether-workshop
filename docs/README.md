# 银狼 · 以太工坊 —— 文档索引

> 最后更新：2026-12-04

## 当前有效文档

| 文档 | 状态 | 说明 |
|---|---|---|
| **[03-总体设计方案-v3.md](03-总体设计方案-v3.md)** | ✅ **主文档（v3.1）** | 技术路线已定稿，含 PoC 实测结论 |
| [04-PoC验证结论.md](04-PoC验证结论.md) | ✅ 已完成 | Win7 SP1 x64 上的实测报告 |
| [05-M3-桌面美化.md](05-M3-桌面美化.md) | ✅ 已完成 | 美化协议：素材仓库、配置格式、降级链、协议视图宿主 |
| [01-总体设计方案.md](01-总体设计方案.md) | 📦 历史 | v0.1，WinForms 方案，已作废 |
| [02-总体设计方案-v2.md](02-总体设计方案-v2.md) | ⛔ 已作废 | v2.0，.NET Framework 4.8 方案，技术栈部分不适用 |

## 关键结论速查

| 项 | 结论 |
|---|---|
| 项目名 | 银狼 · 以太工坊（Silver Wolf · Aether Workshop）/ 短名 SWT |
| 技术栈 | **.NET 6.0.36 self-contained + WPF**（不能用 .NET 7+，从未支持 Win7） |
| 体积 | 140.7 MB / 299 文件 |
| 启动 | Win7 VM 实测约 2 s（真机预计 3–5 s，预算 10 s） |
| 部署 | 整个目录放 `D:\Tools\SWT\`，D 盘不还原 → 运行时永远在 |
| 目标框架 | `net6.0-windows`，RID `win-x64` |
| 已实测 | Win7 SP1 x64 上完整运行，无缺 DLL，无 0x80070057 |

## 三条禁令（实测踩出来的）

1. ❌ `InvariantGlobalization=true` → WPF 字体缓存抛 `CultureNotFoundException`
2. ❌ `PublishTrimmed` → WPF 官方禁用，报 `NETSDK1168`
3. ❌ `PublishSingleFile` → 解压到 `%TEMP%\.net`，还原环境每次冷启动重解压

## 固定发布命令

```powershell
$env:DOTNET_ROOT = "D:\dotnet-sdk6"
& "D:\dotnet-sdk6\dotnet.exe" publish <项目.csproj> `
    -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true `
    -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=none `
    -o <输出目录>
```

## 开发环境

| 项 | 位置 |
|---|---|
| .NET 6 SDK | `D:\dotnet-sdk6`（绿色解压，不污染系统） |
| PoC 源码 | `poc/Aether.PoC/` |
| PoC 产物 | `poc/out/` |
| Win7 测试 VM | `D:\vm\win7-dev\vm\win7-dev.vmx` |
| VM 账号 | `aaa` / `123456` |
| 共享文件夹 | `D:\vm\win7-dev\guest` → `\\vmware-host\Shared Folders\guest` |
| 环境检测脚本 | `tools/check-env/`（给真机用） |

## 图片

| 图 | 说明 |
|---|---|
| [poc-window.png](poc-window.png) | PoC 在本机 Win11 运行 |
| [vm-poc-win7.png](vm-poc-win7.png) | **PoC 在 Win7 SP1 VM 运行（关键证据）** |
| [vm-01.png](vm-01.png) | Win7 安装进行中 |
| [poc-screenshot.png](poc-screenshot.png) | 早期截图（被 DSH 窗口遮挡） |
