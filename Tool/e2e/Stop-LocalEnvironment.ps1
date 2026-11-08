<#
.SYNOPSIS
  停止本地 e2e 环境。只支持 Windows PowerShell 5.1。

.DESCRIPTION
  要结束的进程（Select-E2eStopTargets）：
    - pids.json 记录的进程（mock CDN、mock 服务端、网关、冒牌网关外层的 cmd.exe，文件占用进程），
      PID、启动时间（误差小于 1 毫秒）、可执行文件三者都与记录一致才算；
    - 可执行文件位于 Root 之下的进程（游戏目录里的引导器、启动器、假 DNF.exe，bin 下的各服务）；
    - 以上进程沿父子关系向下的后代中，可执行文件在 Root 之下的，以及 conhost.exe、msedgewebview2.exe。
  结束前对每个进程先打开句柄、再用句柄核对启动时间与可执行文件，核对通过后对 Process 对象调用 Kill()，不按 PID 结束。
  可以重复执行；没有可结束的进程时什么也不做。

.PARAMETER Root
  环境根目录，默认 <仓库>/artifacts/e2e。必须带启动脚本创建的标记文件，且不能是仓库目录、它的上级或盘符根。

.PARAMETER DryRun
  只列出将要结束的进程（已逐个打开句柄核对），不结束任何进程。

.OUTPUTS
  退出码 0：结束后没有残留（DryRun 时为列出成功）；1：仍有进程没能结束；2：Root 校验不通过，未结束任何进程。
#>
[CmdletBinding()]
param(
    [string]$Root,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\E2eCommon.ps1')

$Root = Resolve-E2eRoot $Root
try {
    Assert-E2eRoot -Root $Root
}
catch {
    Write-Host ("拒绝停止：{0}" -f $_.Exception.Message)
    exit 2
}
if (-not (Test-Path -LiteralPath $Root)) {
    Write-Host "环境目录不存在，无需停止：$Root"
    exit 0
}
try {
    Assert-E2eRoot -Root $Root -RequireMarker
}
catch {
    Write-Host ("拒绝停止：{0}" -f $_.Exception.Message)
    exit 2
}

function Get-Plan {
    return @(Select-E2eStopTargets -Table (Get-E2eProcessTable) -Root $Root -PathPrefix $Root -Records @(Read-E2ePidRecords $Root))
}

function Format-Row {
    param($Row)
    return ("{0} ({1}) {2}" -f $Row.Name, $Row.Pid, $Row.Path)
}

if ($DryRun) {
    $results = @(Stop-E2eProcessRows -Rows (Get-Plan) -DryRun)
    $will = @($results | Where-Object { $_.Status -eq 'would-stop' })
    Write-Host ("将结束 {0} 个进程（先子后父）：" -f $will.Count)
    foreach ($row in $will) { Write-Host ('  ' + (Format-Row $row)) }
    foreach ($row in $results | Where-Object { $_.Status -eq 'skipped' }) { Write-Host ('  跳过（核对不通过或已退出）：' + (Format-Row $row)) }
    exit 0
}

$stopped = New-Object System.Collections.Generic.List[string]
$deadline = [DateTime]::UtcNow.AddSeconds(20)
do {
    $plan = Get-Plan
    if ($plan.Count -eq 0) { break }
    foreach ($result in (Stop-E2eProcessRows -Rows $plan)) {
        if ($result.Status -eq 'stopped') {
            $label = Format-Row $result
            if (-not $stopped.Contains($label)) { $stopped.Add($label) }
        }
    }
    Start-Sleep -Milliseconds 500
} while ([DateTime]::UtcNow -lt $deadline)

$remaining = Get-Plan
if ($stopped.Count -gt 0) {
    Write-Host ("已结束 {0} 个进程：" -f $stopped.Count)
    foreach ($label in $stopped) { Write-Host ('  ' + $label) }
}
else {
    Write-Host '没有正在运行的环境进程。'
}

if ($remaining.Count -gt 0) {
    Write-Host '仍有进程没能结束：'
    foreach ($row in $remaining) { Write-Host ('  ' + (Format-Row $row)) }
    exit 1
}

$pidsPath = Get-E2ePidsPath $Root
if (Test-Path -LiteralPath $pidsPath) {
    Remove-Item -LiteralPath $pidsPath -Force
}
Write-Host "环境已停止：$Root"
exit 0
