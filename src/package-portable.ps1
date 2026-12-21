# package-portable.ps1 - 打绿色版 zip（免安装包）
# 用法：powershell -ExecutionPolicy Bypass -File src\package-portable.ps1 [-Version 1.0.7]
# 绿色版布局（平铺）：exe + mmg-daemon.ps1 + overlay\ 同级；解压后直接运行 MMG控制台.exe
param([string]$Version)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$project = Split-Path $here -Parent   # mmg-console 根目录

if (-not $Version) {
    $verLine = Select-String -LiteralPath (Join-Path $here 'MmgConsole.cs') -Pattern 'ConsoleVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
    if (-not $verLine) { throw '读不到 ConsoleVersion' }
    $Version = $verLine.Matches[0].Groups[1].Value
}
Write-Host "打包版本: $Version"

$releaseDir = Join-Path $project 'release'
if (-not (Test-Path -LiteralPath $releaseDir)) { New-Item -ItemType Directory -Path $releaseDir | Out-Null }
$zipPath = Join-Path $releaseDir ("MMG控制台-v{0}-绿色版.zip" -f $Version)
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("mmgportable-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'overlay') | Out-Null

# 根目录：两个 exe + 守护脚本 + 配置示例 + 说明
foreach ($name in @('MMG控制台.exe', 'MMG守护.exe', 'mmg-daemon.ps1', '.env.example')) {
    $src = Join-Path $project $name
    if (-not (Test-Path -LiteralPath $src)) { throw "缺少文件: $src" }
    Copy-Item -LiteralPath $src -Destination (Join-Path $stage $name) -Force
}
$readme = Join-Path $releaseDir 'README-绿色版.md'
if (Test-Path -LiteralPath $readme) {
    Copy-Item -LiteralPath $readme -Destination (Join-Path $stage 'README-绿色版.md') -Force
}

# overlay：favicon 覆盖层（升级后自动套用）
$overlayDir = Join-Path $project 'overlay'
foreach ($f in (Get-ChildItem -LiteralPath $overlayDir -File -ErrorAction SilentlyContinue)) {
    Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $stage ('overlay\' + $f.Name)) -Force
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -LiteralPath $stage -Recurse -Force

$info = Get-Item -LiteralPath $zipPath
$sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
Write-Host ("已生成: " + $info.FullName)
Write-Host ("大小: " + $info.Length + " 字节   SHA256: " + $sha)