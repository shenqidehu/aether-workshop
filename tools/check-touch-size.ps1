# 银狼 · 以太工坊 —— 触控热区检查
#
# 目标机是希沃交互一体机的红外触摸屏（无精确指针），可点元素低于 44×44 DIP 就会点不中。
#
# 做法：启动 SWToolbox.exe，用 UI Automation 遍历视觉树，逐个量可点元素的 BoundingRectangle。
# 为什么必须运行时量：WPF 里元素的最终尺寸由模板、布局、DpiScale 共同决定，
# 静态读 XAML 只能看到写死的 Width/Height，看不到「被父容器压扁」和「模板里没有 MinHeight」这两种真实情况。
#
# 用法：
#   .\tools\check-touch-size.ps1                # 检查首页与每个导航页
#   .\tools\check-touch-size.ps1 -MinSize 44    # 改阈值
#   .\tools\check-touch-size.ps1 -KeepOpen      # 跑完不关进程（调试用）

[CmdletBinding()]
param(
    [string]$Root = '',
    [int]$MinSize = 44,
    [int]$StartupWaitMs = 2500,
    [switch]$KeepOpen,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$exe = Join-Path $Root 'src\Aether.Shell\bin\Debug\net6.0-windows\SWToolbox.exe'
if (-not (Test-Path $exe)) {
    Write-Host "找不到 $exe" -ForegroundColor Red
    Write-Host '先构建：dotnet build src\Aether.Shell\Aether.Shell.csproj -c Debug' -ForegroundColor Yellow
    exit 1
}

# 算得上「可点」的控件类型
$clickableTypes = @(
    'ControlType.Button',
    'ControlType.CheckBox',
    'ControlType.RadioButton',
    'ControlType.TabItem',
    'ControlType.ListItem',
    'ControlType.TreeItem',
    'ControlType.Slider',
    'ControlType.ComboBox',
    'ControlType.Edit',
    'ControlType.Hyperlink',
    'ControlType.MenuItem'
)

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Milliseconds $StartupWaitMs

$violations = New-Object System.Collections.ArrayList
$checked = 0
$pages = New-Object System.Collections.ArrayList

function Get-MainWindow {
    param($procId)
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
    for ($i = 0; $i -lt 20; $i++) {
        $w = $AE::RootElement.FindFirst($TS::Children, $cond)
        if ($w) { return $w }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function Measure-Page {
    param($win, [string]$pageName)

    [void]$pages.Add($pageName)
    $all = $win.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)

    foreach ($e in $all) {
        try {
            $ct = $e.Current.ControlType.ProgrammaticName
            if ($clickableTypes -notcontains $ct) { continue }

            $r = $e.Current.BoundingRectangle
            if ($r.IsEmpty) { continue }
            if ($r.Width -le 0 -or $r.Height -le 0) { continue }

            $script:checked++

            if ($r.Height -lt $MinSize -or $r.Width -lt $MinSize) {
                $name = $e.Current.Name
                if ([string]::IsNullOrWhiteSpace($name)) { $name = $e.Current.AutomationId }
                if ([string]::IsNullOrWhiteSpace($name)) { $name = '(无名)' }

                [void]$violations.Add([pscustomobject]@{
                    Page   = $pageName
                    Type   = ($ct -replace 'ControlType\.', '')
                    Name   = $name
                    Width  = [int]$r.Width
                    Height = [int]$r.Height
                })
            }
        } catch { }
    }
}

try {
    $win = Get-MainWindow -procId $proc.Id
    if (-not $win) {
        Write-Host '等不到主窗口，检查程序是否启动失败' -ForegroundColor Red
        exit 1
    }

    Measure-Page -win $win -pageName '首页'

    # 依次点导航项，把每个页面都量一遍
    $navCond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $navItems = $win.FindAll($TS::Descendants, $navCond)

    $navNames = @()
    foreach ($n in $navItems) {
        try { if ($n.Current.Name) { $navNames += $n.Current.Name } } catch { }
    }

    foreach ($navName in $navNames) {
        try {
            $target = $win.FindFirst($TS::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $navName)))
            if (-not $target) { continue }

            $sel = $target.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $sel.Select()
            Start-Sleep -Milliseconds 600

            Measure-Page -win $win -pageName $navName
        } catch { }
    }
}
finally {
    if (-not $KeepOpen) {
        try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
    }
}

if (-not $Quiet) {
    Write-Host ''
    Write-Host '触控热区检查' -ForegroundColor Cyan
    Write-Host ('-' * 62)
    Write-Host ("阈值       : {0}×{0} DIP" -f $MinSize)
    Write-Host ("已量页面   : {0}" -f (($pages | Select-Object -Unique) -join ' / '))
    Write-Host ("可点元素   : {0} 个" -f $checked)
}

if ($violations.Count -eq 0) {
    if (-not $Quiet) {
        Write-Host '低于阈值的元素 : 0 个' -ForegroundColor Green
        Write-Host ''
        Write-Host '通过' -ForegroundColor Green
    }
    exit 0
}

if (-not $Quiet) {
    Write-Host ("低于阈值的元素 : {0} 个" -f $violations.Count) -ForegroundColor Red
    Write-Host ''
    Write-Host ("  {0,-14} {1,-12} {2,-22} {3}" -f '页面', '类型', '名称', '尺寸') -ForegroundColor Yellow
}

foreach ($v in $violations) {
    Write-Host ("  {0,-14} {1,-12} {2,-22} {3}×{4}" -f $v.Page, $v.Type, $v.Name, $v.Width, $v.Height) -ForegroundColor Red
}

if (-not $Quiet) {
    Write-Host ''
    Write-Host '改法：给模板加 MinHeight/MinWidth，或把热区提到 Size.Hit（44 DIP）令牌。' -ForegroundColor Yellow
}

exit 1
