# mmg-daemon.ps1 - mmg serve 守护进程
# 职责：登录后拉起 mmg serve；进程异常退出时按退避策略自动重启；绝不重复拉起双实例。
# 兼容 Windows PowerShell 5.1（自启项调用的是 powershell.exe）。
# 可选参数：控制台 [1] 启动服务时传入生效配置；登录自启时不传，走 .env / 默认值。
param(
    [string]$DataDir,
    [string]$Port,
    [string]$MmgExe
)
$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot
$envFile   = Join-Path $scriptDir '.env'
$stateFile = Join-Path $scriptDir '.mmg-instance.json'
$stopFlag  = Join-Path $scriptDir '.mmg-user-stop'
$userHome  = $env:USERPROFILE
$workDir   = Join-Path $userHome '.mcp-manager'
$logFile   = Join-Path $workDir 'daemon.log'
$childOut  = Join-Path $workDir 'mmg-serve.out.log'
$childErr  = Join-Path $workDir 'mmg-serve.err.log'

if (-not (Test-Path -LiteralPath $workDir)) {
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
}

function Write-Log {
    param([string]$Message)
    try {
        if (-not (Test-Path -LiteralPath $workDir)) {
            New-Item -ItemType Directory -Path $workDir -Force | Out-Null
        }
        if ((Test-Path -LiteralPath $logFile) -and ((Get-Item -LiteralPath $logFile -Force).Length -gt 1048576)) {
            Move-Item -LiteralPath $logFile -Destination ($logFile + '.1') -Force -ErrorAction SilentlyContinue
        }
        $stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        Add-Content -LiteralPath $logFile -Value ('[' + $stamp + '] ' + $Message) -Encoding UTF8 -ErrorAction SilentlyContinue
    } catch { }
}

# 定位 mmg.exe；MMG_DAEMON_MMG 仅供本地联调时指定替代可执行文件
# 控制台 [1] 启动时会传 -MmgExe 指定它挑好的那个（避免控制台显示 1.7.0、守护却拉起旧版）。
# 注意：PowerShell 变量不区分大小写，参数名不能叫 -Mmg（会与 $mmg 撞名被覆盖）。
# 逐个候选实际跑一次 --version，跳过已失效的（例如 editable 指向的源码目录被删，只剩启动器壳）；
# 只有 --version 能通过的那个才会被拿去 serve，避免守护陷入无限崩溃重启。
$mmgCandidates = @()
if ($env:MMG_DAEMON_MMG) { $mmgCandidates += $env:MMG_DAEMON_MMG }
if ($MmgExe) { $mmgCandidates += $MmgExe }
$mmgCandidates += (Join-Path $userHome '.local\bin\mmg.exe')
$mmgCandidates += (Join-Path $userHome '.mcp-manager\venv\Scripts\mmg.exe')
$resolvedCmd = Get-Command mmg -ErrorAction SilentlyContinue
if ($resolvedCmd) { $mmgCandidates += $resolvedCmd.Source }

$mmg = $null
foreach ($cand in $mmgCandidates) {
    if (-not $cand) { continue }
    if (-not (Test-Path -LiteralPath $cand)) { continue }
    try {
        $null = & $cand --version 2>&1
        if ($LASTEXITCODE -eq 0) { $mmg = $cand; break }
    } catch { }
    Write-Log ('候选 mmg 不可用（--version 失败），跳过: ' + $cand)
}
if (-not $mmg) {
    Write-Log '找不到可用的 mmg.exe（所有候选均未通过 --version），守护退出。修复：先按控制台 [8] 下载上游源码，或 uv tool install mcp-manager-gateway --python 3.13'
    exit 1
}

function Read-EnvConfig {
    $result = @{}
    if (Test-Path -LiteralPath $envFile) {
        foreach ($line in (Get-Content -LiteralPath $envFile -ErrorAction Stop)) {
            $text = $line.Trim()
            if ($text -eq '' -or $text.StartsWith('#')) { continue }
            $index = $text.IndexOf('=')
            if ($index -le 0) { continue }
            $name = $text.Substring(0, $index).Trim().ToUpperInvariant()
            $value = $text.Substring($index + 1).Trim()
            if ($value.Length -ge 2 -and (
                ($value.StartsWith("'") -and $value.EndsWith("'")) -or
                ($value.StartsWith('"') -and $value.EndsWith('"')))) {
                $value = $value.Substring(1, $value.Length - 2)
            }
            $result[$name] = $value
        }
    }
    if (-not $result['HOST']) { $result['HOST'] = '127.0.0.1' }
    if (-not $result['PORT']) { $result['PORT'] = '8765' }
    if (-not $result['PUBLIC_URL']) {
        $result['PUBLIC_URL'] = "http://$($result['HOST']):$($result['PORT'])"
    }
    # 绿色版布局：没有 .env 时，按 mmg-console.ini 的 REPO_DIR（支持相对路径）把数据目录落到 <仓库>\data
    if (-not $result['DATA_DIR']) {
        $ini = Join-Path $scriptDir 'mmg-console.ini'
        if (Test-Path -LiteralPath $ini) {
            foreach ($raw in (Get-Content -LiteralPath $ini -Encoding UTF8 -ErrorAction SilentlyContinue)) {
                $line = $raw.Trim().TrimStart([char]0xFEFF)
                if ($line -eq '' -or $line.StartsWith('#')) { continue }
                $i = $line.IndexOf('=')
                if ($i -le 0) { continue }
                if ($line.Substring(0, $i).Trim() -ne 'REPO_DIR') { continue }
                $dir = $line.Substring($i + 1).Trim().Trim('"')
                if ($dir -eq '') { continue }
                if (-not [IO.Path]::IsPathRooted($dir)) { $dir = [IO.Path]::GetFullPath((Join-Path $scriptDir $dir)) }
                if (Test-Path -LiteralPath $dir) { $result['DATA_DIR'] = (Join-Path $dir 'data') }
                break
            }
        }
    }
    return $result
}

