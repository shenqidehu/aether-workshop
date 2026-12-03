# 银狼 · 以太工坊 —— Release 发布（self-contained + ReadyToRun）
#
# 产出目录可直接整份拷到目标机的 D 盘运行，不需要装 .NET。
#
# ⚠️ 三条禁令（见 docs/03-总体设计方案-v3.md §3.6）：
#    ❌ InvariantGlobalization=true  → WPF 字体缓存崩溃
#    ❌ PublishTrimmed               → WPF 官方禁用，NETSDK1168
#    ❌ PublishSingleFile            → 解压到 %TEMP%，还原环境每次冷启动重解压

param(
    [string]$Output = '',
    [string]$Rid    = 'win-x64'
)

$ErrorActionPreference = 'Stop'

$Root    = Split-Path -Parent $PSScriptRoot
$SdkRoot = 'D:\dotnet-sdk6'
$Dotnet  = Join-Path $SdkRoot 'dotnet.exe'
$Project = Join-Path $Root 'src\Aether.Shell\Aether.Shell.csproj'

if (-not $Output) {
    $Output = Join-Path $Root "publish\$Rid"
}

if (-not (Test-Path $Dotnet)) {
    throw "找不到 .NET 6 SDK: $Dotnet"
}

$env:DOTNET_ROOT = $SdkRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

if (Test-Path $Output) {
    Write-Host "清理旧产物: $Output"
    Remove-Item $Output -Recurse -Force
}

Write-Host "=== 发布 self-contained / ReadyToRun / $Rid ===" -ForegroundColor Cyan

& $Dotnet publish $Project `
    -c Release `
    -r $Rid `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=none `
    -o $Output

if ($LASTEXITCODE -ne 0) {
    Write-Host "发布失败" -ForegroundColor Red
    exit $LASTEXITCODE
}

# ---- 拷贝外置内容 ----
$Modules = Join-Path $Root 'modules'
if (Test-Path $Modules) {
    Copy-Item $Modules (Join-Path $Output 'modules') -Recurse -Force
}

# ---- 统计 ----
$files = Get-ChildItem $Output -Recurse -File
$sum = ($files | Measure-Object Length -Sum).Sum

Write-Host ''
Write-Host "发布完成 -> $Output" -ForegroundColor Green
Write-Host ("体积: {0:N1} MB / {1} 文件" -f ($sum / 1MB), $files.Count)

# ---- 冒烟检查 ----
$must = @('SWToolbox.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
          'PresentationFramework.dll', 'wpfgfx_cor3.dll', 'Aether.Core.dll', 'Aether.Foundation.dll')
$missing = @()
foreach ($m in $must) {
    if (-not (Test-Path (Join-Path $Output $m))) { $missing += $m }
}

if ($missing.Count -gt 0) {
    Write-Host ("缺少关键文件: " + ($missing -join ', ')) -ForegroundColor Red
    exit 1
}
Write-Host '关键文件检查: 全部就位' -ForegroundColor Green
