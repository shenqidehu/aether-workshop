# 银狼 · 以太工坊 —— Release 发布（self-contained + ReadyToRun）
#
# 产出目录可直接整份拷到目标机的 D 盘运行，不需要装 .NET。
#
# ⚠️ 三条禁令（见 docs/03-总体设计方案-v3.md §3.6）：
#    ❌ InvariantGlobalization=true  → WPF 字体缓存崩溃
#    ❌ PublishTrimmed               → WPF 官方禁用，NETSDK1168
#    ❌ PublishSingleFile            → 解压到 %TEMP%，还原环境每次冷启动重解压
#
# 本地与 GitHub Actions 共用同一份脚本，避免两条构建路径漂移。
#
#   .\tools\publish.ps1                          # 本地默认：publish\win-x64
#   .\tools\publish.ps1 -Zip                      # 顺带产出 zip + sha256
#   .\tools\publish.ps1 -SdkRoot C:\dotnet-sdk6   # 指定 SDK
#   .\tools\publish.ps1 -Version 0.4.2 -Zip       # 覆盖版本号（CI 用 tag 驱动时）

param(
    [string]$Output  = '',
    [string]$Rid     = 'win-x64',
    [string]$SdkRoot = '',
    [string]$Version = '',
    [switch]$Zip,
    [switch]$NoSmokeCheck
)

$ErrorActionPreference = 'Stop'

$Root    = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src\Aether.Shell\Aether.Shell.csproj'

if (-not $Output) {
    $Output = Join-Path $Root "publish\$Rid"
}

# ---------------------------------------------------------------------------
# 定位 dotnet —— 顺序：显式参数 → DOTNET_ROOT → 本地绿色 SDK → PATH
# 本地开发机用 D:\dotnet-sdk6 的绿色包；GitHub Actions runner 走 PATH 里装的 SDK。
# ---------------------------------------------------------------------------
function Resolve-Dotnet {
    param([string]$Explicit)

    if ($Explicit) {
        $exe = Join-Path $Explicit 'dotnet.exe'
        if (Test-Path $exe) { return @{ Root = $Explicit; Exe = $exe } }
        throw "指定的 SdkRoot 下找不到 dotnet.exe: $exe"
    }

    if ($env:DOTNET_ROOT) {
        $exe = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
        if (Test-Path $exe) { return @{ Root = $env:DOTNET_ROOT; Exe = $exe } }
    }

    $local = 'D:\dotnet-sdk6'
    if (Test-Path (Join-Path $local 'dotnet.exe')) {
        return @{ Root = $local; Exe = (Join-Path $local 'dotnet.exe') }
    }

    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        return @{ Root = (Split-Path -Parent $cmd.Source); Exe = $cmd.Source }
    }

    throw '找不到 .NET SDK。请用 -SdkRoot 指定，或把 dotnet 放进 PATH。'
}

$dotnet = Resolve-Dotnet -Explicit $SdkRoot

$env:DOTNET_ROOT                = $dotnet.Root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO              = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

Write-Host "dotnet : $($dotnet.Exe)" -ForegroundColor DarkGray
Write-Host ((& $dotnet.Exe --version) -join '') -ForegroundColor DarkGray