$cfg = Read-EnvConfig
# 命令行参数优先于 .env：绿色版没有 .env，靠默认值会把数据目录落到 ~\.mcp-manager，
# 与控制台显示的 <程序目录>\data 不一致，这里以控制台传入的为准。
if ($DataDir) { $cfg['DATA_DIR'] = $DataDir }
if ($Port) {
    $cfg['PORT'] = $Port
    $cfg['PUBLIC_URL'] = 'http://' + $cfg['HOST'] + ':' + $Port
}
$env:HOST = $cfg['HOST']
$env:PORT = $cfg['PORT']
$env:PUBLIC_URL = $cfg['PUBLIC_URL']
$env:PYTHONIOENCODING = 'utf-8'
$env:PYTHONUNBUFFERED = '1'
if ($cfg['DATA_DIR']) { $env:DATA_DIR = $cfg['DATA_DIR'] }
if ($cfg['DATABASE_URL']) { $env:DATABASE_URL = $cfg['DATABASE_URL'] }
if ($cfg['COOKIE_SECURE']) { $env:COOKIE_SECURE = $cfg['COOKIE_SECURE'] }
$env:MCP_MANAGER_HOME = $workDir

$listenPort = [int]$cfg['PORT']
$dataDir = $cfg['DATA_DIR']
$daemonStarted = (Get-Process -Id $PID).StartTime.ToUniversalTime().ToString('o')

function Test-PortOpen {
    param([int]$TargetPort)
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $async = $client.BeginConnect('127.0.0.1', $TargetPort, $null, $null)
        $completed = $async.AsyncWaitHandle.WaitOne(400)
        $open = ($completed -and $client.Connected)
        $client.Close()
        return $open
    } catch {
        return $false
    }
}

function Write-InstanceState {
    param([System.Diagnostics.Process]$Child, [int]$Restarts)
    $state = [ordered]@{
        daemon_pid        = $PID
        daemon_started_at = $daemonStarted
        child_pid         = $Child.Id
        child_started_at  = $Child.StartTime.ToUniversalTime().ToString('o')
        executable        = [IO.Path]::GetFullPath($mmg)
        script_path       = [IO.Path]::GetFullPath($PSCommandPath)
        home_path         = [IO.Path]::GetFullPath($workDir)
        log_path          = [IO.Path]::GetFullPath($logFile)
        port              = $listenPort
        restarts          = $Restarts
    }
    $temporary = "$stateFile.$PID.tmp"
    $state | ConvertTo-Json -Compress | Set-Content -LiteralPath $temporary -Encoding UTF8
    Move-Item -LiteralPath $temporary -Destination $stateFile -Force
}

# ---- 单实例保护：同一端口只允许一个守护进程 ----
$mutexName = 'Local\mmg-daemon-' + $listenPort
$daemonMutex = New-Object System.Threading.Mutex($false, $mutexName)
$hasLock = $false
try { $hasLock = $daemonMutex.WaitOne(0) }
catch [System.Threading.AbandonedMutexException] { $hasLock = $true }
if (-not $hasLock) {
    Write-Log ('已有守护进程在运行（端口 ' + $listenPort + '），本实例退出')
    exit 0
}

# 每次守护启动都视为"希望服务运行"，清掉上一次残留的停止标记
if (Test-Path -LiteralPath $stopFlag) {
    Remove-Item -LiteralPath $stopFlag -Force -ErrorAction SilentlyContinue
    Write-Log '已清除上次残留的用户停止标记'
}

Write-Log ('守护启动 PID=' + $PID + ' 端口=' + $listenPort + ' 数据目录=' + $dataDir + ' 可执行=' + $mmg)

