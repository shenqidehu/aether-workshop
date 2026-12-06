<#
.SYNOPSIS
    生成一个新的协议模块骨架（声明式或原生），生成后可直接构建。

.DESCRIPTION
    声明式（declarative）：protocol.json + actions.json，零 C# 代码，重启工具箱即生效。
    原生（native）：protocol.json + csproj + Protocol.cs，需要 WPF 界面时加 -WithView。

    生成物落在 modules\<id>\ 下；原生模块的 dll 也直接输出到该目录，
    与内置模块 desktop-beautify / one-click-optimize 的做法一致。

.EXAMPLE
    .\tools\new-protocol.ps1 -Id my-bundle -Name "我的合集" -Kind declarative

.EXAMPLE
    .\tools\new-protocol.ps1 -Id my-tool -Name "我的工具" -Kind native -WithView -Build
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-z][a-z0-9-]{1,39}$')]
    [string]$Id,

    [Parameter(Mandatory = $true)]
    [string]$Name,

    [string]$Subtitle = '新建协议',

    [ValidateSet('declarative', 'native')]
    [string]$Kind = 'declarative',

    [string]$Icon = '◇',

    [string]$Accent = '#A855F7',

    [int]$Order = 50,

    [switch]$WithView,

    [switch]$Build,

    [switch]$Force,

    [string]$SdkRoot
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------- 定位仓库根

if (-not $SdkRoot) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $SdkRoot = Split-Path -Parent $here
}
$SdkRoot = (Resolve-Path $SdkRoot).Path

$modulesDir = Join-Path $SdkRoot 'modules'

# ---------------------------------------------------------------- 命名推导

# my-bundle -> MyBundle
$pascal = ($Id -split '-' | ForEach-Object {
    if ($_.Length -gt 0) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } else { '' }
}) -join ''
$nsName      = "Aether.Protocols.$pascal"
$asmName     = "Aether.Protocol.$pascal"
$dllName     = "$asmName.dll"
$viewNs      = "$nsName.Views"
$viewType    = "${pascal}View"

# 源码目录：
#   declarative —— 没有代码，直接落在 modules\<id>\
#   native      —— 与内置模块一致放 src\Aether.Protocols.<Pascal>\，
#                  csproj 的 OutputPath 只把 dll 吐到 modules\<id>\。
#                  这样 obj/bin 不会污染模块目录（宿主扫描的是 modules\）。
$outDir = Join-Path $modulesDir $Id
if ($Kind -eq 'declarative') {
    $projectDir = $outDir
} else {
    $projectDir = Join-Path $SdkRoot "src\Aether.Protocols.$pascal"
}

Write-Host "仓库根  : $SdkRoot"
Write-Host "源码目录: $projectDir"
if ($Kind -eq 'native') { Write-Host "输出目录: $outDir" }
Write-Host "类型    : $Kind$(if ($WithView) { ' + WPF 视图' } else { '' })"

if ((Test-Path $projectDir) -and -not $Force) {
    throw "目录已存在：$projectDir（加 -Force 覆盖）"
}

