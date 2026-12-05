# 银狼 · 以太工坊 —— 主题漂移检查
#
# 规则：XAML 里不得出现裸颜色字面量（#RGB / #RRGGBB / #AARRGGBB）。
# 颜色只有一个真源：src/Aether.Shell/Themes/Colors.xaml。
#
# 为什么这条要写成脚本而不是靠人眼：
#   颜色字面量散进视图后，改主题就得全仓搜替换，漏一处就出现「一块没跟上」的补丁感。
#   而且这种漂移是渐进的 —— 每次只多一个 #2A2A3A，评审时根本注意不到。
#
# 用法：
#   .\tools\check-theme-drift.ps1            # 扫描，有命中则 exit 1
#   .\tools\check-theme-drift.ps1 -Verbose   # 连白名单命中一起列出来

[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot 在 param 默认值里拿不到（PowerShell 5.1 的限制），只能在脚本体里算
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

# 颜色真源：这里出现字面量是正确的
$allowedFiles = @(
    'Themes\Colors.xaml'
)

# 匹配 #RGB / #RRGGBB / #AARRGGBB，前后不能紧跟十六进制字符（避免误伤 #FF00FF00FF 这类）
$pattern = '(?<![0-9A-Fa-f])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})(?![0-9A-Fa-f])'

$searchRoots = @(
    (Join-Path $Root 'src')
) | Where-Object { Test-Path $_ }

if (-not $searchRoots) {
    Write-Host "找不到 src 目录：$Root" -ForegroundColor Red
    exit 1
}

$files = foreach ($r in $searchRoots) {
    Get-ChildItem -Path $r -Recurse -Filter *.xaml -File -ErrorAction SilentlyContinue
}

$violations = New-Object System.Collections.ArrayList
$scanned = 0
$allowedHits = 0

foreach ($f in $files) {
    $scanned++
    $rel = $f.FullName.Substring($Root.Length).TrimStart('\', '/')

    $isAllowed = $false
    foreach ($a in $allowedFiles) {
        if ($rel -like "*$a") { $isAllowed = $true; break }
    }

    $lineNo = 0
    foreach ($line in [System.IO.File]::ReadAllLines($f.FullName)) {
        $lineNo++
        $m = [regex]::Matches($line, $pattern)
        if ($m.Count -eq 0) { continue }

        foreach ($hit in $m) {
            if ($isAllowed) {
                $allowedHits++
                Write-Verbose "白名单 $rel`:$lineNo -> $($hit.Value)"
            } else {
                [void]$violations.Add([pscustomobject]@{
                    File  = $rel
                    Line  = $lineNo
                    Value = $hit.Value
                    Text  = $line.Trim()
                })
            }
        }
    }
}

if (-not $Quiet) {
    Write-Host ''
    Write-Host '主题漂移检查' -ForegroundColor Cyan
    Write-Host ('-' * 62)
    Write-Host ("扫描 XAML : {0} 个文件" -f $scanned)
    Write-Host ("颜色真源   : {0} 处字面量（允许）" -f $allowedHits)
}

if ($violations.Count -eq 0) {
    if (-not $Quiet) {
        Write-Host '未登记颜色字面量 : 0 处' -ForegroundColor Green
        Write-Host ''
        Write-Host '通过' -ForegroundColor Green
    }
    exit 0
}

if (-not $Quiet) {
    Write-Host ("未登记颜色字面量 : {0} 处" -f $violations.Count) -ForegroundColor Red
    Write-Host ''
}

foreach ($v in $violations) {
    Write-Host ("  {0}:{1}  {2}" -f $v.File, $v.Line, $v.Value) -ForegroundColor Red
    Write-Host ("      {0}" -f $v.Text) -ForegroundColor DarkGray
}

if (-not $Quiet) {
    Write-Host ''
    Write-Host '改法：把这些颜色加进 Themes/Colors.xaml 的 key，视图里引用 key。' -ForegroundColor Yellow
}

exit 1
