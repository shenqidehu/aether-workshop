<#
.SYNOPSIS
    生成（或校验）modules\README.md 的「内置指令」表。

.DESCRIPTION
    指令表不再手写。数据源只有三处，全部在代码里：
      · ActionRegistry   有哪些指令（27 条）
      · Permissions      每条要什么权限
      · ActionCatalog    每条的分组 / 主要参数 / 说明

    本脚本是 ActionTableGenerator 的薄壳：真正生成与比对逻辑在
    Aether.Core.Execution.ActionTableGenerator 里，自测的 ActionTable 断言
    用的是同一个方法，所以「脚本生成 = 自测校验」不会两处漂移。

    只替换 README 里两行标记之间的内容：
      <!-- BEGIN:action-table ... -->
      <!-- END:action-table -->

.PARAMETER RepoRoot
    仓库根。默认是本脚本所在目录的上一级。

.PARAMETER Check
    只校验不写入。表与代码不一致时退出码 1（可接 CI）。

.PARAMETER Build
    强制先构建 Aether.SelfTest（改了 ActionCatalog 之后用）。

.EXAMPLE
    .\tools\gen-action-table.ps1

.EXAMPLE
    .\tools\gen-action-table.ps1 -Check

.NOTES
    本文件必须保存为 UTF-8 带 BOM。
#>

[CmdletBinding()]
param(
    [string]$RepoRoot,
    [switch]$Check,
    [switch]$Build
)

$ErrorActionPreference = 'Stop'

if (-not $RepoRoot -or $RepoRoot.Trim().Length -eq 0) {
    $RepoRoot = Split-Path -Parent $PSScriptRoot
}

$readme = Join-Path $RepoRoot 'modules\README.md'
$proj   = Join-Path $RepoRoot 'tools\Aether.SelfTest\Aether.SelfTest.csproj'
$exe    = Join-Path $RepoRoot 'tools\Aether.SelfTest\bin\Debug\net6.0-windows\Aether.SelfTest.exe'

if (-not (Test-Path -LiteralPath $readme)) {
    Write-Host ('找不到 ' + $readme) -ForegroundColor Red
    exit 2
}

function Get-Dotnet {
    $candidates = @(
        'D:\dotnet-sdk6\dotnet.exe',
        (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
        'dotnet'
    )
    foreach ($c in $candidates) {
        if ($c -eq 'dotnet') { return $c }
        if (Test-Path -LiteralPath $c) { return $c }
    }
    return 'dotnet'
}

$dotnet = Get-Dotnet

if ($Build -or -not (Test-Path -LiteralPath $exe)) {
    Write-Host '>> 构建 Aether.SelfTest …'
    if (-not $env:DOTNET_ROOT -and (Test-Path -LiteralPath 'D:\dotnet-sdk6')) {
        $env:DOTNET_ROOT = 'D:\dotnet-sdk6'
    }
    & $dotnet build $proj -c Debug -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Host '构建失败，未生成指令表' -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

if ($Check) {
    & $exe --check-action-table $readme
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        Write-Host '表已漂移：跑 .\tools\gen-action-table.ps1（不带 -Check）重新生成' -ForegroundColor Yellow
    }
    exit $code
}

& $exe --gen-action-table $readme
$code = $LASTEXITCODE
if ($code -eq 0) {
    Write-Host ('已更新：' + $readme) -ForegroundColor Green
}
exit $code
