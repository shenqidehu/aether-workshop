# ============================================================
#  银狼 · 以太工坊 —— 仓库资源生成
#
#  生成壁纸与图标的初始素材，并写出 manifest.json。
#  这些文件进 git，目标机通过 GitHub 拉取。
#
#  重新运行会覆盖同名文件。改了配色或数量直接再跑一次即可。
# ============================================================

param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [switch]$SkipWallpapers,
    [switch]$SkipIcons
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$W = 1920
$H = 1080

function Hex([string]$s) {
    $s = $s.TrimStart('#')
    return [System.Drawing.Color]::FromArgb(
        [Convert]::ToInt32($s.Substring(0, 2), 16),
        [Convert]::ToInt32($s.Substring(2, 2), 16),
        [Convert]::ToInt32($s.Substring(4, 2), 16))
}

function WithAlpha([System.Drawing.Color]$c, [int]$a) {
    return [System.Drawing.Color]::FromArgb($a, $c.R, $c.G, $c.B)
}

function Get-JpegCodec {
    foreach ($c in [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()) {
        if ($c.FormatID -eq [System.Drawing.Imaging.ImageFormat]::Jpeg.Guid) { return $c }
    }
    return $null
}

$jpegCodec = Get-JpegCodec

# ------------------------------------------------------------ 壁纸

function New-Wallpaper {
    param(
        [string]$Path,
        [string]$Top,
        [string]$Bottom,
        [string]$Accent,
        [int]$Seed,
        [switch]$Light
    )

    $rand = New-Object System.Random($Seed)
    $bmp = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $cTop = Hex $Top
    $cBottom = Hex $Bottom
    $cAccent = Hex $Accent

    $rect = [System.Drawing.Rectangle]::new(0, 0, $W, $H)

    # 1) 主渐变
    $lg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $cTop, $cBottom, 60.0)
    $g.FillRectangle($lg, $rect)
    $lg.Dispose()

    # 2) 两团径向光晕
    foreach ($i in 0..1) {
        $cx = $rand.Next(200, $W - 200)
        $cy = $rand.Next(150, $H - 150)
        $r = $rand.Next(360, 620)

        $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
        $gp.AddEllipse($cx - $r, $cy - $r, $r * 2, $r * 2)

        $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($gp)
        $pgb.CenterPoint = [System.Drawing.PointF]::new($cx, $cy)
        $a = if ($Light) { 70 } else { 110 }
        $pgb.CenterColor = WithAlpha $cAccent $a
        $pgb.SurroundColors = @((WithAlpha $cAccent 0))
        $g.FillPath($pgb, $gp)

        $pgb.Dispose()
        $gp.Dispose()
    }

    # 3) 细网格
    $gridAlpha = if ($Light) { 18 } else { 14 }
    $gridPen = New-Object System.Drawing.Pen((WithAlpha ([System.Drawing.Color]::White) $gridAlpha), 1.0)
    for ($x = 0; $x -le $W; $x += 80) { $g.DrawLine($gridPen, $x, 0, $x, $H) }
    for ($y = 0; $y -le $H; $y += 80) { $g.DrawLine($gridPen, 0, $y, $W, $y) }
    $gridPen.Dispose()

    # 4) 同心圆环
    $ringCount = $rand.Next(3, 6)
    $rcx = $rand.Next(300, $W - 300)
    $rcy = $rand.Next(250, $H - 250)
    for ($i = 0; $i -lt $ringCount; $i++) {
        $r = 90 + $i * $rand.Next(70, 130)
        $alpha = [Math]::Max(10, 46 - $i * 7)
        $pen = New-Object System.Drawing.Pen((WithAlpha $cAccent $alpha), (2.0 - $i * 0.2))
        $g.DrawEllipse($pen, $rcx - $r, $rcy - $r, $r * 2, $r * 2)
        $pen.Dispose()
    }

    # 5) 一道对角高光
    $hiAlpha = if ($Light) { 26 } else { 16 }
    $hiPen = New-Object System.Drawing.Pen((WithAlpha ([System.Drawing.Color]::White) $hiAlpha), 220.0)
    $g.DrawLine($hiPen, -300, $H + 300, $W + 300, -300)
    $hiPen.Dispose()

    # 6) 星点
    for ($i = 0; $i -lt 260; $i++) {
        $px = $rand.Next(0, $W)
        $py = $rand.Next(0, $H)
        $sz = $rand.Next(1, 3)
        $alpha = $rand.Next(30, 120)
        $sb = New-Object System.Drawing.SolidBrush((WithAlpha ([System.Drawing.Color]::White) $alpha))
        $g.FillEllipse($sb, $px, $py, $sz, $sz)
        $sb.Dispose()
    }

    # 7) 四角暗角
    $vignette = New-Object System.Drawing.Drawing2D.GraphicsPath
    $vignette.AddEllipse(-$W * 0.25, -$H * 0.35, $W * 1.5, $H * 1.7)
    $vgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($vignette)
    $vgb.CenterColor = [System.Drawing.Color]::FromArgb(0, 0, 0, 0)
    $vgb.SurroundColors = @([System.Drawing.Color]::FromArgb(120, 0, 0, 0))
    $g.FillRectangle([System.Drawing.Brushes]::Transparent, $rect)
    $g.FillPath($vgb, $vignette)
    $vgb.Dispose()
    $vignette.Dispose()

    $g.Dispose()

    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    if ($jpegCodec) {
        $ps = New-Object System.Drawing.Imaging.EncoderParameters(1)
        $ps.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter(
            [System.Drawing.Imaging.Encoder]::Quality, 90L)
        $bmp.Save($Path, $jpegCodec, $ps)
        $ps.Dispose()
    } else {
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    }

    $bmp.Dispose()
}

