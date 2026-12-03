# 银狼 · 以太工坊 —— Debug 构建
# 用法: .\tools\build.ps1 [-Configuration Debug|Release]

param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

$Root     = Split-Path -Parent $PSScriptRoot
$SdkRoot  = 'D:\dotnet-sdk6'
$Dotnet   = Join-Path $SdkRoot 'dotnet.exe'
$Project  = Join-Path $Root 'src\Aether.Shell\Aether.Shell.csproj'

if (-not (Test-Path $Dotnet)) {
    throw "找不到 .NET 6 SDK: $Dotnet`n请把 SDK 解压到 D:\dotnet-sdk6，或修改本脚本的 `$SdkRoot。"
}

$env:DOTNET_ROOT = $SdkRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

Write-Host "=== 构建 $Configuration ===" -ForegroundColor Cyan
Write-Host "SDK : $SdkRoot"
Write-Host "项目: $Project"
Write-Host ''

& $Dotnet build $Project -c $Configuration -v m
$code = $LASTEXITCODE

if ($code -eq 0) {
    $out = Join-Path $Root "src\Aether.Shell\bin\$Configuration\net6.0-windows"
    Write-Host ''
    Write-Host "构建成功 -> $out" -ForegroundColor Green
    $exe = Join-Path $out 'SWToolbox.exe'
    if (Test-Path $exe) {
        Write-Host "可执行文件: $exe"
    }
} else {
    Write-Host "构建失败，退出码 $code" -ForegroundColor Red
}

exit $code
