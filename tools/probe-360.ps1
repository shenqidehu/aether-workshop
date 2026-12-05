<#
.SYNOPSIS
    360 环境取样（只读）。给「银狼 · 以太工坊」v0.6 优化协议 W4 用。

.DESCRIPTION
    在目标机上运行，导出 data\diagnostics\probe-360.json：

      1. 已安装的 360 产品与版本（读 HKLM\SOFTWARE\360Safe 与 360Safe\safemon 分支）
      2. 所有 360 相关服务的 Name / Start / ImagePath
      3. Run / RunOnce / 启动文件夹 / 计划任务里的 360 条目
      4. 自保护开关的当前值（候选值名逐个试，读不到就是 unknown）
      5. 全部 360 注册表分支的键名快照（只列键名，不读值内容）

    拿到 JSON 之后，才能把确认过的键路径写进
    src\Aether.Protocols.Optimize\OptimizeConfig.cs 的
    CoexistConfig.TrustKeyCandidates / StartupSuppressConfig.Services。
    在取样完成之前，这些路径一律标注「待取样确认」。

.PARAMETER OutDir
    输出目录。默认 <仓库根>\data\diagnostics。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\probe-360.ps1

.NOTES
    运行环境：Windows 7 SP1 x64 + PowerShell 5.1（WMF 5.1）。
    本文件必须保存为 UTF-8 带 BOM —— 无 BOM 的中文在 PowerShell 5.1 里会读成乱码。
    本脚本只读：不写注册表、不改服务、不动进程。
#>

[CmdletBinding()]
param(
    [string]$OutDir
)

$ErrorActionPreference = 'Continue'

# ---------------------------------------------------------------- 路径与版本

$scriptDir = $PSScriptRoot
if (-not $scriptDir) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
}

if (-not $OutDir -or $OutDir.Trim().Length -eq 0) {
    $repoRoot = Split-Path -Parent $scriptDir
    $OutDir = Join-Path (Join-Path $repoRoot 'data') 'diagnostics'
}

if (-not (Get-Command ConvertTo-Json -ErrorAction SilentlyContinue)) {
    Write-Host ('需要 PowerShell 3.0 以上（推荐 WMF 5.1）。当前版本：' + $PSVersionTable.PSVersion) -ForegroundColor Red
    exit 2
}

try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$now = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'

# ---------------------------------------------------------------- 环境

$isElevated = $false
try {
    $id = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object System.Security.Principal.WindowsPrincipal($id)
    $isElevated = $pr.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
} catch { }

$is64 = $false
try { $is64 = [System.Environment]::Is64BitOperatingSystem } catch { }

$machine = New-Object PSObject -Property @{
    machineName = $env:COMPUTERNAME
    user        = ($env:USERDOMAIN + '\' + $env:USERNAME)
    osVersion   = [System.Environment]::OSVersion.VersionString
    psVersion   = $PSVersionTable.PSVersion.ToString()
    is64BitOS   = $is64
    isElevated  = $isElevated
    generatedAt = $now
}

# ---------------------------------------------------------------- 1. 产品与版本

$branches = @(
    'HKLM:\SOFTWARE\360Safe',
    'HKLM:\SOFTWARE\WOW6432Node\360Safe',
    'HKLM:\SOFTWARE\360Safe\safemon',
    'HKLM:\SOFTWARE\WOW6432Node\360Safe\safemon',
    'HKCU:\Software\360Safe',
    'HKCU:\Software\360Safe\safemon'
)

$versionNames = @('Version', 'DisplayVersion', 'ver', 'LastVersion')

$products = @()
foreach ($branch in $branches) {
    $exists = $false
    try { $exists = Test-Path -LiteralPath $branch } catch { }

    $version = $null
    if ($exists) {
        foreach ($vn in $versionNames) {
            try {
                $item = Get-ItemProperty -LiteralPath $branch -Name $vn -ErrorAction SilentlyContinue
                if ($item) {
                    $val = $item.$vn
                    if ($null -ne $val -and ([string]$val).Trim().Length -gt 0) {
                        $version = [string]$val
                        break
                    }
                }
            } catch { }
        }
    }

    $products += New-Object PSObject -Property @{
        branch  = $branch
        exists  = $exists
        version = $version
    }
}

# ---------------------------------------------------------------- 2. 服务

$serviceRoot = 'HKLM:\SYSTEM\CurrentControlSet\Services'
$servicePattern = '(?i)(360|qhsafe|zhudongfangyu|qihoo|qhactive|safemon)'

$services = @()
try {
    $svcKeys = Get-ChildItem -LiteralPath $serviceRoot -ErrorAction SilentlyContinue
    foreach ($svcKey in $svcKeys) {
        if ($svcKey.PSChildName -notmatch $servicePattern) { continue }
        $props = Get-ItemProperty -LiteralPath $svcKey.PSPath -ErrorAction SilentlyContinue
        $start = $null
        $image = $null
        $dname = $null
        $type = $null
        $group = $null
        if ($props) {
            $start = $props.Start
            $image = $props.ImagePath
            $dname = $props.DisplayName
            $type = $props.Type
            $group = $props.Group
        }
        $state = 'unknown'
        try {
            $svc = Get-Service -Name $svcKey.PSChildName -ErrorAction SilentlyContinue
            if ($svc) { $state = $svc.Status.ToString() }
        } catch { }

        $services += New-Object PSObject -Property @{
            name        = $svcKey.PSChildName
            start       = $start
            type        = $type
            imagePath   = $image
            displayName = $dname
            serviceGroup= $group
            state       = $state
        }
    }
} catch { }

# ---------------------------------------------------------------- 3. 启动项

$runKeys = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run',
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce'
)

