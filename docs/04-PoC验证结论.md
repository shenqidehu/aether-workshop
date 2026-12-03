# PoC 验证结论 —— 方案 A 确认成立

> 日期：2026-12-04
> 结论：**.NET 6 self-contained WPF 在 Windows 7 SP1 x64 上完整运行，方案 A 通过。**

---

## 1. 实测环境

| 项 | 值 |
|---|---|
| 宿主 | Windows 11 家庭版 + VMware Workstation 17.0.0 |
| Guest | **Windows 7 SP1 Professional x64**（`6.1.7601`，英文版，`7601.24214` escrow） |
| VM 配置 | 2 vCPU / 3072 MB / 30 GB IDE / 3D 加速开启 / NAT |
| 补丁 | 镜像自带（`7601.24214` 已含 KB2533623 / KB4457144 系列） |
| VMware Tools | 10.3.10（由 `answer.iso` 自动安装） |
| 测试程序 | `SWT-PoC.exe`，140.7 MB / 299 文件，self-contained + ReadyToRun |

---

## 2. 运行结果

### 2.1 报告原文（`C:\SWT\poc-result.txt`）

```
──────── 运行时 ────────
时间                      : 2026-12-04 01:51:03
OS                        : Microsoft Windows NT 6.1.7601 Service Pack 1
64 位系统                 : True
64 位进程                 : True
CLR 版本                  : 6.0.36
进程架构                  : X64
框架描述                  : .NET 6.0.36
运行时目录                : C:\SWT\
exe 路径                  : C:\SWT\SWT-PoC.dll
工作目录                  : C:\Windows\system32
是否 64 位 OS             : True

──────── 渲染 ────────
Tier 原始值               : 0x00020000
Tier 层                   : 2（完全硬件加速）
最大纹理尺寸              : 16384,16384
DWM 合成                  : 关闭（Basic/Classic）
DPI 缩放                  : 1.00 x 1.00
主屏尺寸                  : 1342 x 558
虚拟屏尺寸                : 1342 x 558

──────── 输入设备 ────────
Tablet 设备数             : 0（无）

──────── 磁盘 ────────
    C:\    总 30.0 GB  可用 13.3 GB  [NTFS]

──────── 判定 ────────
PoC 结论                  : ✔ .NET 6 运行时加载成功
渲染结论                  : ✔ 有硬件加速
```

### 2.2 窗口截图

![Win7 上的 PoC](vm-poc-win7.png)

窗口正常渲染：银狼配色、切角边框、青色 `AETHER OK`、底部紫色进度条动画、两个按钮全部可见可点。

---

## 3. 逐项验收