# ---- 登录自启时磁盘可能尚未就绪，先等数据目录可用（最多 120 秒）----
if ($dataDir) {
    $deadline = (Get-Date).AddSeconds(120)
    $waited = 0
    while (-not (Test-Path -LiteralPath $dataDir)) {
        if ((Get-Date) -ge $deadline) {
            Write-Log ('数据目录 120 秒内不可用，仍尝试启动：' + $dataDir)
            break
        }
        Start-Sleep -Seconds 3
        $waited += 3
    }
    if ($waited -gt 0 -and (Test-Path -LiteralPath $dataDir)) {
        Write-Log ('等待 ' + $waited + ' 秒后数据目录就绪')
    }
}

Set-Location -LiteralPath $workDir

# 退避间隔：连续失败逐步拉长，避免崩溃循环里疯狂重启
$backoff = @(5, 10, 20, 30, 60)
$failCount = 0
$portBusy = $false
$restarts = 0

try {
    while ($true) {
        # 端口已被占用（例如服务由控制台手动启动），不要重复拉起，避免双实例抢端口
        if (Test-PortOpen $listenPort) {
            if (-not $portBusy) {
                Write-Log ('端口 ' + $listenPort + ' 已被占用（服务由外部启动），守护进入待机')
                $portBusy = $true
            }
            Start-Sleep -Seconds 10
            continue
        }
        if ($portBusy) {
            Write-Log ('端口 ' + $listenPort + ' 已释放，守护接手看护')
            $portBusy = $false
        }

        $startAt = Get-Date
        $exitCode = $null
        $childPid = 0
        $outStream = $null
        $errStream = $null
        $copyOut = $null
        $copyErr = $null
        $process = $null
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'

        try {
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $mmg
            $psi.Arguments = 'serve'
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.WorkingDirectory = $workDir
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
            $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

            $process = [System.Diagnostics.Process]::Start($psi)
            $childPid = $process.Id
            try { Write-InstanceState $process $restarts }
            catch { Write-Log ('实例状态写入失败：' + $_.Exception.Message) }
            Write-Log ('已拉起 mmg serve，PID=' + $childPid)

            # 输出直接落盘，既留下崩溃现场又不占内存
            try {
                $outStream = [System.IO.File]::Open($childOut, 'Create', 'Write', 'ReadWrite')
                $errStream = [System.IO.File]::Open($childErr, 'Create', 'Write', 'ReadWrite')
                $copyOut = $process.StandardOutput.BaseStream.CopyToAsync($outStream)
                $copyErr = $process.StandardError.BaseStream.CopyToAsync($errStream)
            } catch {
                Write-Log ('子进程输出重定向失败（不影响服务）：' + $_.Exception.Message)
            }

            $process.WaitForExit()
            try { $exitCode = $process.ExitCode } catch { $exitCode = $null }
        } catch {
            Write-Log ('拉起 mmg serve 失败：' + $_.Exception.Message)
        } finally {
            $ErrorActionPreference = $previous
            try { if ($copyOut) { [void]$copyOut.Wait(3000) } } catch { }
            try { if ($copyErr) { [void]$copyErr.Wait(3000) } } catch { }
            try { if ($outStream) { $outStream.Close() } } catch { }
            try { if ($errStream) { $errStream.Close() } } catch { }
            if ($process) { try { $process.Dispose() } catch { } }
        }

        $runtime = [int]((Get-Date) - $startAt).TotalSeconds

        # 用户主动停止（控制台写标记）→ 尊重用户意图，不再拉起
        $stopRequested = $false
        if (Test-Path -LiteralPath $stopFlag) {
            try {
                $age = ((Get-Date) - (Get-Item -LiteralPath $stopFlag -Force).LastWriteTime).TotalSeconds
                if ($age -lt 300) { $stopRequested = $true }
            } catch { }
            Remove-Item -LiteralPath $stopFlag -Force -ErrorAction SilentlyContinue
        }
        if ($stopRequested) {
            Write-Log ('检测到用户主动停止标记（子进程运行 ' + $runtime + ' 秒后退出），守护退出，不自动重启')
            exit 0
        }

        # 稳定运行过 2 分钟视为"这次启动是好的"，退避计数归零
        if ($runtime -ge 120) { $failCount = 0 }
        $failCount++
        $restarts++
        $delay = $backoff[[Math]::Min($failCount - 1, $backoff.Count - 1)]

        $reason = '退出码=' + $exitCode
        if ($exitCode -eq 0) { $reason = '退出码=0（进程自行正常退出，仍按看护策略重启）' }
        Write-Log ('mmg serve 已退出，' + $reason + '，运行 ' + $runtime + ' 秒，第 ' + $failCount + ' 次异常，' + $delay + ' 秒后重启')
        if ($exitCode -ne 0) {
            Write-Log ('崩溃现场见：' + $childErr)
        }
        Start-Sleep -Seconds $delay
    }
} finally {
    if (Test-Path -LiteralPath $stateFile) {
        try {
            $saved = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
            if ([int]$saved.daemon_pid -eq $PID) {
                Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
            }
        } catch { }
    }
    Write-Log ('守护退出 PID=' + $PID)
}