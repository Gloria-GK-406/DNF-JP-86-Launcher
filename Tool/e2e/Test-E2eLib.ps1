<#
.SYNOPSIS
  e2e 脚本库的自检（只支持 Windows PowerShell 5.1）：用合成的进程表检查"要结束哪些进程"的选择规则，
  用本脚本自己启动的 ping 进程检查"先打开句柄、核对、再结束"，并检查 Root 校验。不碰任何别的进程。
  退出码 0：全部通过；1：有失败。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\E2eCommon.ps1')

$script:failures = 0
function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) {
        Write-Host "通过  $Name"
    }
    else {
        $script:failures++
        Write-Host "失败  $Name $Detail"
    }
}

# ---- 1. 选择规则（合成进程表）----

$root = 'C:\e2e-synthetic-root'
$t = Get-Date -Year 2026 -Month 1 -Day 1 -Hour 10 -Minute 0 -Second 0 -Millisecond 0
function Row {
    param([int]$Id, [int]$Parent, [DateTime]$Created, [string]$Name, [string]$Path)
    return [pscustomobject]@{ Pid = $Id; ParentPid = $Parent; Created = $Created; Name = $Name; Path = $Path }
}
$cmd = 'C:\Windows\System32\cmd.exe'
$table = @(
    (Row 4 0 $t.AddDays(-1) 'System' $null),
    # 记录过的外层 cmd 与它的子进程
    (Row 1000 900 $t 'cmd.exe' $cmd),
    (Row 1001 1000 $t.AddSeconds(1) 'Dfo.Launcher.Gateway.exe' "$root\bin\gateway\Dfo.Launcher.Gateway.exe"),
    (Row 1002 1000 $t 'conhost.exe' 'C:\Windows\System32\conhost.exe'),
    # PID 复用：ParentPid 恰好是 1000，创建时间也与 1000 相同
    (Row 1003 1000 $t 'chrome.exe' 'C:\Program Files\Google\Chrome\Application\chrome.exe'),
    # 时间回拨：ParentPid 是 1000，创建时间早于父进程一小时
    (Row 1004 1000 $t.AddHours(-1) 'notepad.exe' 'C:\Windows\notepad.exe'),
    # ShellExecute 带出的 explorer.exe 及其后代（含一个 conhost）
    (Row 1005 1000 $t.AddSeconds(2) 'explorer.exe' 'C:\Windows\explorer.exe'),
    (Row 1006 1005 $t.AddSeconds(3) 'notepad.exe' 'C:\Windows\notepad.exe'),
    (Row 1007 1005 $t.AddSeconds(3) 'conhost.exe' 'C:\Windows\System32\conhost.exe'),
    # 游戏目录里的启动器（父进程已不在）、它的 WebView2，以及一个不在 Root 下的 msedge.exe
    (Row 2000 1999 $t.AddSeconds(10) 'Dfo.Launcher.exe' "$root\game\launcher\app-1.0.0\Dfo.Launcher.exe"),
    (Row 2001 2000 $t.AddSeconds(11) 'msedgewebview2.exe' 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe'),
    (Row 2002 2001 $t.AddSeconds(12) 'msedgewebview2.exe' 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe'),
    (Row 2003 2000 $t.AddSeconds(12) 'msedge.exe' 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'),
    # 记录里的 PID 已被别的 cmd 复用（启动时间不同），它的子进程不在 Root 下
    (Row 3000 900 $t.AddMinutes(5) 'cmd.exe' $cmd),
    (Row 3001 3000 $t.AddMinutes(6) 'node.exe' 'C:\Program Files\nodejs\node.exe'),
    # 记录里的 PID 与时间都对，但可执行文件不同
    (Row 3100 900 $t 'notepad.exe' 'C:\Windows\notepad.exe'),
    # 孤儿：父进程早已退出，PID 1000 被环境进程复用；它创建于 1000 之前，名字在白名单里
    (Row 1008 1000 $t.AddSeconds(-30) 'msedgewebview2.exe' 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe'),
    (Row 1009 1008 $t.AddSeconds(-29) 'msedgewebview2.exe' 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe'),
    # 与环境无关、但名字在白名单里的进程
    (Row 5000 4999 $t 'msedgewebview2.exe' 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe'),
    # 本进程，即使可执行文件在 Root 之下也不收
    (Row $PID 900 $t "self.exe" "$root\bin\self.exe")
)
$records = @(
    [pscustomobject]@{ name = 'gateway'; pid = 1000; startTime = $t.ToUniversalTime().ToString('o'); path = $cmd },
    [pscustomobject]@{ name = 'reused'; pid = 3000; startTime = $t.ToUniversalTime().ToString('o'); path = $cmd },
    [pscustomobject]@{ name = 'wrong-path'; pid = 3100; startTime = $t.ToUniversalTime().ToString('o'); path = $cmd },
    [pscustomobject]@{ name = 'old-record-without-path'; pid = 5000; startTime = $t.ToUniversalTime().ToString('o') }
)

$selected = @(Select-E2eStopTargets -Table $table -Root $root -PathPrefix $root -Records $records)
$ids = @($selected | ForEach-Object { $_.Pid })
Check '选中的正是环境自己的进程' ((($ids | Sort-Object) -join ',') -eq '1000,1001,1002,2000,2001,2002') ("实际：" + ($ids -join ','))
foreach ($case in @(
        @(1003, 'PID 复用且创建时间相等的 chrome.exe'),
        @(1004, '时间回拨的 notepad.exe'),
        @(1005, '作为后代的 explorer.exe'),
        @(1006, 'explorer.exe 的后代'),
        @(1007, 'explorer.exe 下的 conhost.exe'),
        @(2003, '不在 Root 下的 msedge.exe'),
        @(1008, '父 PID 被复用后挂过来的孤儿 msedgewebview2.exe'),
        @(1009, '孤儿 msedgewebview2.exe 的子进程'),
        @(3000, 'PID 被复用的记录'),
        @(3001, '被复用记录的子进程'),
        @(3100, '可执行文件不符的记录'),
        @(5000, '无关的 msedgewebview2.exe 与没有 path 的旧记录'),
        @($PID, '本进程'))) {
    Check ("不选中：" + $case[1]) (-not ($ids -contains $case[0]))
}
function IndexOf { param([int]$Id) return [Array]::IndexOf([int[]]$ids, $Id) }
Check '先子后父：网关与 conhost 在外层 cmd 之前' ((IndexOf 1001) -lt (IndexOf 1000) -and (IndexOf 1002) -lt (IndexOf 1000))
Check '先子后父：WebView2 孙进程、子进程、启动器' ((IndexOf 2002) -lt (IndexOf 2001) -and (IndexOf 2001) -lt (IndexOf 2000))

$onlyRecord = @(Select-E2eStopTargets -Table $table -Root $root -Records @($records[0]))
Check '只给记录时（冒牌网关的用法）只选记录及其后代' ((($onlyRecord | ForEach-Object { $_.Pid } | Sort-Object) -join ',') -eq '1000,1001,1002')

Check '同一时刻：字符串与 DateTime' (Test-E2eSameInstant $t.ToUniversalTime().ToString('o') $t)
Check '相差 1 毫秒不算同一时刻' (-not (Test-E2eSameInstant $t $t.AddMilliseconds(1)))

# ---- 2. 先打开句柄、核对、再结束（只用本脚本启动的 ping）----

$ping = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\PING.EXE') -ArgumentList '-n 60 127.0.0.1' -WindowStyle Hidden -PassThru
try {
    $null = $ping.Handle
    Start-Sleep -Milliseconds 300
    $real = Get-E2eProcessTable | Where-Object { $_.Pid -eq $ping.Id }
    Check '能在快照中找到 ping' ($null -ne $real)

    $shifted = Row $real.Pid $real.ParentPid $real.Created.AddMilliseconds(5) $real.Name $real.Path
    $result = @(Stop-E2eProcessRows -Rows @($shifted))
    Check '启动时间不符：跳过且进程仍在' ($result[0].Status -eq 'skipped' -and -not $ping.HasExited)

    $wrongPath = Row $real.Pid $real.ParentPid $real.Created $real.Name 'C:\Windows\notepad.exe'
    $result = @(Stop-E2eProcessRows -Rows @($wrongPath))
    Check '可执行文件不符：跳过且进程仍在' ($result[0].Status -eq 'skipped' -and -not $ping.HasExited)

    $result = @(Stop-E2eProcessRows -Rows @($real) -DryRun)
    Check 'DryRun：只列出，进程仍在' ($result[0].Status -eq 'would-stop' -and -not $ping.HasExited)

    $result = @(Stop-E2eProcessRows -Rows @($real))
    $exited = $ping.WaitForExit(5000)
    Check '核对通过：用句柄结束' ($result[0].Status -eq 'stopped' -and $exited)

    $result = @(Stop-E2eProcessRows -Rows @($real))
    Check '已退出的进程：跳过' ($result[0].Status -eq 'skipped')

    $record = [pscustomobject]@{ pid = $ping.Id; startTime = $ping.StartTime.ToUniversalTime().ToString('o'); path = $real.Path }
    Check '已退出的记录：Get-E2eRecordedProcess 返回 null' ($null -eq (Get-E2eRecordedProcess $record))
}
finally {
    if (-not $ping.HasExited) { $ping.Kill() }
    $ping.Dispose()
}

# ---- 3. Root 校验 ----

function Throws {
    param([scriptblock]$Action)
    try { & $Action; return $false } catch { return $true }
}
$repo = $global:DfoE2eRepoRoot.TrimEnd('\')
Check 'Root 为仓库目录：拒绝' (Throws { Assert-E2eRoot -Root $repo })
Check 'Root 为仓库的上级：拒绝' (Throws { Assert-E2eRoot -Root (Split-Path -Parent $repo) })
Check 'Root 为盘符根：拒绝' (Throws { Assert-E2eRoot -Root ([IO.Path]::GetPathRoot($repo)) })
$temp = Join-Path ([IO.Path]::GetTempPath()) ('dfo-e2e-libtest-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    Check '没有标记文件：要求标记时拒绝' (Throws { Assert-E2eRoot -Root $temp -RequireMarker })
    Check '没有标记文件：不要求标记时通过' (-not (Throws { Assert-E2eRoot -Root $temp }))
    Set-Content -LiteralPath (Join-Path $temp $global:DfoE2eRootMarker) -Value 'x'
    Check '有标记文件：通过' (-not (Throws { Assert-E2eRoot -Root $temp -RequireMarker }))
    $stop = Join-Path $PSScriptRoot 'Stop-LocalEnvironment.ps1'
    Remove-Item -LiteralPath (Join-Path $temp $global:DfoE2eRootMarker)
    & $stop -Root $temp | Out-Null
    Check '停止脚本：没有标记文件时退出码 2' ($LASTEXITCODE -eq 2)
    & $stop -Root $repo | Out-Null
    Check '停止脚本：Root 为仓库目录时退出码 2' ($LASTEXITCODE -eq 2)
}
finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}

Write-Host ''
if ($script:failures -gt 0) {
    Write-Host "共 $script:failures 项失败。"
    exit 1
}
Write-Host '全部通过。'
exit 0