# 名称 / 上色 / 下色 / 强调色 / 浅色
$wallpaperSpecs = @(
    @{ Id = 'wp-01'; Name = '以太紫';     Tags = @('暗色','抽象');   Top = '#1A0B2E'; Bottom = '#0A0A10'; Accent = '#A855F7'; Light = $false },
    @{ Id = 'wp-02'; Name = '深空青';     Tags = @('暗色','科技');   Top = '#04202B'; Bottom = '#060A12'; Accent = '#22D3EE'; Light = $false },
    @{ Id = 'wp-03'; Name = '霓虹粉';     Tags = @('暗色','霓虹');   Top = '#2A0A1E'; Bottom = '#0A0A10'; Accent = '#F472B6'; Light = $false },
    @{ Id = 'wp-04'; Name = '幽蓝';       Tags = @('暗色','极简');   Top = '#0B1733'; Bottom = '#05070E'; Accent = '#3B82F6'; Light = $false },
    @{ Id = 'wp-05'; Name = '熔金';       Tags = @('暖色','暗色');   Top = '#2B1606'; Bottom = '#0C0805'; Accent = '#F59E0B'; Light = $false },
    @{ Id = 'wp-06'; Name = '苔绿';       Tags = @('暗色','自然');   Top = '#08211A'; Bottom = '#050C0A'; Accent = '#34D399'; Light = $false },
    @{ Id = 'wp-07'; Name = '暮光';       Tags = @('暗色','渐变');   Top = '#251040'; Bottom = '#0D0618'; Accent = '#8B5CF6'; Light = $false },
    @{ Id = 'wp-08'; Name = '玄墨';       Tags = @('暗色','极简');   Top = '#141418'; Bottom = '#08080A'; Accent = '#6B7280'; Light = $false },
    @{ Id = 'wp-09'; Name = '绯红';       Tags = @('暗色','强烈');   Top = '#2C0A12'; Bottom = '#0A0507'; Accent = '#EF4444'; Light = $false },
    @{ Id = 'wp-10'; Name = '霜白';       Tags = @('浅色','极简');   Top = '#E8ECF4'; Bottom = '#C3CCDD'; Accent = '#7C3AED'; Light = $true  },
    @{ Id = 'wp-11'; Name = '晨曦';       Tags = @('浅色','暖色');   Top = '#FDF2E3'; Bottom = '#E4D2BC'; Accent = '#F59E0B'; Light = $true  },
    @{ Id = 'wp-12'; Name = '雾青';       Tags = @('浅色','冷色');   Top = '#E3F2F5'; Bottom = '#BED9E0'; Accent = '#0891B2'; Light = $true  }
)

# ------------------------------------------------------------ 图标

