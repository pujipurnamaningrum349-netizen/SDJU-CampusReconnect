param(
    [string]$Version = '1.0.1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $root 'dist'
$stageDir = Join-Path $distDir 'stage'
$sandboxRoot = Join-Path $distDir 'sandbox-install-test'
$sandboxId = '{{A1B2C3D4-E5F6-4789-9012-SDJU00000001}'

if (Test-Path -LiteralPath $sandboxRoot) {
    Remove-Item -LiteralPath $sandboxRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $sandboxRoot | Out-Null

$isccCandidates = @(
    $env:INNO_SETUP_COMPILER,
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) { throw '未找到 ISCC.exe' }

$sandboxOut = Join-Path $sandboxRoot 'out'
$sandboxApp = Join-Path $sandboxRoot 'app'
New-Item -ItemType Directory -Force -Path $sandboxOut | Out-Null

$issFile = Join-Path $PSScriptRoot 'SDJU-CampusReconnect.iss'
Write-Host '1. 构建沙箱测试安装包...'
& $iscc "/DSandboxId=$sandboxId" "/DMyAppVersion=$Version" "/DMyAppNumericVersion=$Version.0" "/DStageDir=$stageDir" "/DOutputDir=$sandboxOut" $issFile
if ($LASTEXITCODE -ne 0) { throw '沙箱安装包构建失败。' }

$sandboxSetup = Join-Path $sandboxOut "SDJU-CampusReconnect-Setup-$Version.exe"
$logInstall = Join-Path $sandboxRoot 'install.log'
Write-Host '2. 执行静默安装 (/VERYSILENT /SUPPRESSMSGBOXES /NOLAUNCH)...'
$proc = Start-Process -FilePath $sandboxSetup -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOLAUNCH', "/DIR=$sandboxApp", "/LOG=$logInstall", '/TASKS=') -Wait -PassThru
if ($proc.ExitCode -ne 0) { throw "静默安装失败，退出码: $($proc.ExitCode)" }

Write-Host '3. 校验已安装文件与哈希...'
$expectedFiles = @('校园网自动重连.exe', 'campus-reconnect.ico', 'README.md', '使用说明.md', 'LICENSE', 'LICENSE.zh-CN.txt')
foreach ($file in $expectedFiles) {
    $srcPath = Join-Path $stageDir $file
    $dstPath = Join-Path $sandboxApp $file
    if (-not (Test-Path -LiteralPath $dstPath)) { throw "安装后缺少文件: $dstPath" }
    if ((Get-FileHash -LiteralPath $srcPath).Hash -ne (Get-FileHash -LiteralPath $dstPath).Hash) {
        throw "安装文件哈希不匹配: $file"
    }
}

$installedExe = Join-Path $sandboxApp '校园网自动重连.exe'
$versionInfo = (Get-Item -LiteralPath $installedExe).VersionInfo
Write-Host "   ProductName: $($versionInfo.ProductName) | FileVersion: $($versionInfo.FileVersion) | Description: $($versionInfo.FileDescription)"

Write-Host '4. 执行静默卸载...'
$uninstaller = Join-Path $sandboxApp 'unins000.exe'
if (-not (Test-Path -LiteralPath $uninstaller)) { throw '未找到卸载程序 unins000.exe' }
$logUninstall = Join-Path $sandboxRoot 'uninstall.log'
$uproc = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$logUninstall") -Wait -PassThru
if ($uproc.ExitCode -ne 0) { throw "静默卸载失败，退出码: $($uproc.ExitCode)" }

Start-Sleep -Milliseconds 1500
if (Test-Path -LiteralPath $installedExe) { throw '卸载后主程序仍残留。' }

Write-Host '5. 清理沙箱临时目录...'
Remove-Item -LiteralPath $sandboxRoot -Recurse -Force
Write-Host '=== 沙箱安装与卸载测试全部通过 ==='