$runEntries = @()
foreach ($key in $runKeys) {
    $exists = $false
    try { $exists = Test-Path -LiteralPath $key } catch { }
    if (-not $exists) { continue }

    $item = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if (-not $item) { continue }

    foreach ($prop in $item.PSObject.Properties) {
        if ($prop.Name -like 'PS*') { continue }
        $valueText = [string]$prop.Value
        $hit = ($prop.Name -match $servicePattern) -or ($valueText -match $servicePattern)
        if (-not $hit) { continue }
        $runEntries += New-Object PSObject -Property @{
            key     = $key
            name    = $prop.Name
            command = $valueText
        }
    }
}

$startupFolders = @()
foreach ($folderKind in @('Startup', 'CommonStartup')) {
    $dir = $null
    try { $dir = [System.Environment]::GetFolderPath($folderKind) } catch { }
    if (-not $dir) { continue }
    $dirExists = $false
    try { $dirExists = Test-Path -LiteralPath $dir } catch { }
    if (-not $dirExists) { continue }

    foreach ($file in (Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)) {
        if ($file.Name -notmatch $servicePattern) { continue }
        $startupFolders += New-Object PSObject -Property @{
            folder = $dir
            file   = $file.Name
            full   = $file.FullName
        }
    }
}

$scheduledTasks = @()
try {
    $raw = & schtasks.exe /query /fo csv /nh 2>$null
    foreach ($line in $raw) {
        if (-not $line) { continue }
        $first = ([string]$line).Split(',')[0].Trim().Trim('"')
        if ($first.Length -eq 0) { continue }
        if ($first -notmatch $servicePattern) { continue }
        $scheduledTasks += New-Object PSObject -Property @{ name = $first }
    }
} catch { }

# ---------------------------------------------------------------- 4. 自保护

# 值名是本项目按已知信息列的候选，真机确认前一律算「待取样确认」
$switchPattern = '(?i)^(SelfProtect|SelfProtection|Protect|SafeMonitor|SelfDefence|SelfDefense|SafemonSwitch)$'
$selfProtectionCandidates = @()
$selfProtectionVerdict = 'unknown'
$selfProtectionSource = $null

foreach ($branch in $branches) {
    $exists = $false
    try { $exists = Test-Path -LiteralPath $branch } catch { }
    if (-not $exists) { continue }

    $item = Get-ItemProperty -LiteralPath $branch -ErrorAction SilentlyContinue
    if (-not $item) { continue }

    foreach ($prop in $item.PSObject.Properties) {
        if ($prop.Name -like 'PS*') { continue }
        if ($prop.Name -notmatch $switchPattern) { continue }

        $raw = [string]$prop.Value
        $selfProtectionCandidates += New-Object PSObject -Property @{
            branch = $branch
            name   = $prop.Name
            value  = $raw
        }

        if ($selfProtectionVerdict -eq 'unknown') {
            if ($raw -match '(?i)^(1|true|on|yes|开)$') {
                $selfProtectionVerdict = 'on'
                $selfProtectionSource = $branch + '\' + $prop.Name
            }
            elseif ($raw -match '(?i)^(0|false|off|no|关)$') {
                $selfProtectionVerdict = 'off'
                $selfProtectionSource = $branch + '\' + $prop.Name
            }
        }
    }
}

