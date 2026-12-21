# build-console.ps1 - 编译 MMG控制台.exe（带 MMG.ico 图标）
# 用法：在任意目录执行  powershell -ExecutionPolicy Bypass -File deploy\windows\build-console.ps1
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$project = Split-Path $here -Parent   # mmg-console 根目录（exe 输出到这里）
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

# ---------------------------------------------------------------
# 顺带编译无窗口启动器 MMG守护.exe（GUI 子系统，自启用，避免登录弹终端窗口）
# ---------------------------------------------------------------
$launcherSrc = Join-Path $here 'MmgDaemonLauncher.cs'
if (Test-Path -LiteralPath $launcherSrc) {
    $lbytes = [System.IO.File]::ReadAllBytes($launcherSrc)
    if (-not ($lbytes[0] -eq 0xEF -and $lbytes[1] -eq 0xBB -and $lbytes[2] -eq 0xBF)) {
        $ltext = [System.IO.File]::ReadAllText($launcherSrc, [System.Text.UTF8Encoding]::new($false))
        [System.IO.File]::WriteAllText($launcherSrc, $ltext, (New-Object System.Text.UTF8Encoding($true)))
        Write-Output '已为启动器源码补上 UTF-8 BOM'
    }
    $launcherTarget = Join-Path $project 'MMG守护.exe'
    $ltemp = Join-Path ([System.IO.Path]::GetTempPath()) 'MMG守护.build.exe'
    $largs = @('/nologo', '/codepage:65001', '/target:winexe', "/out:$ltemp")
    if (Test-Path -LiteralPath $icon) { $largs += "/win32icon:$icon" }
    $largs += $launcherSrc
    & $csc @largs
    if ($LASTEXITCODE -ne 0) { throw "启动器编译失败，退出码 $LASTEXITCODE" }
    try {
        Copy-Item -LiteralPath $ltemp -Destination $launcherTarget -Force
    } catch {
        $lold = Join-Path $project 'MMG守护.old.exe'
        if (Test-Path -LiteralPath $lold) { Remove-Item -LiteralPath $lold -Force -ErrorAction SilentlyContinue }
        Rename-Item -LiteralPath $launcherTarget -NewName 'MMG守护.old.exe' -Force
        Copy-Item -LiteralPath $ltemp -Destination $launcherTarget -Force
        Write-Output "启动器被占用，已用新版替换（旧版改名 MMG守护.old.exe）"
    }
    Write-Output ("已生成: $launcherTarget  " + (Get-Item -LiteralPath $launcherTarget).Length + " 字节")
} else {
    Write-Output "跳过启动器编译：找不到 MmgDaemonLauncher.cs"
}