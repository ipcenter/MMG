# package-portable.ps1 - 打绿色版 zip（免安装包）
# 用法：powershell -ExecutionPolicy Bypass -File src\package-portable.ps1 [-Version 1.0.9]
# 绿色版布局（统一放在一个 mmg-console\ 根目录下，功能仍解耦）：
#   mmg-console\                  我们的控制台（exe + 守护 + 覆盖层 + mmg-console.ini + README）
#   mmg-console\mcp-manager-gateway\  上游项目最新版（独立 git 仓库，纯净源码，origin 指向 eraycc 上游）
# 解压后运行 mmg-console\MMG控制台.exe；升级时控制台对 mmg-console\mcp-manager-gateway 做 git fetch + merge --ff-only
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

# 上游仓库路径：优先读 mmg-console.ini 的 REPO_DIR（支持相对路径），默认 mmg-console 内的 mcp-manager-gateway
$repoDir = Join-Path $project 'mcp-manager-gateway'
$ini = Join-Path $project 'mmg-console.ini'
if (Test-Path -LiteralPath $ini) {
    foreach ($raw in (Get-Content -LiteralPath $ini -Encoding UTF8)) {
        $line = $raw.TrimStart([char]0xFEFF).Trim()
        if ($line -eq '' -or $line.StartsWith('#')) { continue }
        $idx = $line.IndexOf('=')
        if ($idx -le 0) { continue }
        if ($line.Substring(0, $idx).Trim() -ne 'REPO_DIR') { continue }
        $d = $line.Substring($idx + 1).Trim().Trim('"')
        if ($d -eq '') { continue }
        if (-not [IO.Path]::IsPathRooted($d)) { $d = [IO.Path]::GetFullPath((Join-Path $project $d)) }
        if (Test-Path -LiteralPath (Join-Path $d '.git')) { $repoDir = $d.TrimEnd('\') }
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $repoDir '.git'))) { throw "找不到上游仓库: $repoDir" }
$git = 'git'
$repoHead = (& $git -c safe.directory=* -C $repoDir log -1 --format='%h %s' 2>&1 | Out-String).Trim()
Write-Host "上游仓库: $repoDir  ($repoHead)"

$releaseDir = Join-Path $project 'release'
if (-not (Test-Path -LiteralPath $releaseDir)) { New-Item -ItemType Directory -Path $releaseDir | Out-Null }
$zipPath = Join-Path $releaseDir ("MMG控制台-v{0}-绿色版.zip" -f $Version)
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("mmgportable-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$consoleStage = Join-Path $stage 'mmg-console'
$repoStage = Join-Path $consoleStage 'mcp-manager-gateway'
New-Item -ItemType Directory -Path $consoleStage | Out-Null
New-Item -ItemType Directory -Path (Join-Path $consoleStage 'overlay') | Out-Null
New-Item -ItemType Directory -Path $repoStage | Out-Null

try {
    # 1) 控制台目录：exe + 守护脚本 + 配置示例 + overlay + 说明 + mmg-console.ini（相对指向兄弟仓库）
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

    # overlay：favicon 覆盖层（升级后自动套用）
    $overlayDir = Join-Path $project 'overlay'
    foreach ($f in (Get-ChildItem -LiteralPath $overlayDir -File -ErrorAction SilentlyContinue)) {
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $consoleStage ('overlay\' + $f.Name)) -Force
    }

    # 2) 上游项目目录：从本地纯净仓库克隆 master（只带上游提交，不含 data/日志/覆盖层）
    & $git -c safe.directory=* clone --quiet --no-local --single-branch --branch master -- $repoDir $repoStage
    if ($LASTEXITCODE -ne 0) { throw "git clone 上游仓库失败 ($LASTEXITCODE)" }
    & $git -c safe.directory=* -C $repoStage remote set-url origin 'https://github.com/eraycc/mcp-manager-gateway.git'
    if ($LASTEXITCODE -ne 0) { throw "设置 origin 失败 ($LASTEXITCODE)" }
    # 清掉任何非上游的多余引用/配置，确保与纯净上游一致
    & $git -c safe.directory=* -C $repoStage reset --hard origin/master --quiet
    $dirty = (& $git -c safe.directory=* -C $repoStage status --porcelain 2>&1 | Out-String).Trim()
    if ($dirty) { throw "克隆结果不干净: $dirty" }
    $cloneTag = (& $git -c safe.directory=* -C $repoStage describe --tags --exact-match 2>$null | Out-String).Trim()
    $cloneCommit = (& $git -c safe.directory=* -C $repoStage log -1 --format='%h %s' | Out-String).Trim()
    Write-Host "已打包上游: $cloneCommit  $(if ($cloneTag) { "tag=$cloneTag" } else { '(无精确 tag)' })"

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