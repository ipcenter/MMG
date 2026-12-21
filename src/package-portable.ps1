# package-portable.ps1 - 打绿色版 zip（免安装包，仅控制台）
# 用法：powershell -ExecutionPolicy Bypass -File src\package-portable.ps1 [-Version 1.0.13]
# 布局：解压后得到一个 mmg-console\ 根目录；首次运行由控制台按 [8] 下载上游 mcp-manager-gateway 源码到同级子目录。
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
$consoleStage = Join-Path $stage 'mmg-console'
New-Item -ItemType Directory -Path $consoleStage | Out-Null
New-Item -ItemType Directory -Path (Join-Path $consoleStage 'overlay') | Out-Null

try {
    # 控制台本体：exe + 守护脚本 + 配置示例 + overlay + 文档
    foreach ($name in @('MMG控制台.exe', 'MMG守护.exe', 'mmg-daemon.ps1', '.env.example')) {
        $src = Join-Path $project $name
        if (-not (Test-Path -LiteralPath $src)) { throw "缺少文件: $src" }
        Copy-Item -LiteralPath $src -Destination (Join-Path $consoleStage $name) -Force
    }
    foreach ($doc in @('README.md')) {
        $src = Join-Path $project $doc
        if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $consoleStage $doc) -Force }
    }
    $readme = Join-Path $releaseDir 'README-绿色版.md'
    if (Test-Path -LiteralPath $readme) {
        Copy-Item -LiteralPath $readme -Destination (Join-Path $consoleStage 'README-绿色版.md') -Force
    }
    [IO.File]::WriteAllText((Join-Path $consoleStage 'mmg-console.ini'), "REPO_DIR=mcp-manager-gateway`r`n", (New-Object Text.UTF8Encoding($false)))

    # overlay：favicon 覆盖层（首次下载上游源码后由控制台自动套用；升级后自动恢复）
    $overlayDir = Join-Path $project 'overlay'
    foreach ($f in (Get-ChildItem -LiteralPath $overlayDir -File -ErrorAction SilentlyContinue)) {
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $consoleStage ('overlay\' + $f.Name)) -Force
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}

$info = Get-Item -LiteralPath $zipPath
$sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
Write-Host ("已生成: " + $info.FullName)
Write-Host ("大小: " + $info.Length + " 字节   SHA256: " + $sha)