if (-not (Test-Path $modulesDir)) {
    New-Item -ItemType Directory -Path $modulesDir -Force | Out-Null
}
if (-not (Test-Path $projectDir)) {
    New-Item -ItemType Directory -Path $projectDir -Force | Out-Null
}
if ($Kind -eq 'native' -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function New-File([string]$path, [string]$content) {
    $dir = Split-Path -Parent $path
    if ($dir -and -not (Test-Path $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($path, $content, $utf8NoBom)
    Write-Host ("  写入 " + $path.Replace($SdkRoot, '.'))
}

# ---------------------------------------------------------------- protocol.json

$manifestTemplate = @'
{
  "id": "{{ID}}",
  "name": "{{NAME}}",
  "subtitle": "{{SUBTITLE}}",
  "version": "0.1.0",
  "author": "提瓦特闪光",
  "icon": "{{ICON}}",
  "accent": "{{ACCENT}}",
  "order": {{ORDER}},
  "type": "{{TYPE}}",{{ENTRY_LINE}}
  "requires": {
    "admin": false,
    "minOs": "6.1",
    "dotnet": "6.0",
    "paths": []
  },
{{PERMISSIONS_LINE}}  "config": {
    "schema": ""
  }
}
'@

$manifestTemplate = $manifestTemplate.Replace('{{ID}}', $Id)
$manifestTemplate = $manifestTemplate.Replace('{{NAME}}', $Name)
$manifestTemplate = $manifestTemplate.Replace('{{SUBTITLE}}', $Subtitle)
$manifestTemplate = $manifestTemplate.Replace('{{ICON}}', $Icon)
$manifestTemplate = $manifestTemplate.Replace('{{ACCENT}}', $Accent)
$manifestTemplate = $manifestTemplate.Replace('{{ORDER}}', [string]$Order)
$manifestTemplate = $manifestTemplate.Replace('{{TYPE}}', $Kind)

if ($Kind -eq 'declarative') {
    $manifestTemplate = $manifestTemplate.Replace('{{ENTRY_LINE}}',
        "`n  ""actions"": ""actions.json""," +
        "`n  ""probeWhen"": ""file.exists('`${DATA}\\state\\" + $Id + ".done')"",")
    # 声明式：权限从 actions.json 里用到的指令自动推导，manifest 不写 permissions。
    # 想收紧就在 actions.json 里删动作，而不是在这里手填一个可能写错的名字。
    $manifestTemplate = $manifestTemplate.Replace('{{PERMISSIONS_LINE}}', '')
}
else {
    $entryLine = "`n  ""entry"": ""$dllName"","
    if ($WithView) {
        $entryLine += "`n  ""view"": ""$viewNs.$viewType"","
    }
    $manifestTemplate = $manifestTemplate.Replace('{{ENTRY_LINE}}', $entryLine)
    # 原生：私有动作不走指令表，permissions 只用于界面展示与审计
    $manifestTemplate = $manifestTemplate.Replace('{{PERMISSIONS_LINE}}',
        '  "permissions": ["fs.write.data", "net.http"],' + "`n")
}

New-File (Join-Path $projectDir 'protocol.json') ($manifestTemplate.TrimEnd() + "`n")

# ---------------------------------------------------------------- actions.json（声明式）

if ($Kind -eq 'declarative') {
    $actionsTemplate = @'
{
  "schema": 1,
  "actions": [
    {
      "id": "prepare",
      "type": "fs.ensureDir",
      "desc": "准备缓存目录",
      "args": { "path": "${CACHE}\\{{ID}}" }
    },
    {
      "id": "fetch",
      "type": "http.get",
      "desc": "下载资源",
      "args": {
        "url": "${repo.raw}/README.md",
        "to": "${CACHE}\\{{ID}}\\readme.md"
      },
      "optional": true
    },
    {
      "id": "notify",
      "type": "shell.notify",
      "desc": "提示已完成",
      "args": {
        "title": "{{NAME}}",
        "message": "首次配置已应用"
      }
    }
  ]
}
'@
    $actionsTemplate = $actionsTemplate.Replace('{{ID}}', $Id)
    $actionsTemplate = $actionsTemplate.Replace('{{NAME}}', $Name)
    New-File (Join-Path $projectDir 'actions.json') ($actionsTemplate.TrimEnd() + "`n")
}

# ---------------------------------------------------------------- csproj（原生）

if ($Kind -eq 'native') {
    $propsTemplate = @'
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>{{TFM}}</TargetFramework>{{USEWPF}}
    <RootNamespace>{{NS}}</RootNamespace>
    <AssemblyName>{{ASM}}</AssemblyName>
    <Version>0.1.0</Version>
    <DebugType>embedded</DebugType>
    <!-- 依赖由主程序目录提供，不往模块目录复制一份 -->
    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>
    <NoWarn>$(NoWarn);CA1416</NoWarn>
  </PropertyGroup>

  <!-- 模块通用约定：一次引用拿到 Core / Capabilities / Foundation -->
  <Import Project="..\..\src\Aether.Sdk\Aether.Sdk.props" />

  <ItemGroup>
    <None Update="protocol.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>

  <!-- 直接输出到 modules\<id>\，堆在同一模块目录里 -->
  <PropertyGroup>
    <OutputPath>$(MSBuildThisFileDirectory)..\..\modules\{{ID}}\</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <AppendRuntimeIdentifierToOutputPath>false</AppendRuntimeIdentifierToOutputPath>
  </PropertyGroup>

</Project>
'@
    $propsTemplate = $propsTemplate.Replace('{{NS}}', $nsName)
    $propsTemplate = $propsTemplate.Replace('{{ASM}}', $asmName)
    $propsTemplate = $propsTemplate.Replace('{{ID}}', $Id)
    if ($WithView) {
        $propsTemplate = $propsTemplate.Replace('{{TFM}}', 'net6.0-windows')
        $propsTemplate = $propsTemplate.Replace('{{USEWPF}}', "`n    <UseWPF>true</UseWPF>")
    }
    else {
        $propsTemplate = $propsTemplate.Replace('{{TFM}}', 'net6.0')
        $propsTemplate = $propsTemplate.Replace('{{USEWPF}}', '')
    }
    New-File (Join-Path $projectDir "$asmName.csproj") ($propsTemplate.TrimEnd() + "`n")

    $protoTemplate = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core.Execution;
using Aether.Core.Protocols;
using Aether.Foundation;
using Aether.Sdk;

namespace {{NS}}
{
    /// <summary>{{NAME}} —— 协议实现。</summary>
    public sealed class {{PASCAL}}Protocol : ProtocolBase
    {
        private ProtocolManifest _manifest;

        /// <summary>公共指令表。私有动作自己写 switch，公共动作交给它。</summary>
        private static readonly ActionRegistry Actions = ActionRegistry.CreateDefault();

        public override ProtocolManifest Manifest
        {
            get
            {
                if (_manifest != null) return _manifest;

                // 从模块目录读自己那份 protocol.json —— 与宿主读的是同一个文件，
                // 不会出现两处定义漂移。
                var path = Path.Combine(AppPaths.Modules, "{{ID}}", "protocol.json");
                _manifest = Json.LoadFile<ProtocolManifest>(path) ?? new ProtocolManifest
                {
                    Id = "{{ID}}",
                    Name = "{{NAME}}"
                };
                return _manifest;
            }
        }

        private static IReadOnlyList<PlannedAction> BuildPlan(IContext ctx)
        {
            const string pid = "{{ID}}";
            return new List<PlannedAction>
            {
                Plan.Make("fs.ensureDir", "prepare", pid)
                    .Desc("准备缓存目录")
                    .Arg("path", ctx.Paths.Expand("${CACHE}\\{{ID}}"))
                    .Build(),

                Plan.Make("shell.notify", "notify", pid)
                    .Desc("提示已完成")
                    .Arg("title", "{{NAME}}")
                    .Arg("message", "首次配置已应用")
                    .Build(),
            };
        }

        public override Task<ValidateResult> ValidateAsync(IContext ctx, CancellationToken ct)
        {
            // 指令名自查：打错字在 Validate 阶段就报出来，而不是跑到那一步才炸
            var unknown = Plan.UnknownActions(BuildPlan(ctx));
            if (unknown.Count > 0)
                return Task.FromResult(ValidateResult.Reject(
                    "使用了未知指令：" + string.Join("、", unknown)));

            return Task.FromResult(ValidateResult.Pass());
        }

        public override Task<IReadOnlyList<PlannedAction>> PlanAsync(IContext ctx, CancellationToken ct)
            => Task.FromResult(BuildPlan(ctx));

        public override Task<ActionResult> ExecuteAsync(
            PlannedAction action, IContext ctx,
            IProgress<StepProgress> progress, CancellationToken ct)
        {
            // 需要自己逻辑的动作写在这里；公共动作直接交给指令表。
            // 私有动作请用协议前缀（如 {{ID}}.apply），不要占用公共指令名。
            switch (action.Type)
            {
                // case "{{ID}}.apply":
                //     ...
                //     return Task.FromResult(ActionResult.Success("完成"));

                default:
                    return Actions.InvokeAsync(action, ctx, "{{ID}}", ct);
            }
        }

        public override Task<ProtocolStateResult> ProbeAsync(IContext ctx, CancellationToken ct)
        {
            var marker = ctx.Paths.Expand("${DATA}\\state\\{{ID}}.done");
            return Task.FromResult(File.Exists(marker)
                ? ProtocolStateResult.Of(ProtocolState.Applied, "标记文件存在")
                : ProtocolStateResult.Of(ProtocolState.NotApplied, "标记文件不存在"));
        }
    }
}
'@
    $protoTemplate = $protoTemplate.Replace('{{NS}}', $nsName)
    $protoTemplate = $protoTemplate.Replace('{{PASCAL}}', $pascal)
    $protoTemplate = $protoTemplate.Replace('{{ID}}', $Id)
    $protoTemplate = $protoTemplate.Replace('{{NAME}}', $Name)
    New-File (Join-Path $projectDir "${pascal}Protocol.cs") ($protoTemplate.TrimEnd() + "`n")

    if ($WithView) {
        $viewXaml = @'
<UserControl x:Class="{{VIEWNS}}.{{VIEWTYPE}}"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Background="Transparent">
    <Grid Margin="0">
        <StackPanel VerticalAlignment="Center" HorizontalAlignment="Center">
            <TextBlock Text="{{ICON}}" FontSize="44" HorizontalAlignment="Center"
                       Foreground="#A855F7" Opacity="0.5" />
            <TextBlock Text="{{NAME}}" FontSize="18" Margin="0,14,0,0"
                       HorizontalAlignment="Center" Foreground="#E8E8F0" />
            <TextBlock Text="骨架已生成，在这里放你的界面"
                       FontSize="12" Margin="0,8,0,0"
                       HorizontalAlignment="Center" Foreground="#7A7A90" />
        </StackPanel>
    </Grid>
</UserControl>
'@
        $viewXaml = $viewXaml.Replace('{{VIEWNS}}', $viewNs)
        $viewXaml = $viewXaml.Replace('{{VIEWTYPE}}', $viewType)
        $viewXaml = $viewXaml.Replace('{{ICON}}', $Icon)
        $viewXaml = $viewXaml.Replace('{{NAME}}', $Name)
        New-File (Join-Path $projectDir "Views\$viewType.xaml") ($viewXaml.TrimEnd() + "`n")

        $viewCs = @'
using System.Windows.Controls;
using Aether.Core.Protocols;

namespace {{VIEWNS}}
{
    public partial class {{VIEWTYPE}} : UserControl, IProtocolView
    {
        public {{VIEWTYPE}}()
        {
            InitializeComponent();
        }

        public void Initialize(IContext ctx, IProtocol protocol)
        {
            // 宿主在创建后调用一次。把界面事件接到 protocol 上。
        }
    }
}
'@
        $viewCs = $viewCs.Replace('{{VIEWNS}}', $viewNs)
        $viewCs = $viewCs.Replace('{{VIEWTYPE}}', $viewType)
        New-File (Join-Path $projectDir "Views\$viewType.xaml.cs") ($viewCs.TrimEnd() + "`n")
    }
}

# ---------------------------------------------------------------- 构建

if ($Build) {
    if ($Kind -eq 'declarative') {
        Write-Host ""
        Write-Host "声明式协议不需要编译，重启工具箱即可在导航栏看到。「$Name」"
    }
    else {
        $dotnet = $env:DOTNET_ROOT
        if ($dotnet -and (Test-Path (Join-Path $dotnet 'dotnet.exe'))) {
            $dotnet = Join-Path $dotnet 'dotnet.exe'
        }
        else {
            $dotnet = 'dotnet'
        }
        $csproj = Join-Path $projectDir "$asmName.csproj"
        Write-Host ""
        Write-Host "构建：$dotnet build $csproj"
        & $dotnet build $csproj -c Debug -v q --nologo
        if ($LASTEXITCODE -ne 0) { throw "构建失败，退出码 $LASTEXITCODE" }
    }
}

# ---------------------------------------------------------------- 收尾提示

Write-Host ""
Write-Host "完成。下一步："
if ($Kind -eq 'declarative') {
    Write-Host "  1) 编辑 modules\$Id\actions.json（可用指令见 modules\README.md）"
    Write-Host "  2) 重启工具箱，导航栏出现「$Name」"
    Write-Host "  3) 权限不用声明 —— 会从 actions.json 里用到的指令自动推导"
}
else {
    $rel = "src\Aether.Protocols.$pascal"
    Write-Host "  1) 编辑 $rel\${pascal}Protocol.cs"
    if ($WithView) { Write-Host "  2) 编辑 $rel\Views\$viewType.xaml" }
    Write-Host "  3) dotnet build $rel\$asmName.csproj -c Debug   （dll 直接落到 modules\$Id\）"
    Write-Host "  4) 重启工具箱；manifest 的 permissions 决定界面上显示的「作用范围」"
}
