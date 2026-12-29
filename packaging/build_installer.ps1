param(
    [string]$Version = '1.0.0',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$distDir = Join-Path $root 'dist'
$stageDir = Join-Path $distDir 'stage'
$numericVersion = "$Version.0"

if (Test-Path -LiteralPath $distDir) {
    Remove-Item -LiteralPath $distDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

# 1. 编译程序与 SmokeTest
& (Join-Path $PSScriptRoot 'Build.ps1') -OutDir $distDir

# 2. 运行界面渲染、日志持久化与模拟认证服务测试
if (-not $SkipTests) {
    $smokeExe = Join-Path $distDir 'SmokeTest.exe'
    $settingsPreview = Join-Path $root 'docs\settings-preview.png'
    $logPreview = Join-Path $root 'docs\network-log-preview.png'

    Write-Host '正在运行界面渲染与日志测试...'
    & $smokeExe --render $settingsPreview $logPreview
    if ($LASTEXITCODE -ne 0) { throw 'SmokeTest --render 测试失败。' }

    $python = (Get-Command python.exe -ErrorAction Stop).Source
    $mockPortal = Join-Path $root 'tests\mock_portal.py'
    Write-Host '正在运行模拟 Dr.COM 认证服务测试...'
    & $python $mockPortal $smokeExe
    if ($LASTEXITCODE -ne 0) { throw 'mock_portal.py 测试失败。' }
}

# 3. 定位 Inno Setup 6 编译器
$isccCandidates = @(
    $env:INNO_SETUP_COMPILER,
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    throw '未找到 Inno Setup 6 (ISCC.exe)，请先安装或设置环境变量 INNO_SETUP_COMPILER。'
}

# 4. 生成安装包
$issFile = Join-Path $PSScriptRoot 'SDJU-CampusReconnect.iss'
Write-Host "使用 Inno Setup 编译安装包: $iscc"
& $iscc "/DMyAppVersion=$Version" "/DMyAppNumericVersion=$numericVersion" "/DStageDir=$stageDir" "/DOutputDir=$distDir" $issFile
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup 安装包构建失败。' }

$versionedSetup = Join-Path $distDir "SDJU-CampusReconnect-Setup-$Version.exe"
$genericSetup = Join-Path $distDir 'SDJU-CampusReconnect-Setup.exe'
if (-not (Test-Path -LiteralPath $versionedSetup)) {
    throw "未生成预期的安装包: $versionedSetup"
}

Copy-Item -LiteralPath $versionedSetup -Destination $genericSetup -Force

# 5. 生成 SHA256SUMS.txt（与 Replay-Atelier 格式一致）
$hash = (Get-FileHash -LiteralPath $versionedSetup -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsPath = Join-Path $distDir 'SHA256SUMS.txt'
$sumsContent = "$hash  SDJU-CampusReconnect-Setup-$Version.exe`n"
[System.IO.File]::WriteAllText($sumsPath, $sumsContent, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host '=== 构建完成 ==='
Get-Item $versionedSetup, $genericSetup, $sumsPath | Select-Object Name, Length | Format-Table -AutoSize
Write-Host "SHA-256: $hash"