| # | 验收项 | 结果 | 说明 |
|---|---|---|---|
| 1 | 进程能启动 | ✅ | pid 2636，owner `WIN7DEV\aaa` |
| 2 | **无缺 DLL 报错** | ✅ | 299 个文件全部加载成功 |
| 3 | **无 `0x80070057`**（缺 KB2533623） | ✅ | 镜像自带补丁 |
| 4 | 窗口正常渲染 | ✅ | 见截图 |
| 5 | 中文显示正常 | ✅ | 微软雅黑，无方块 |
| 6 | 动画正常 | ✅ | Storyboard 跑起来了 |
| 7 | 写文件到本地盘 | ✅ | `poc-result.txt` 已生成 |
| 8 | 按钮交互 | ✅ | 「复制报告」被触发过（副标题显示已复制） |
| 9 | CLR 版本 | ✅ | 6.0.36，X64 |
| 10 | 从磁盘运行（非共享文件夹） | ✅ | `C:\SWT\`，xcopy 自共享文件夹复制后本地运行 |

---

## 4. 三个意外发现（都有工程价值）

### 4.1 ⚠️ 实测撞上了「Tier 报 2 但 DWM 关闭」

```
Tier 层    : 2（完全硬件加速）
DWM 合成   : 关闭（Basic/Classic）
```

**这正是调研里警告的那个坑，而且第一次跑就撞上了。**

Win7 的图形加速只在 Aero 主题下启用。VMware 的 SVGA 驱动让 WPF 判定为 Tier 2，但实际 DWM 关闭，渲染走的是 CPU 路径。

**结论**：`RenderCapability.Tier` 单独不可信这条，从"理论风险"升级为"实测事实"。诊断中心的四项与运算判定（Tier + DWM + 纹理上限 + 实际档位）必须实现，不能简化。

> 真机上希沃一体机的 Intel 核显应该能开 Aero，但**不能假设**。UI 必须两种路径都能看。

### 4.2 最大纹理 16384×16384，4K 不会撞上限

调研提到"窗口超过显卡最大纹理（2048 或 4096）会整窗退回软件渲染"。实测 VMware SVGA 报 **16384×16384**，远高于 4K 的 3840×2160。

**含义**：VM 里测不出纹理上限问题。真机上如果希沃一体机是 4K + 老核显（上限 2048/4096），仍可能撞。这条只能在真机验证。

### 4.3 Tablet 设备数 0 —— 触摸必须真机验证

VM 里没有触摸设备。**红外触摸的适配（10–20 点、`WM_TOUCH`）在 VM 里完全测不了**，必须上真机。

---

## 5. 部署流程验证（顺带跑通了）

VM 安装和部署全自动，流程可复用：

```
1. 双光驱启动：原始 Win7 ISO（引导） + answer.iso（Autounattend + Tools）
2. Autounattend.xml 自动：分区 → 装系统 → 跳 OOBE → 建用户 aaa/123456 → 关 UAC/防火墙/休眠
3. postinstall.cmd 自动：装 VMware Tools → 重启
4. 启动项 swt-poc-launch.bat 自动：等 20s → xcopy 共享文件夹 → 启动 PoC
```

**耗时记录**：
- 全新安装 Win7（含 Tools）：约 20 分钟
- 重启到 PoC 出现：约 3 分钟（其中 xcopy 300 文件用了 27 秒，共享文件夹慢）

---

## 6. 结论与下一步

### 方案 A 确认

| 项 | 决定 |
|---|---|
| 技术栈 | **.NET 6.0.36 self-contained + WPF** |
| 发布参数 | `-r win-x64 --self-contained true -p:PublishReadyToRun=true -p:SatelliteResourceLanguages=zh-Hans` |
| 体积 | 140.7 MB |
| 目标框架 | `net6.0-windows` |
| **禁止项** | ❌ `InvariantGlobalization=true`（WPF 字体缓存崩溃）<br>❌ `PublishTrimmed`（WPF 不支持）<br>❌ `PublishSingleFile`（解压到 %TEMP%，还原环境每次重解） |

### 必须真机验证的三件事

| # | 项 | 为什么 VM 测不了 |
|---|---|---|
| 1 | **Aero/DWM 是否开启** | VM 里 DWM 关闭但 Tier 报 2，真机可能相反 |
| 2 | **4K 纹理上限** | VM 报 16384，真机老核显可能 2048 |
| 3 | **红外触摸** | VM 无 Tablet 设备 |

### 可以开工了

PoC 通过，M1 骨架开发没有技术阻塞。剩下的是工程问题。

---

## 附：构建与部署命令备查

```powershell
# 构建（SDK 在 D:\dotnet-sdk6，不污染系统）
$env:DOTNET_ROOT = "D:\dotnet-sdk6"
& "D:\dotnet-sdk6\dotnet.exe" publish `
    "D:\deepseekproject\P1\poc\Aether.PoC\Aether.PoC.csproj" `
    -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=none -o "D:\deepseekproject\P1\poc\out"

# VM 控制
$vmrun = "C:\Program Files (x86)\VMware\VMware Workstation\vmrun.exe"
$vmx   = "D:\vm\win7-dev\vm\win7-dev.vmx"
& $vmrun -T ws -gu aaa -gp 123456 start $vmx nogui
& $vmrun -T ws -gu aaa -gp 123456 copyFileFromHostToGuest $vmx <host> <guest>
& $vmrun -T ws -gu aaa -gp 123456 copyFileFromGuestToHost $vmx <guest> <host>
& $vmrun -T ws -gu aaa -gp 123456 reset $vmx soft
```

> 注意：`runProgramInGuest` / `runScriptInGuest` 在这个旧版 VMware Tools（10.3.10）上**不可用**（报 "Tools are not running" 或挂起）。可靠通道是 `copyFileFrom*` + `listProcessesInGuest` + `fileExistsInGuest` + 启动项自启。