# ---------------------------------------------------------------------------
# 版本号
# ---------------------------------------------------------------------------
$declaredVersion = ([xml](Get-Content $Project -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
$declaredVersion = "$declaredVersion".Trim()

$publishArgs = @()
if ($Version) {
    Write-Host "版本覆盖: csproj=$declaredVersion → 命令行=$Version" -ForegroundColor Yellow
    $publishArgs += "-p:Version=$Version"
    $publishArgs += "-p:FileVersion=$Version.0"
    $publishArgs += "-p:AssemblyVersion=$Version.0"
    $effectiveVersion = $Version
} else {
    $effectiveVersion = $declaredVersion
}
Write-Host "版本: $effectiveVersion" -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# 清理 + 发布
# ---------------------------------------------------------------------------
if (Test-Path $Output) {
    Write-Host "清理旧产物: $Output"
    Remove-Item $Output -Recurse -Force
}

Write-Host "=== 发布 self-contained / ReadyToRun / $Rid ===" -ForegroundColor Cyan

& $dotnet.Exe publish $Project `
    -c Release `
    -r $Rid `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=none `
    @publishArgs `
    -o $Output

if ($LASTEXITCODE -ne 0) {
    Write-Host "发布失败" -ForegroundColor Red
    exit $LASTEXITCODE
}

# ---- 拷贝外置内容 ----
# csproj 里的 None 项已经会把 modules\ 带进 publish 输出；
# 这里再补一次是为了防止某些配置下没带全，所以用 "$Modules\*" 而不是目录本身
# —— 后者会在目标已存在时创建 modules\modules\。
$Modules = Join-Path $Root 'modules'
if (Test-Path $Modules) {
    $destModules = Join-Path $Output 'modules'
    if (-not (Test-Path $destModules)) { New-Item -ItemType Directory -Path $destModules -Force | Out-Null }
    Copy-Item "$Modules\*" $destModules -Recurse -Force
}

# ---- 统计 ----
$files = Get-ChildItem $Output -Recurse -File
$sum = ($files | Measure-Object Length -Sum).Sum

Write-Host ''
Write-Host "发布完成 -> $Output" -ForegroundColor Green
Write-Host ("体积: {0:N1} MB / {1} 文件" -f ($sum / 1MB), $files.Count)

# ---- 冒烟检查 ----
if (-not $NoSmokeCheck) {
    $must = @('SWToolbox.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
              'PresentationFramework.dll', 'wpfgfx_cor3.dll',
              'Aether.Core.dll', 'Aether.Foundation.dll', 'modules\desktop-beautify\protocol.json')
    $missing = @()
    foreach ($m in $must) {
        if (-not (Test-Path (Join-Path $Output $m))) { $missing += $m }
    }

    if ($missing.Count -gt 0) {
        Write-Host ("缺少关键文件: " + ($missing -join ', ')) -ForegroundColor Red
        exit 1
    }
    Write-Host '关键文件检查: 全部就位' -ForegroundColor Green

    # data\ 绝不能进发布包 —— 那是目标机 D 盘上的运行态数据
    if (Test-Path (Join-Path $Output 'data')) {
        Write-Host '发布目录里混进了 data\，已删除（运行态数据不随包分发）' -ForegroundColor Yellow
        Remove-Item (Join-Path $Output 'data') -Recurse -Force
    }
}

# ---------------------------------------------------------------------------
# 打包：zip 内带一层外层目录，解压即得一个完整文件夹
# ---------------------------------------------------------------------------
if ($Zip) {
    # win-x64 → win7-x64，与既有发布包命名保持一致
    $ridLabel  = $Rid -replace '^win-', ''
    $baseName  = "aether-workshop-v$effectiveVersion-win7-$ridLabel"
    $publishDir = Join-Path $Root 'publish'
    if (-not (Test-Path $publishDir)) { New-Item -ItemType Directory -Path $publishDir -Force | Out-Null }

    $zipPath = Join-Path $publishDir "$baseName.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    Write-Host "=== 打包 $zipPath ===" -ForegroundColor Cyan
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $outPrefix = (Resolve-Path $Output).Path.TrimEnd('\')
        foreach ($f in (Get-ChildItem $Output -Recurse -File)) {
            $rel = $f.FullName.Substring($outPrefix.Length).TrimStart('\')
            $entry = $baseName + '/' + ($rel -replace '\\', '/')
            $e = $archive.CreateEntry($entry, [System.IO.Compression.CompressionLevel]::Optimal)
            $e.LastWriteTime = $f.LastWriteTime
            $in = [System.IO.File]::OpenRead($f.FullName)
            try {
                $os = $e.Open()
                try { $in.CopyTo($os, 81920) } finally { $os.Dispose() }
            } finally { $in.Dispose() }
        }
    } finally {
        $archive.Dispose()
    }

    $zipInfo  = Get-Item $zipPath
    $hash     = (Get-FileHash $zipPath -Algorithm SHA256).Hash
    $shaPath  = "$zipPath.sha256"
    [System.IO.File]::WriteAllText($shaPath, "$hash  $baseName.zip`r`n", (New-Object System.Text.UTF8Encoding($false)))

    Write-Host ("打包完成: {0:N2} MB" -f ($zipInfo.Length / 1MB)) -ForegroundColor Green
    Write-Host "SHA256 : $hash"
    Write-Host "校验文件: $shaPath"

    Write-Host "RELEASE_ZIP=$zipPath"
    Write-Host "RELEASE_SHA256=$hash"
}

# ---------------------------------------------------------------------------
# 同步 updates.json（v0.6 W6b · 协议包与更新器）
#   · shell.latest / shell.url 跟本次版本的包名走
#   · 只有 -Zip 时才回填 sha256 / size；没打包就保留原值，不能把占位符冲成空
#   · protocols[].latest 与 modules\<id>\protocol.json 的 version 对齐
#   ⚠️ 必须写 UTF-8 无 BOM：这份清单由 System.Text.Json 直接解析，BOM 会让解析抛异常
# ---------------------------------------------------------------------------
$updatesPath = Join-Path $Root 'updates.json'
if (Test-Path $updatesPath) {
    try {
        $manifest = Get-Content $updatesPath -Raw -Encoding UTF8 | ConvertFrom-Json

        $ridLabel2 = $Rid -replace '^win-', ''
        $zipName   = "aether-workshop-v$effectiveVersion-win7-$ridLabel2.zip"

        if ($manifest.shell) {
            $manifest.shell.latest = $effectiveVersion
            $manifest.shell.url = "https://github.com/shenqidehu/aether-workshop/releases/download/v$effectiveVersion/$zipName"
            if ($Zip -and $hash) {
                $manifest.shell.sha256 = $hash
                $manifest.shell.size   = $zipInfo.Length
            }
        }

        foreach ($p in $manifest.protocols) {
            if (-not $p.id) { continue }
            $mf = Join-Path $Root ("modules\{0}\protocol.json" -f $p.id)
            if (Test-Path $mf) {
                $mv = (Get-Content $mf -Raw -Encoding UTF8 | ConvertFrom-Json).version
                if ($mv) { $p.latest = "$mv" }
            }
        }

        $json = $manifest | ConvertTo-Json -Depth 10
        [System.IO.File]::WriteAllText($updatesPath, $json + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
        Write-Host "updates.json 已同步 -> latest=$effectiveVersion  sha256=$($manifest.shell.sha256)  size=$($manifest.shell.size)" -ForegroundColor Green
    }
    catch {
        Write-Host "updates.json 同步失败（发布包已生成，手工补这个文件即可）: $_" -ForegroundColor Yellow
    }
}
