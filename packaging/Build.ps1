param(
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root 'dist'
}
$stageDir = Join-Path $OutDir 'stage'
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
$sdkVersion = (& $dotnet --version).Trim()
$compiler = Join-Path (Split-Path $dotnet) "sdk\$sdkVersion\Roslyn\bincore\csc.dll"
if (-not (Test-Path -LiteralPath $compiler)) {
    throw "未找到 Roslyn 编译器: $compiler"
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
if (-not (Test-Path -LiteralPath $framework)) {
    throw "未找到 .NET Framework 4.x 引用目录: $framework"
}

$libraries = @('mscorlib', 'System', 'System.Core', 'System.Windows.Forms', 'System.Drawing', 'System.Security', 'System.Web.Extensions')
$references = foreach ($library in $libraries) { "/reference:$framework\$library.dll" }

$iconPath = Join-Path $root 'assets\campus-reconnect.ico'
$sources = @(
    (Join-Path $root 'src\AssemblyInfo.cs'),
    (Join-Path $root 'src\CampusReconnect.cs'),
    (Join-Path $root 'src\CampusPortal.cs'),
    (Join-Path $root 'src\NetworkLog.cs')
)

$common = @(
    '/nologo',
    '/nostdlib+',
    '/optimize+',
    '/platform:anycpu32bitpreferred',
    '/codepage:65001',
    "/win32icon:$iconPath"
) + $sources + $references

$appExe = Join-Path $stageDir '校园网自动重连.exe'
$testExe = Join-Path $OutDir 'SmokeTest.exe'
$smokeSource = Join-Path $root 'tests\SmokeTest.cs'

Write-Host '正在编译主程序...'
& $dotnet $compiler @common /target:winexe "/out:$appExe"
if ($LASTEXITCODE -ne 0) { throw '主程序编译失败。' }

Write-Host '正在编译 SmokeTest...'
& $dotnet $compiler @common /target:exe /main:SmokeTest "/out:$testExe" $smokeSource
if ($LASTEXITCODE -ne 0) { throw '测试程序编译失败。' }

Copy-Item -LiteralPath $iconPath -Destination (Join-Path $stageDir 'campus-reconnect.ico') -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $stageDir 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $root '使用说明.md') -Destination (Join-Path $stageDir '使用说明.md') -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $stageDir 'LICENSE') -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE.zh-CN.txt') -Destination (Join-Path $stageDir 'LICENSE.zh-CN.txt') -Force

Write-Host "编译完成: $appExe"