function New-IconPng {
    param(
        [string]$Path,
        [string]$ColorA,
        [string]$ColorB,
        [string]$Shape
    )

    $Side = 512
    $bmp = New-Object System.Drawing.Bitmap($Side, $Side, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $cA = Hex $ColorA
    $cB = Hex $ColorB

    # 圆角底板
    $pad = 28
    $size = $Side - $pad * 2
    $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 96
    $gp.AddArc($pad, $pad, $r, $r, 180, 90)
    $gp.AddArc($pad + $size - $r, $pad, $r, $r, 270, 90)
    $gp.AddArc($pad + $size - $r, $pad + $size - $r, $r, $r, 0, 90)
    $gp.AddArc($pad, $pad + $size - $r, $r, $r, 90, 90)
    $gp.CloseFigure()

    $lg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        ([System.Drawing.Rectangle]::new($pad, $pad, $size, $size)), $cA, $cB, 45.0)
    $g.FillPath($lg, $gp)
    $lg.Dispose()
    $gp.Dispose()

    # 前景图形（白色描边/填充）
    $white = [System.Drawing.Color]::FromArgb(240, 255, 255, 255)
    $pen = New-Object System.Drawing.Pen($white, 22.0)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $brush = New-Object System.Drawing.SolidBrush($white)

    $cx = $Side / 2
    $cy = $Side / 2

    switch ($Shape) {
        'ring' {
            $g.DrawEllipse($pen, $cx - 110, $cy - 110, 220, 220)
            $g.FillEllipse($brush, $cx - 46, $cy - 46, 92, 92)
        }
        'triangle' {
            $pts = @(
                ([System.Drawing.PointF]::new($cx, $cy - 130)),
                ([System.Drawing.PointF]::new($cx + 118, $cy + 86)),
                ([System.Drawing.PointF]::new($cx - 118, $cy + 86))
            )
            $g.FillPolygon($brush, $pts)
        }
        'folder' {
            $g.FillRectangle($brush, $cx - 130, $cy - 30, 260, 150)
            $g.FillRectangle($brush, $cx - 130, $cy - 90, 110, 70)
        }
        'gamepad' {
            $g.FillEllipse($brush, $cx - 150, $cy - 60, 120, 120)
            $g.FillEllipse($brush, $cx + 30, $cy - 60, 120, 120)
            $g.FillRectangle($brush, $cx - 90, $cy - 20, 180, 40)
        }
        'note' {
            $g.FillEllipse($brush, $cx - 110, $cy + 30, 110, 90)
            $g.FillRectangle($brush, $cx - 10, $cy - 130, 24, 180)
            $g.FillRectangle($brush, $cx - 10, $cy - 130, 90, 22)
        }
        'code' {
            $g.DrawLine($pen, $cx - 40, $cy - 90, $cx - 130, $cy)
            $g.DrawLine($pen, $cx - 130, $cy, $cx - 40, $cy + 90)
            $g.DrawLine($pen, $cx + 40, $cy - 90, $cx + 130, $cy)
            $g.DrawLine($pen, $cx + 130, $cy, $cx + 40, $cy + 90)
        }
        'gear' {
            $g.FillEllipse($brush, $cx - 100, $cy - 100, 200, 200)
            $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 30, 30, 46))
            $g.FillEllipse($bg, $cx - 44, $cy - 44, 88, 88)
            $bg.Dispose()
        }
        'star' {
            $pts = New-Object 'System.Drawing.PointF[]' 10
            for ($i = 0; $i -lt 10; $i++) {
                $ang = [Math]::PI / 2 + $i * [Math]::PI / 5
                $rad = if ($i % 2 -eq 0) { 135 } else { 58 }
                $pts[$i] = [System.Drawing.PointF]::new(
                    ($cx + $rad * [Math]::Cos($ang)),
                    ($cy - $rad * [Math]::Sin($ang)))
            }
            $g.FillPolygon($brush, $pts)
        }
        default {
            $g.FillEllipse($brush, $cx - 90, $cy - 90, 180, 180)
        }
    }

    $pen.Dispose()
    $brush.Dispose()
    $g.Dispose()

    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$iconSpecs = @(
    @{ Id = 'ic-browser'; Name = '浏览器';   Tags = @('常用');   A = '#F97316'; B = '#EA580C'; Shape = 'ring' },
    @{ Id = 'ic-media';   Name = '播放器';   Tags = @('常用');   A = '#F59E0B'; B = '#D97706'; Shape = 'triangle' },
    @{ Id = 'ic-folder';  Name = '文件夹';   Tags = @('系统');   A = '#3B82F6'; B = '#1D4ED8'; Shape = 'folder' },
    @{ Id = 'ic-game';    Name = '游戏';     Tags = @('娱乐');   A = '#8B5CF6'; B = '#6D28D9'; Shape = 'gamepad' },
    @{ Id = 'ic-music';   Name = '音乐';     Tags = @('娱乐');   A = '#EC4899'; B = '#BE185D'; Shape = 'note' },
    @{ Id = 'ic-code';    Name = '开发';     Tags = @('工具');   A = '#22D3EE'; B = '#0891B2'; Shape = 'code' },
    @{ Id = 'ic-settings';Name = '设置';     Tags = @('系统');   A = '#6B7280'; B = '#374151'; Shape = 'gear' },
    @{ Id = 'ic-star';    Name = '收藏';     Tags = @('常用');   A = '#FBBF24'; B = '#D97706'; Shape = 'star' }
)

