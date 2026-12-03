#requires -version 2.0
# 银狼 · 以太工坊 —— 环境检测脚本（兼容 PowerShell 2.0 / Windows 7）
# 输出：同目录 SWT-EnvReport.txt

$ErrorActionPreference = 'SilentlyContinue'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$outFile   = Join-Path $scriptDir 'SWT-EnvReport.txt'

$sb = New-Object System.Text.StringBuilder
function W($t) { [void]$sb.AppendLine([string]$t) }
function H($t) { W ''; W ('=' * 62); W ('  ' + $t); W ('=' * 62) }
function KV($k, $v) { W ('  {0,-30} : {1}' -f $k, $v) }
function TryKV($k, $scriptBlock) {
    try { $v = & $scriptBlock; if ($null -eq $v -or $v -eq '') { $v = '(不可用)' }; KV $k $v }
    catch { KV $k '(读取失败)' }
}

W '=============================================================='
W '   银狼 · 以太工坊  ——  环境检测报告'
W '=============================================================='
KV '生成时间' (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
KV '计算机名' $env:COMPUTERNAME
KV '当前用户' $env:USERNAME
KV '脚本目录' $scriptDir

# ---------------------------------------------------------------- 1 操作系统
H '1. 操作系统'
$os = Get-WmiObject Win32_OperatingSystem
KV '名称'         $os.Caption
KV '版本号'       $os.Version
KV 'Service Pack' $os.CSDVersion
KV '内部版本'     $os.BuildNumber
KV '系统位数'     $os.OSArchitecture
KV '安装日期'     ($os.ConvertToDateTime($os.InstallDate))
KV '上次启动'     ($os.ConvertToDateTime($os.LastBootUpTime))
KV '系统目录'     $env:SystemRoot
KV '系统盘'       $env:SystemDrive

# ---------------------------------------------------------------- 2 硬件
H '2. 硬件'
$cpu = Get-WmiObject Win32_Processor | Select-Object -First 1
KV 'CPU'          $cpu.Name
KV '物理核心'     $cpu.NumberOfCores
KV '逻辑处理器'   $cpu.NumberOfLogicalProcessors
KV '架构'         $cpu.AddressWidth
KV '内存总量'     ('{0:N2} GB' -f ($os.TotalVisibleMemorySize / 1MB))
KV '可用内存'     ('{0:N2} GB' -f ($os.FreePhysicalMemory / 1MB))

W ''
W '  --- 显卡 ---'
Get-WmiObject Win32_VideoController | ForEach-Object {
    W ('    名称     : ' + $_.Name)
    W ('    驱动版本 : ' + $_.DriverVersion)
    W ('    驱动日期 : ' + $_.DriverDate)
    W ('    显存     : ' + ('{0:N0} MB' -f ($_.AdapterRAM / 1MB)))
    W ''
}

W '  --- 磁盘 ---'
Get-WmiObject Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object {
    $tot = [math]::Round($_.Size / 1GB, 2)
    $fre = [math]::Round($_.FreeSpace / 1GB, 2)
    W ('    ' + $_.DeviceID + '  总 ' + $tot + ' GB   可用 ' + $fre + ' GB')
}

# ---------------------------------------------------------------- 3 .NET
H '3. .NET Framework（重点）'
W '  说明：Release >= 528040 表示已装 4.8'

$ndp = 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP'
if (Test-Path $ndp) {
    foreach ($v in (Get-ChildItem $ndp)) {
        $ver = $null; $inst = $null; $sp = $null; $rel = $null
        $p = Get-ItemProperty $v.PSPath
        $ver  = $p.Version
        $inst = $p.Install
        $sp   = $p.SP
        $rel  = $p.Release
        W ('  [' + $v.PSChildName + ']')
        if ($ver)  { W ('     Version : ' + $ver) }
        if ($inst) { W ('     Install : ' + $inst) }
        if ($sp)   { W ('     SP      : ' + $sp) }
        if ($rel)  { W ('     Release : ' + $rel) }
        # v4 的 Full / Client 子键
        foreach ($sub in @('Full','Client')) {
            $sp2 = Join-Path $v.PSPath $sub
            if (Test-Path $sp2) {
                $q = Get-ItemProperty $sp2
                W ('     ' + $sub + '.Version : ' + $q.Version)
                W ('     ' + $sub + '.Release : ' + $q.Release)
            }
        }
        W ''
    }
} else {
    W '  !! 未找到 NDP 注册表树，系统可能完全没有 .NET Framework'
}

W '  --- 版本对照 ---'
$relVal = 0
$fullKey = 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full'
if (Test-Path $fullKey) {
    $relVal = (Get-ItemProperty $fullKey).Release
    KV 'v4\Full Release' $relVal
    $map = @{
        378389 = '4.5'; 378675 = '4.5.1'; 378758 = '4.5.1';
        379893 = '4.5.2'; 393295 = '4.6'; 393297 = '4.6';
        394254 = '4.6.1'; 394271 = '4.6.1'; 394802 = '4.6.2';
        394806 = '4.6.2'; 460798 = '4.7'; 460805 = '4.7';
        461308 = '4.7.1'; 461310 = '4.7.1'; 461808 = '4.7.2';
        461814 = '4.7.2'; 528040 = '4.8'; 528049 = '4.8';
        528209 = '4.8.1'; 528372 = '4.8.1'; 533320 = '4.8.1'
    }
    if ($map.ContainsKey([int]$relVal)) { KV '对应版本' $map[[int]$relVal] }
    elseif ($relVal -ge 528040) { KV '对应版本' '4.8 或更高' }
    elseif ($relVal -gt 0)      { KV '对应版本' '4.x（低于 4.8）' }
    else                        { KV '对应版本' '未安装 4.x' }
} else {
    W '  !! 没有 v4\Full 键 —— 系统没有安装 .NET Framework 4.x'
}

W ''
W '  --- 目录检测 ---'
$dirs = @(
    'C:\Windows\Microsoft.NET\Framework\v2.0.50727',
    'C:\Windows\Microsoft.NET\Framework\v3.0',
    'C:\Windows\Microsoft.NET\Framework\v3.5',
    'C:\Windows\Microsoft.NET\Framework\v4.0.30319',
    'C:\Windows\Microsoft.NET\Framework64\v2.0.50727',
    'C:\Windows\Microsoft.NET\Framework64\v3.5',
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
)
foreach ($d in $dirs) {
    $ex = Test-Path $d
    W ('    ' + $(if($ex){'[有]'}else{'[无]'}) + '  ' + $d)
}

W ''
W '  --- clr.dll 版本 ---'
foreach ($clr in @('C:\Windows\Microsoft.NET\Framework64\v4.0.30319\clr.dll','C:\Windows\Microsoft.NET\Framework\v4.0.30319\clr.dll','C:\Windows\Microsoft.NET\Framework\v2.0.50727\mscorwks.dll')) {
    if (Test-Path $clr) {
        $fv = (Get-Item $clr).VersionInfo.FileVersion
        W ('    ' + $clr + '  ->  ' + $fv)
    }
}

# ---------------------------------------------------------------- 4 权限
H '4. 权限'
$isAdmin = $false
try {
    $id = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object System.Security.Principal.WindowsPrincipal($id)
    $isAdmin = $pr.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
} catch {}
KV '是否管理员' $isAdmin
KV 'UAC 状态'   (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA

# ---------------------------------------------------------------- 5 渲染
H '5. 图形渲染（WPF 关键）'
try {
    Add-Type -AssemblyName PresentationCore
    $tier = [System.Windows.Media.RenderCapability]::Tier
    KV 'RenderCapability.Tier' ('0x{0:X8}  (层 = {1})' -f $tier, ([int]($tier / 65536)))
} catch { KV 'RenderCapability.Tier' '(无法读取)' }

try {
    Add-Type -AssemblyName PresentationFramework
    KV '主屏宽度' ([System.Windows.SystemParameters]::PrimaryScreenWidth)
    KV '主屏高度' ([System.Windows.SystemParameters]::PrimaryScreenHeight)
} catch {}

try {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class DwmCheck {
    [DllImport("dwmapi.dll")]
    public static extern int DwmIsCompositionEnabled(out bool enabled);
    public static bool IsOn() {
        try { bool e; DwmIsCompositionEnabled(out e); return e; }
        catch { return false; }
    }
}
'@
    KV 'DWM/Aero 合成' ([DwmCheck]::IsOn())
} catch { KV 'DWM/Aero 合成' '(无法检测)' }

# ---------------------------------------------------------------- 6 安全软件
H '6. 安全软件'
$secNames = @('360tray','360Safe','360sd','360rp','ZhuDongFangYu','QHSafeTray','QHActiveDefense','SoftMgrLite','MsMpEng','QQPCTray')
$running = @()
foreach ($n in $secNames) {
    $p = @(Get-Process -Name $n -ErrorAction SilentlyContinue)
    if ($p.Count -gt 0) { $running += ($n + '(' + $p.Count + ')') }
}
KV '运行中的安全进程' $(if($running.Count -gt 0){ $running -join ', ' } else { '无' })

$secSvc = @('360rp','ZhuDongFangYu','360sd','QHActiveDefense','WinDefend')
$svcList = @()
foreach ($s in $secSvc) {
    $svc = Get-Service -Name $s -ErrorAction SilentlyContinue
    if ($svc) { $svcList += ($s + '=' + $svc.Status) }
}
KV '相关服务状态' $(if($svcList.Count -gt 0){ $svcList -join ', ' } else { '无' })

# ---------------------------------------------------------------- 7 还原软件
H '7. 还原软件检测'
$restoreKeys = @('Faronics','Deep Freeze','Shadow Defender','Reboot Restore','冰点','还原','PowerShadow','Toolwiz','Comodo Time Machine','Returnil')
$hit = @()
foreach ($k in $restoreKeys) {
    $found = Get-Service | Where-Object { $_.Name -like ('*' + $k + '*') -or $_.DisplayName -like ('*' + $k + '*') }
    foreach ($f in $found) { $hit += ($f.Name + ' / ' + $f.DisplayName + ' = ' + $f.Status) }
}
foreach ($k in $restoreKeys) {
    $found = Get-Process | Where-Object { $_.ProcessName -like ('*' + ($k -replace ' ','') + '*') }
    foreach ($f in $found) { $hit += ('进程: ' + $f.ProcessName) }
}
if ($hit.Count -gt 0) { $hit | ForEach-Object { W ('    ' + $_) } } else { W '    未检测到常见还原软件特征（不代表没有）' }

W ''
W '  --- 磁盘过滤驱动（还原软件常在这里） ---'
Get-WmiObject Win32_SystemDriver | Where-Object { $_.State -eq 'Running' -and ($_.Name -match 'dfx|frz|shadow|restore|snapshot|toolwiz|pshd|dfs') } | ForEach-Object {
    W ('    ' + $_.Name + '  ' + $_.PathName)
}

# ---------------------------------------------------------------- 8 已装软件
H '8. 已装软件'
$paths = @(
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
    'HKLM:\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
)
$apps = @()
foreach ($p in $paths) {
    if (Test-Path $p) {
        Get-ChildItem $p | ForEach-Object {
            $q = Get-ItemProperty $_.PSPath
            if ($q.DisplayName) { $apps += $q.DisplayName }
        }
    }
}
$apps = $apps | Sort-Object -Unique
KV '软件总数' $apps.Count
W ''
$apps | ForEach-Object { W ('    ' + $_) }

# ---------------------------------------------------------------- 9 关联
H '9. 当前关联状态'
TryKV '默认浏览器(http)'  { (Get-Item 'HKCU:\Software\Classes\http\shell\open\command').GetValue('') }
TryKV '默认浏览器(https)' { (Get-Item 'HKCU:\Software\Classes\https\shell\open\command').GetValue('') }
TryKV '默认壁纸'          { (Get-ItemProperty 'HKCU:\Control Panel\Desktop').Wallpaper }
TryKV '桌面路径'          { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders').Desktop }
TryKV '.mp4 关联'         { (Get-Item 'HKCU:\Software\Classes\.mp4').GetValue('') }

# ---------------------------------------------------------------- 10 触摸
H '10. 触摸设备'
$touch = Get-WmiObject Win32_PnPEntity | Where-Object { $_.Name -match 'touch|触摸|HID-compliant' }
if ($touch) { $touch | ForEach-Object { W ('    ' + $_.Name) } } else { W '    未检测到' }

# ---------------------------------------------------------------- 11 网络
H '11. 网络连通性'
foreach ($h in @('github.com','api.github.com','ghfast.top','atomgit.com')) {
    $r = Test-Connection -ComputerName $h -Count 1 -Quiet
    W ('    ' + $h.PadRight(20) + ' : ' + $(if($r){'可达'}else{'不可达'}))
}

# ---------------------------------------------------------------- 输出
W ''
W '=============================================================='
W '  报告结束'
W '=============================================================='

$sb.ToString() | Out-File -FilePath $outFile -Encoding UTF8
Write-Host ''
Write-Host ('  报告已写入: ' + $outFile)
Write-Host ''