# 间接证据：防护驱动服务是否在跑
$driverRunning = $false
foreach ($svc in $services) {
    if ($svc.state -eq 'Running' -and $svc.name -match '(?i)(360rp|zhudongfangyu|360box|qhactivedefense|360sd)') {
        $driverRunning = $true
        break
    }
}

# ---------------------------------------------------------------- 5. 键名快照（只列键名）

$keySnapshot = @()
foreach ($branch in $branches) {
    $exists = $false
    try { $exists = Test-Path -LiteralPath $branch } catch { }

    $keyNames = @()
    $truncated = $false
    if ($exists) {
        try {
            $all = Get-ChildItem -LiteralPath $branch -Recurse -ErrorAction SilentlyContinue
            $count = 0
            foreach ($k in $all) {
                $count++
                if ($count -gt 500) { $truncated = $true; break }
                $keyNames += $k.Name
            }
        } catch { }
    }

    $keySnapshot += New-Object PSObject -Property @{
        branch    = $branch
        exists    = $exists
        keyCount  = $keyNames.Count
        truncated = $truncated
        keys      = $keyNames
    }
}

# ---------------------------------------------------------------- 汇总输出

$none = @()
if ($products.Count -eq 0) { $products = $none }

$result = New-Object PSObject -Property @{
    schema       = 1
    script       = 'tools/probe-360.ps1'
    readonly     = $true
    generatedAt  = $now
    purpose      = '核对 360 的信任区/自保护/服务键路径，供 OptimizeConfig 的 A/B/D 层使用'
    machine      = $machine
    products     = $products
    services     = $services
    startup      = New-Object PSObject -Property @{
        run            = $runEntries
        startupFolders = $startupFolders
        scheduledTasks = $scheduledTasks
    }
    selfProtection = New-Object PSObject -Property @{
        verdict        = $selfProtectionVerdict
        source         = $selfProtectionSource
        driverRunning  = $driverRunning
        candidates     = $selfProtectionCandidates
        note           = '候选值名待真机确认；verdict=unknown 表示没有读到已知开关，此时工具箱必须把状态显示为未知'
    }
    registryKeySnapshot = New-Object PSObject -Property @{
        note     = '只列键名，不读值内容'
        branches = $keySnapshot
    }
    nextSteps    = @(
        '1) 把 selfProtection.source 里的键路径填进 CoexistConfig.TrustKeyConfirmed',
        '2) 把 services 里 Start<>4 的服务名补进 StartupSuppressConfig.Services',
        '3) 把 products 里存在的分支作为 TrustKeyCandidates 的第一顺位',
        '4) 在 docs/06-M4-一键优化.md 的「v0.6 重置」章节记录取样结果与来源'
    )
}

$json = $result | ConvertTo-Json -Depth 8

if (-not (Test-Path -LiteralPath $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}
$outFile = Join-Path $OutDir 'probe-360.json'

# UTF-8 带 BOM：Excel / 记事本 / Win7 的 PowerShell 读中文都靠它
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
[System.IO.File]::WriteAllText($outFile, $json, $utf8Bom)

# ---------------------------------------------------------------- 控制台摘要

Write-Host ''
Write-Host '==== probe-360 ====' -ForegroundColor Cyan
Write-Host ('输出         : ' + $outFile)
Write-Host ('管理员       : ' + $isElevated)
Write-Host ('360 分支命中 : ' + (($products | Where-Object { $_.exists }).Count) + ' / ' + $products.Count)
Write-Host ('360 服务     : ' + $services.Count)
Write-Host ('Run 条目     : ' + $runEntries.Count)
Write-Host ('启动文件夹   : ' + $startupFolders.Count)
Write-Host ('计划任务     : ' + $scheduledTasks.Count)
Write-Host ('自保护       : ' + $selfProtectionVerdict + '  驱动在跑：' + $driverRunning)
Write-Host ''
Write-Host '注意：PowerShell 5.1 的 ConvertTo-Json 会把单元素集合写成标量，' -ForegroundColor DarkYellow
Write-Host '      只有一条服务/任务时字段不是数组，读 JSON 时按「对象或数组」两种形态兼容。' -ForegroundColor DarkYellow
Write-Host ''

exit 0
