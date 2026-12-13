# build-console.ps1 - 编译 MMG控制台.exe（带 MMG.ico 图标）
# 用法：在任意目录执行  powershell -ExecutionPolicy Bypass -File deploy\windows\build-console.ps1
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$project = Split-Path (Split-Path $here -Parent) -Parent
$source = Join-Path $here 'MmgConsole.cs'
$icon = Join-Path $here 'MMG.ico'
$target = Join-Path $project 'MMG控制台.exe'

if (-not (Test-Path -LiteralPath $source)) { throw "找不到源码: $source" }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "找不到 csc.exe: $csc" }
$systemManagement = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\System.Management.dll'

# 源码必须带 UTF-8 BOM，否则中文会乱码
$bytes = [System.IO.File]::ReadAllBytes($source)
if (-not ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)) {
    $text = [System.IO.File]::ReadAllText($source, [System.Text.UTF8Encoding]::new($false))
    [System.IO.File]::WriteAllText($source, $text, (New-Object System.Text.UTF8Encoding($true)))
    Write-Output '已为源码补上 UTF-8 BOM'
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) 'MMG控制台.build.exe'
$cscArgs = @('/nologo', '/codepage:65001', '/target:exe', "/r:$systemManagement", "/out:$temp")
if (Test-Path -LiteralPath $icon) { $cscArgs += "/win32icon:$icon" }
$cscArgs += $source

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

try {
    Copy-Item -LiteralPath $temp -Destination $target -Force
    Write-Output "已生成: $target"
} catch {
    # 目标可能正被打开，Windows 允许重命名正在运行的 exe
    $old = Join-Path $project 'MMG控制台.old.exe'
    if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue }
    Rename-Item -LiteralPath $target -NewName 'MMG控制台.old.exe' -Force
    Copy-Item -LiteralPath $temp -Destination $target -Force
    Write-Output "目标被占用，已用新版替换: $target（旧版改名为 MMG控制台.old.exe）"
}

$info = Get-Item -LiteralPath $target
Write-Output ("产物大小: " + $info.Length + " 字节")