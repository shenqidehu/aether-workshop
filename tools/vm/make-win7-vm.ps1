# 银狼以太工坊 —— Win7 测试 VM 创建脚本（双光驱方案）
# 主光驱: 原始 Win7 SP1 x64 ISO（可引导）
# 副光驱: answer.iso（含 Autounattend.xml + VMware Tools）
param(
    [string]$Root = 'D:\vm\win7-dev',
    [int]$MemMB = 3072,
    [int]$Vcpu = 2,
    [int]$DiskGB = 30,
    [switch]$Recreate
)

$ErrorActionPreference = 'Stop'
$VMWARE = 'C:\Program Files (x86)\VMware\VMware Workstation'
$VMDIR  = Join-Path $Root 'vm'
$VMX    = Join-Path $VMDIR 'win7-dev.vmx'
$VMDK   = Join-Path $VMDIR 'win7-dev.vmdk'

$srcIso    = Join-Path $Root 'isowork\extract\7601.24214.180801-1700.win7sp1_ldr_escrow_CLIENT_PROFESSIONAL_x64FRE_en-us.iso'
$answerIso = Join-Path $Root 'assets\answer.iso'

if (-not (Test-Path $srcIso))    { throw "Win7 ISO not found: $srcIso" }
if (-not (Test-Path $answerIso)) { throw "answer ISO not found: $answerIso" }

New-Item -ItemType Directory -Force -Path $VMDIR, (Join-Path $Root 'guest') | Out-Null

if ($Recreate -and (Test-Path $VMDK)) {
    Write-Host 'removing old disk...'
    Remove-Item $VMDK -Force -ErrorAction SilentlyContinue
    Get-ChildItem $VMDIR -Filter '*.vmdk' | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem $VMDIR -Filter '*.nvram' | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem $VMDIR -Filter '*.vmsd' | Remove-Item -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path $VMDK)) {
    Write-Host "creating ${DiskGB}GB growable IDE disk..."
    & "$VMWARE\vmware-vdiskmanager.exe" -c -s "${DiskGB}GB" -a ide -t 0 $VMDK
    if ($LASTEXITCODE -ne 0) { throw "vdiskmanager failed: $LASTEXITCODE" }
} else {
    Write-Host 'disk already exists, reusing'
}

$vmx = @"
.encoding = "windows-1252"
config.version = "8"
virtualHW.version = "18"
guestOS = "windows7-64"
displayName = "win7-dev"
memsize = "$MemMB"
numvcpus = "$Vcpu"
cpuid.coresPerSocket = "$Vcpu"
firmware = "bios"
hpet0.present = "TRUE"

# ---- 主硬盘 ----
ide0:0.present = "TRUE"
ide0:0.fileName = "win7-dev.vmdk"
ide0:0.deviceType = "disk"
ide0:0.mode = "persistent"

# ---- 主光驱: Win7 安装 ISO（引导） ----
ide0:1.present = "TRUE"
ide0:1.fileName = "$srcIso"
ide0:1.deviceType = "cdrom-image"
ide0:1.startConnected = "TRUE"

# ---- 副光驱: answer.iso（Autounattend.xml + VMware Tools） ----
ide1:0.present = "TRUE"
ide1:0.fileName = "$answerIso"
ide1:0.deviceType = "cdrom-image"
ide1:0.startConnected = "TRUE"

ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "e1000"
ethernet0.addressType = "generated"
ethernet0.startConnected = "TRUE"

floppy0.present = "FALSE"
usb.present = "TRUE"
ehci.present = "TRUE"
sound.present = "FALSE"

# ---- 3D 加速（WPF 测试需要） ----
mks.enable3d = "TRUE"
svga.autodetect = "FALSE"
svga.graphicsMemoryKB = "524288"
svga.vramSize = "134217728"

tools.syncTime = "FALSE"
tools.remindInstall = "FALSE"

# ---- 共享文件夹: 宿主机 <-> 客户机 ----
isolation.tools.hgfs.disable = "FALSE"
sharedFolder.maxNum = "1"
sharedFolder0.present = "TRUE"
sharedFolder0.enabled = "TRUE"
sharedFolder0.readAccess = "TRUE"
sharedFolder0.writeAccess = "TRUE"
sharedFolder0.hostPath = "$Root\guest"
sharedFolder0.guestName = "guest"
sharedFolder0.expiration = "never"

checkpoint.vmState = ""
"@

[System.IO.File]::WriteAllText($VMX, $vmx, [System.Text.Encoding]::ASCII)
Write-Host "vmx written: $VMX"
Write-Host ''
Write-Host '=== config ==='
Write-Host "  RAM      : $MemMB MB"
Write-Host "  vCPU     : $Vcpu"
Write-Host "  Disk     : ${DiskGB} GB growable"
Write-Host "  Boot ISO : $(Split-Path $srcIso -Leaf)"
Write-Host "  Answer   : $(Split-Path $answerIso -Leaf)"
Write-Host "  3D       : enabled (512 MB VRAM)"
Write-Host "  Shared   : $Root\guest -> \\vmware-host\Shared Folders\guest"