# ------------------------------------------------------------ 生成

$wpDir = Join-Path $Root 'assets\wallpapers'
$wpImg = Join-Path $wpDir 'images'
$icDir = Join-Path $Root 'assets\icons'
$icImg = Join-Path $icDir 'images'

if (-not $SkipWallpapers) {
    Write-Host '生成壁纸…'
    $items = @()
    $seed = 1000
    foreach ($s in $wallpaperSpecs) {
        $seed++
        $file = "images/$($s.Id).jpg"
        $out = Join-Path $wpDir $file
        New-Wallpaper -Path $out -Top $s.Top -Bottom $s.Bottom -Accent $s.Accent -Seed $seed -Light:([bool]$s.Light)

        $fi = Get-Item $out
        $hash = (Get-FileHash $out -Algorithm SHA256).Hash.ToLower()
        $items += [ordered]@{
            id     = $s.Id
            name   = $s.Name
            file   = $file
            width  = $W
            height = $H
            size   = $fi.Length
            sha256 = $hash
            tags   = $s.Tags
            note   = ''
        }
        Write-Host ("  {0}  {1}  {2:N0} KB" -f $s.Id, $s.Name, ($fi.Length / 1KB))
    }

    $manifest = [ordered]@{
        version = 1
        updated = (Get-Date -Format 'yyyy-MM-dd')
        items   = $items
    }
    # 必须无 BOM：目标机按原始字节做 UTF-8 解码，BOM 会让 System.Text.Json 解析失败
    $json = $manifest | ConvertTo-Json -Depth 6
    [System.IO.File]::WriteAllText((Join-Path $wpDir 'manifest.json'), $json,
        (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  写入 assets/wallpapers/manifest.json（$($items.Count) 项）"
}

if (-not $SkipIcons) {
    Write-Host '生成图标…'
    $items = @()
    foreach ($s in $iconSpecs) {
        $file = "images/$($s.Id).png"
        $out = Join-Path $icDir $file
        New-IconPng -Path $out -ColorA $s.A -ColorB $s.B -Shape $s.Shape

        $fi = Get-Item $out
        $hash = (Get-FileHash $out -Algorithm SHA256).Hash.ToLower()
        $items += [ordered]@{
            id     = $s.Id
            name   = $s.Name
            file   = $file
            width  = 512
            height = 512
            size   = $fi.Length
            sha256 = $hash
            tags   = $s.Tags
            note   = ''
        }
        Write-Host ("  {0}  {1}  {2:N0} KB" -f $s.Id, $s.Name, ($fi.Length / 1KB))
    }

    $manifest = [ordered]@{
        version = 1
        updated = (Get-Date -Format 'yyyy-MM-dd')
        items   = $items
    }
    $json = $manifest | ConvertTo-Json -Depth 6
    [System.IO.File]::WriteAllText((Join-Path $icDir 'manifest.json'), $json,
        (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  写入 assets/icons/manifest.json（$($items.Count) 项）"
}

Write-Host ''
Write-Host '完成。'
