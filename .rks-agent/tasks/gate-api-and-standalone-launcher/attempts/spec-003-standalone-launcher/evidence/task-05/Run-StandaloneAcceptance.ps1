<#
.SYNOPSIS
  单机启动器实际运行验收（spec-003 AC-007）。只支持 Windows PowerShell 5.1。

.DESCRIPTION
  在临时目录中组成游戏目录并实际运行单机版：
    1. 自包含发布单机版；把假游戏发布成自包含单文件 DNF.exe；发布 mock 服务端。
    2. 启动 mock 服务端（token 运行时随机生成，经环境变量 DFO_MOCK_SERVER_TOKEN 传入）。
    3. 覆盖部署：先放入旧版单机启动器的文件（从 OldLauncherSource 只读复制），再放入假 DNF.exe，
       然后按 Document/StandaloneLauncher.md 第 6 节先删旧文件、再拷新产物，写入新格式 Launcher.ini。
    4. 启动单机版（WebView2 远程调试端口 + 临时用户数据目录），用 Tool/e2e/launcher_cdp.py 驱动：
       服务器正常 → 注册 → 登录（记住）→ 开始游戏 → 假游戏记录参数 → 窗口关闭。
    5. 让假游戏自行退出；把 Token 改成另一个随机值，再启动单机版，确认显示 token 错误，再关闭。
    6. 结束 mock 服务端；写出证据；在证据中搜索 token 与密码。
  只结束本脚本启动、并按 PID、创建时间、可执行文件核对过的进程；不按进程名结束任何进程。
  证据（run.md、DOM 状态 JSON、截图等）写到本脚本所在目录，token 与密码一律替换为 ***。

.PARAMETER Root
  临时根目录，默认 <仓库>\artifacts\standalone-e2e\run，必须位于 <仓库>\artifacts 之下。结束后删除（KeepTemp 时保留）。

.PARAMETER OldLauncherSource
  旧版单机启动器所在目录，只读复制其中的启动器文件。默认 E:\Project\DNF\DNFClient-OneKey。

.PARAMETER KeepTemp
  结束后保留临时根目录。

.OUTPUTS
  退出码 0：全部检查通过；1：有检查失败；2：前置条件不满足（未启动任何进程）。
#>
[CmdletBinding()]
param(
    [string]$Root,
    [string]$OldLauncherSource = 'E:\Project\DNF\DNFClient-OneKey',
    [switch]$KeepTemp
)

$ErrorActionPreference = 'Stop'
$evidence = $PSScriptRoot
$repo = [IO.Path]::GetFullPath((& git -C $PSScriptRoot rev-parse --show-toplevel))
. (Join-Path $repo 'Tool\e2e\lib\E2eCommon.ps1')

$utf8 = New-Object System.Text.UTF8Encoding($false)
$savedOutputEncoding = $null
try {
    $savedOutputEncoding = [Console]::OutputEncoding
    [Console]::OutputEncoding = $utf8
}
catch { }

function Restore-OutputEncoding {
    if ($null -ne $savedOutputEncoding) { try { [Console]::OutputEncoding = $savedOutputEncoding } catch { } }
}

# ---------------- 记录与断言 ----------------

$checks = New-Object System.Collections.Generic.List[object]
$owned = New-Object System.Collections.Generic.List[object]
$notes = New-Object System.Collections.Generic.List[string]
$secrets = New-Object System.Collections.Generic.List[string]

function Protect-Text {
    param([string]$Text)
    if ($null -eq $Text) { return $null }
    foreach ($secret in $secrets) {
        if (-not [string]::IsNullOrEmpty($secret)) { $Text = $Text.Replace($secret, '***') }
    }
    return $Text
}

function Add-Check {
    param([string]$Id, [string]$Name, [bool]$Pass, [string]$Detail = '')
    $checks.Add([pscustomobject]@{ Id = $Id; Name = $Name; Pass = $Pass; Detail = (Protect-Text $Detail) })
    Write-Host ("[{0}] {1} {2} {3}" -f ($(if ($Pass) { 'PASS' } else { 'FAIL' })), $Id, $Name, (Protect-Text $Detail))
}

function Add-Note {
    param([string]$Text)
    $notes.Add((Protect-Text $Text))
    Write-Host ('  ' + (Protect-Text $Text))
}

function Write-Evidence {
    param([string]$Name, [string]$Text)
    Write-E2eText -Path (Join-Path $evidence $Name) -Text (Protect-Text $Text)
}

function New-Secret {
    $buffer = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($buffer) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($buffer)
}

function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Read-SharedText {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    $stream = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    try {
        $reader = New-Object IO.StreamReader($stream, $utf8)
        return $reader.ReadToEnd()
    }
    finally { $stream.Dispose() }
}

# ---------------- 自有进程 ----------------

# 启动一个进程并记录 PID、创建时间、可执行文件；保留 Process 对象（句柄打开期间 PID 不会被复用）。
function Start-OwnedProcess {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory,
        [hashtable]$Environment = @{},
        [string]$StdOut,
        [string]$StdErr
    )
    $saved = @{}
    foreach ($key in $Environment.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, [string]$Environment[$key], 'Process')
    }
    try {
        $startArgs = @{ FilePath = $FilePath; WorkingDirectory = $WorkingDirectory; PassThru = $true }
        if ($Arguments.Count -gt 0) { $startArgs.ArgumentList = (Join-E2eArguments $Arguments) }
        if ($StdOut) {
            $startArgs.RedirectStandardOutput = $StdOut
            $startArgs.RedirectStandardError = $StdErr
            $startArgs.WindowStyle = 'Hidden'
        }
        $process = Start-Process @startArgs
    }
    finally {
        foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
    }
    $null = $process.Handle
    $record = [pscustomobject]@{
        Name      = $Name
        Pid       = $process.Id
        StartTime = $process.StartTime.ToUniversalTime().ToString('o')
        Path      = [DfoE2e.ProcessImage]::Get($process.Handle)
        Process   = $process
        Outcome   = 'running'
        ExitCode  = $null
        Gone      = $false
    }
    if (-not (Test-E2eSamePath $record.Path $FilePath)) {
        throw ("{0} 的可执行文件与预期不符：{1}" -f $Name, $record.Path)
    }
    $owned.Add($record)
    Add-Note ("启动 {0}：PID {1}，创建时间 {2}，{3}" -f $Name, $record.Pid, $record.StartTime, $record.Path)
    return $record
}

# 登记一个由自有进程拉起的进程（假游戏）：先打开句柄，再核对可执行文件与创建时间下限。
function Register-OwnedProcess {
    param([string]$Name, [int]$ProcessId, [string]$ExpectedPath, [DateTime]$NotBeforeUtc)
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) { return $null }
    $null = $process.Handle
    $path = [DfoE2e.ProcessImage]::Get($process.Handle)
    $start = $process.StartTime.ToUniversalTime()
    if (-not (Test-E2eSamePath $path $ExpectedPath) -or $start -lt $NotBeforeUtc.AddSeconds(-1)) {
        $process.Dispose()
        return $null
    }
    $record = [pscustomobject]@{
        Name = $Name; Pid = $process.Id; StartTime = $start.ToString('o'); Path = $path
        Process = $process; Outcome = 'running'; ExitCode = $null; Gone = $false
    }
    $owned.Add($record)
    Add-Note ("登记 {0}：PID {1}，创建时间 {2}，{3}" -f $Name, $record.Pid, $record.StartTime, $record.Path)
    return $record
}

function Wait-OwnedExit {
    param($Record, [int]$TimeoutMilliseconds)
    if ($Record.Process.WaitForExit($TimeoutMilliseconds)) {
        $Record.Process.WaitForExit()
        if ($Record.Outcome -eq 'running') { $Record.Outcome = 'exited' }
        try { $Record.ExitCode = $Record.Process.ExitCode } catch { $Record.ExitCode = $null }
        return $true
    }
    return $false
}

# 结束一个自有进程：重新按 PID 打开句柄，核对创建时间与可执行文件，通过后才 Kill()。
function Stop-OwnedProcess {
    param($Record)
    $Record.Process.Refresh()
    if ($Record.Process.HasExited) {
        if ($Record.Outcome -eq 'running') { $Record.Outcome = 'exited' }
        return
    }
    $verified = Open-E2eVerifiedProcess -ProcessId $Record.Pid -StartTime $Record.StartTime -Path $Record.Path
    if ($null -eq $verified) {
        $Record.Outcome = 'verify-failed'
        Add-Note ("{0}（PID {1}）身份核对不通过，未结束。" -f $Record.Name, $Record.Pid)
        return
    }
    try {
        $verified.Kill()
        $null = $verified.WaitForExit(10000)
        $Record.Outcome = 'killed-after-verify'
        Add-Note ("已结束 {0}（PID {1}，核对 PID、创建时间、可执行文件后 Kill）。" -f $Record.Name, $Record.Pid)
    }
    finally { $verified.Dispose() }
}

# 确认自有进程已不在：持有的句柄显示已退出，且按 PID 找不到创建时间与可执行文件都相同的进程。
function Test-OwnedGone {
    param($Record)
    $Record.Process.Refresh()
    if (-not $Record.Process.HasExited) { return $false }
    $again = Open-E2eVerifiedProcess -ProcessId $Record.Pid -StartTime $Record.StartTime -Path $Record.Path
    if ($null -ne $again) { $again.Dispose(); return $false }
    $Record.Gone = $true
    return $true
}

# 用户数据目录在本次临时目录下的 WebView2 进程（命令行带 --user-data-dir=<临时目录>）。
function Get-OwnedWebView {
    param([string]$UserDataFolder)
    return @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'msedgewebview2.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($UserDataFolder, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
}

function Wait-WebViewGone {
    param([string]$UserDataFolder, [int]$TimeoutSeconds = 20)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $left = @(Get-OwnedWebView $UserDataFolder)
        if ($left.Count -eq 0) { return $true }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    return $false
}

# ---------------- CDP ----------------

$python = (Get-Command python -ErrorAction SilentlyContinue)
$cdpScript = Join-Path $repo 'Tool\e2e\launcher_cdp.py'
$script:cdpPort = 0

function Invoke-Cdp {
    param([string[]]$CdpArguments)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $python.Source
    $psi.Arguments = Join-E2eArguments (@($cdpScript, '--port', [string]$script:cdpPort) + $CdpArguments)
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = $utf8
    $psi.StandardErrorEncoding = $utf8
    $psi.EnvironmentVariables['PYTHONIOENCODING'] = 'utf-8'
    $process = [System.Diagnostics.Process]::Start($psi)
    try {
        $errorTask = $process.StandardError.ReadToEndAsync()
        $out = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        return [pscustomobject]@{ Code = $process.ExitCode; Out = $out; Err = $errorTask.Result }
    }
    finally { $process.Dispose() }
}

function Invoke-CdpChecked {
    param([string[]]$CdpArguments)
    $result = Invoke-Cdp $CdpArguments
    if ($result.Code -ne 0) {
        throw ("launcher_cdp.py {0} 失败（{1}）：{2}{3}" -f $CdpArguments[0], $result.Code, $result.Out, $result.Err)
    }
    return $result
}

function Get-UiState {
    param([string]$EvidenceName)
    $result = Invoke-CdpChecked @('state')
    if ($EvidenceName) { Write-Evidence $EvidenceName $result.Out }
    return ($result.Out | ConvertFrom-Json)
}

function Wait-Ui {
    param([string]$Expression, [int]$TimeoutSeconds = 30)
    return (Invoke-CdpChecked @('wait-js', $Expression, '--timeout', [string]$TimeoutSeconds))
}

function Save-Shot {
    param([string]$Name)
    $null = Invoke-CdpChecked @('shot', (Join-Path $evidence $Name))
    Add-Note ("截图 {0}" -f $Name)
}

# ---------------- 旧版启动器文件 ----------------

# 旧版单机启动器自带的文件（相对游戏目录）：四个启动器文件、Dfo.Launcher.deps.json 列出的文件、
# 语言目录中与这些程序集同名的 *.resources.dll（WPF 语言资源，deps.json 不列）。清单规则与文档第 6 节相同；
# 这里只用来从旧版目录只读复制、以及核对删除结果，删除本身执行文档中的脚本原文。
function Get-OldLauncherFiles {
    param([string]$Directory)
    $json = [IO.File]::ReadAllText((Join-Path $Directory 'Dfo.Launcher.deps.json')) | ConvertFrom-Json
    $files = New-Object System.Collections.Generic.List[string]
    foreach ($name in 'Dfo.Launcher.exe', 'Dfo.Launcher.deps.json', 'Dfo.Launcher.runtimeconfig.json', 'Dfo.Launcher.pdb') {
        $files.Add($name)
    }
    foreach ($library in $json.targets.($json.runtimeTarget.name).PSObject.Properties) {
        foreach ($kind in 'runtime', 'native', 'resources') {
            if ($library.Value.$kind) {
                foreach ($entry in $library.Value.$kind.PSObject.Properties) { $files.Add($entry.Name.Replace('/', '\')) }
            }
        }
    }
    $assemblies = @($files | Where-Object { $_ -like '*.dll' } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
    foreach ($culture in Get-ChildItem -LiteralPath $Directory -Directory | Where-Object { $_.Name -cmatch '^[a-z]{2}(-[A-Za-z]{2,4})?$' }) {
        foreach ($resource in Get-ChildItem -LiteralPath $culture.FullName -File -Filter '*.resources.dll') {
            if ($assemblies -contains $resource.Name.Substring(0, $resource.Name.Length - '.resources.dll'.Length)) {
                $files.Add($culture.Name + '\' + $resource.Name)
            }
        }
    }
    return @($files | Select-Object -Unique)
}

function Get-RelativeFiles {
    param([string]$Directory)
    $prefix = $Directory.TrimEnd('\') + '\'
    return @(Get-ChildItem -LiteralPath $Directory -Recurse -File | ForEach-Object { $_.FullName.Substring($prefix.Length) })
}

# ---------------- 前置检查 ----------------

if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Join-Path $repo 'artifacts\standalone-e2e\run' }
$Root = [IO.Path]::GetFullPath($Root)
$artifacts = (Join-Path $repo 'artifacts').TrimEnd('\') + '\'
$marker = Join-Path $Root '.dfo-standalone-e2e-root'
$precondition = $null
if (-not $Root.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase)) {
    $precondition = "Root 必须位于 $artifacts 之下：$Root"
}
elseif ((Test-Path -LiteralPath $Root) -and -not (Test-Path -LiteralPath $marker)) {
    $precondition = "Root 已存在且不是本脚本创建的目录：$Root"
}
elseif ($null -eq $python) {
    $precondition = '找不到 python。'
}
elseif (-not (Test-Path -LiteralPath (Join-Path $OldLauncherSource 'Dfo.Launcher.deps.json'))) {
    $precondition = "旧版启动器目录缺少 Dfo.Launcher.deps.json：$OldLauncherSource"
}
else {
    $ErrorActionPreference = 'Continue'
    & $python.Source -c 'import websocket' 2>$null | Out-Null
    $probeExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($probeExit -ne 0) { $precondition = 'Python 缺少 websocket-client。' }
}
if ($null -eq $precondition -and (Test-Path -LiteralPath $Root)) {
    $leftover = @(Select-E2eStopTargets -Table (Get-E2eProcessTable) -Root $Root -PathPrefix $Root)
    if ($leftover.Count -gt 0) {
        $precondition = "Root 下仍有进程在运行（PID {0}），请先处理。" -f (($leftover | ForEach-Object { $_.Pid }) -join ', ')
    }
}
if ($null -ne $precondition) {
    Write-Host ("前置条件不满足：{0}" -f $precondition)
    Restore-OutputEncoding
    exit 2
}

if (Test-Path -LiteralPath $Root) { Remove-Item -LiteralPath $Root -Recurse -Force }
New-Item -ItemType Directory -Path $Root -Force | Out-Null
Write-E2eText -Path $marker -Text 'standalone-e2e'
$dirs = @{
    publish = Join-Path $Root 'publish'
    fake    = Join-Path $Root 'fake'
    mocks   = Join-Path $Root 'mocks'
    game    = Join-Path $Root 'game'
    webview = Join-Path $Root 'webview2'
    logs    = Join-Path $Root 'logs'
}
foreach ($dir in $dirs.Values) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
Get-ChildItem -LiteralPath $evidence -File | Where-Object { $_.Name -ne (Split-Path -Leaf $PSCommandPath) } | Remove-Item -Force

$token = New-Secret
$badToken = New-Secret
$password = 'Pw-' + (New-E2eSecret -Bytes 8)
$account = 'e2e' + (New-E2eSecret -Bytes 3)
$secrets.Add($token); $secrets.Add($badToken); $secrets.Add($password)
$channelPort = 17001
$localAppDataDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DfoLauncherLocal'
$localAppDataBefore = Test-Path -LiteralPath $localAppDataDir
$startedAt = [DateTime]::UtcNow
$deploy = [ordered]@{}
$failure = $null

Add-Note ("临时根目录 {0}；账号 {1}；token 长度 {2}；运行开始 {3:o}" -f $Root, $account, $token.Length, $startedAt)

try {
    # ---------- 1. 发布 ----------
    $common = @('-c', 'Release', '--disable-build-servers', '-nodeReuse:false')
    $null = Invoke-E2eNative -Name 'publish-standalone' -FilePath 'dotnet' -LogDirectory $dirs.logs -Arguments (@(
        'publish', 'Launcher\Dfo.Launcher.Standalone', '-r', 'win-x64', '--self-contained', 'true', '-o', $dirs.publish) + $common)
    $null = Invoke-E2eNative -Name 'publish-fakegame' -FilePath 'dotnet' -LogDirectory $dirs.logs -Arguments (@(
        'publish', 'Launcher\Dfo.Launcher.FakeGame', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-o', $dirs.fake) + $common)
    $null = Invoke-E2eNative -Name 'publish-mocks' -FilePath 'dotnet' -LogDirectory $dirs.logs -Arguments (@(
        'publish', 'Launcher\Dfo.Launcher.Mocks', '-o', $dirs.mocks) + $common)
    $newFiles = Get-RelativeFiles $dirs.publish
    Add-Check 'P-1' '单机版自包含发布产物齐全' ((Test-Path (Join-Path $dirs.publish 'DfoLauncherLocal.exe')) -and
        (Test-Path (Join-Path $dirs.publish 'wwwroot\index.html')) -and (Test-Path (Join-Path $dirs.publish 'hostfxr.dll')) -and
        (Test-Path (Join-Path $dirs.publish 'Launcher.ini.example'))) ("{0} 个文件" -f $newFiles.Count)
    Add-Check 'P-2' '假游戏发布为单文件 DNF.exe' (Test-Path (Join-Path $dirs.fake 'DNF.exe')) ''

    # ---------- 2. mock 服务端 ----------
    $mock = Start-OwnedProcess -Name 'mock 服务端' -FilePath (Join-Path $dirs.mocks 'Dfo.Launcher.Mocks.exe') `
        -Arguments @('gameserver', '--port', '0', '--pvf', ('0' * 64), '--channel-host', '127.0.0.1', '--channel-port', [string]$channelPort) `
        -WorkingDirectory $dirs.mocks -Environment @{ DFO_MOCK_SERVER_TOKEN = $token } `
        -StdOut (Join-Path $dirs.logs 'mock.out.log') -StdErr (Join-Path $dirs.logs 'mock.err.log')
    $mockUrl = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $deadline -and $null -eq $mockUrl) {
        $text = Read-SharedText (Join-Path $dirs.logs 'mock.out.log')
        if ($text -match 'listening:\s*(http://127\.0\.0\.1:\d+)') { $mockUrl = $Matches[1] }
        elseif ($mock.Process.HasExited) { throw ('mock 服务端提前退出：' + (Read-SharedText (Join-Path $dirs.logs 'mock.err.log'))) }
        else { Start-Sleep -Milliseconds 250 }
    }
    if ($null -eq $mockUrl) { throw '等待 mock 服务端 listening 超时。' }
    Add-Note ("mock 服务端地址 {0}" -f $mockUrl)

    # ---------- 3. 覆盖部署 ----------
    $game = $dirs.game
    $oldFiles = Get-OldLauncherFiles $OldLauncherSource
    foreach ($file in $oldFiles) {
        $target = Join-Path $game $file
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Copy-Item -LiteralPath (Join-Path $OldLauncherSource $file) -Destination $target
    }
    # 旧版 Launcher.ini 只有 BaseUrl（与 OneKey 中旧版的 Launcher.ini.example 同格式）。
    Write-E2eText -Path (Join-Path $game 'Launcher.ini') -Text "[Launcher]`r`nBaseUrl=http://127.0.0.1:18080/`r`n"
    Copy-Item -LiteralPath (Join-Path $OldLauncherSource 'Launcher.ini.example') -Destination (Join-Path $game 'Launcher.ini.example')
    Copy-Item -LiteralPath (Join-Path $dirs.fake 'DNF.exe') -Destination (Join-Path $game 'DNF.exe')
    $oldPlaced = @($oldFiles | Where-Object { Test-Path -LiteralPath (Join-Path $game $_) -PathType Leaf })
    $deploy.oldLauncherSource = $OldLauncherSource
    $deploy.oldFilesListed = $oldFiles.Count
    $deploy.oldFilesPlaced = $oldPlaced.Count
    $deploy.oldCultureDirectories = @($oldFiles | Where-Object { $_.Contains('\') } | ForEach-Object { $_.Split('\')[0] } | Select-Object -Unique)
    Add-Check 'D-1' '游戏目录预置旧版单机启动器文件' ($oldPlaced.Count -eq $oldFiles.Count -and
        (Test-Path (Join-Path $game 'Dfo.Launcher.exe')) -and (Test-Path (Join-Path $game 'hostfxr.dll'))) ("{0}/{1} 个" -f $oldPlaced.Count, $oldFiles.Count)

    # 按文档：执行 Document/StandaloneLauncher.md 第 6 节的删除脚本（原文取出，只把 $game 换成本次的游戏目录），
    # 再拷入新产物，最后改写 Launcher.ini。
    $doc = [IO.File]::ReadAllText((Join-Path $repo 'Document\StandaloneLauncher.md'), $utf8)
    $match = [regex]::Match($doc, '(?s)## 6\. 覆盖旧版单机启动器.*?```powershell\r?\n(.*?)```')
    if (-not $match.Success) { throw '文档第 6 节中找不到 PowerShell 脚本。' }
    $snippet = (($match.Groups[1].Value -split "`r?`n") | ForEach-Object { $_ -replace '^   ', '' }) -join "`r`n"
    $gameLine = "`$game = 'D:\DNF'   # 游戏目录"
    if (-not $snippet.Contains($gameLine)) { throw '文档脚本的第一行不是预期的 $game 赋值。' }
    $snippet = $snippet.Replace($gameLine, ("`$game = '{0}'" -f $game.Replace("'", "''")))
    Write-E2eText -Path (Join-Path $dirs.logs 'deploy-from-doc.ps1') -Text $snippet
    $deleteList = Get-OldLauncherFiles $game
    $before = @($deleteList | Where-Object { Test-Path -LiteralPath (Join-Path $game $_) -PathType Leaf }).Count
    & ([scriptblock]::Create($snippet))
    $afterDelete = @($deleteList | Where-Object { Test-Path -LiteralPath (Join-Path $game $_) })
    $removed = $before - $afterDelete.Count
    $deploy.deleteScript = 'Document/StandaloneLauncher.md 第 6 节步骤 2 的脚本（原文执行）'
    $deploy.cultureDirectoriesLeft = @($deploy.oldCultureDirectories | Where-Object { Test-Path -LiteralPath (Join-Path $game $_) })
    $deploy.deleteListCount = $deleteList.Count
    $deploy.removed = $removed
    Add-Check 'D-2' '执行文档第 6 节脚本删除旧版启动器文件' ($removed -eq $oldFiles.Count -and $afterDelete.Count -eq 0 -and
        @($deploy.cultureDirectoriesLeft).Count -eq 0 -and (Test-Path (Join-Path $game 'DNF.exe')) -and (Test-Path (Join-Path $game 'Launcher.ini'))) `
        ("删除 {0} 个，残留 {1} 个，语言目录残留 {2} 个；DNF.exe、Launcher.ini 保留" -f $removed, $afterDelete.Count, @($deploy.cultureDirectoriesLeft).Count)
    & robocopy $dirs.publish $game /E /NFL /NDL /NJH /NJS /NP | Out-Null
    $robocopyExit = $LASTEXITCODE
    if ($robocopyExit -ge 8) { throw "robocopy 失败，退出码 $robocopyExit" }
    Write-E2eText -Path (Join-Path $game 'Launcher.ini') -Text ("[Launcher]`r`nBaseUrl={0}/`r`nToken={1}`r`n" -f $mockUrl, $token)
    $newSet = @{}
    foreach ($file in $newFiles) { $newSet[$file.ToLowerInvariant()] = $true }
    $oldOnly = @($oldFiles | Where-Object { -not $newSet.ContainsKey($_.ToLowerInvariant()) })
    $oldOnlyLeft = @($oldOnly | Where-Object { Test-Path -LiteralPath (Join-Path $game $_) })
    $deploy.newFiles = $newFiles.Count
    $deploy.robocopyExit = $robocopyExit
    $deploy.oldOnlyFiles = $oldOnly
    $deploy.oldOnlyLeft = $oldOnlyLeft
    Add-Check 'D-3' '覆盖部署后只剩新产物' ((Test-Path (Join-Path $game 'DfoLauncherLocal.exe')) -and $oldOnlyLeft.Count -eq 0 -and
        -not (Test-Path (Join-Path $game 'Dfo.Launcher.exe')) -and -not (Test-Path (Join-Path $game 'Dfo.Launcher.runtimeconfig.json'))) `
        ("新产物 {0} 个；旧版独有文件 {1} 个，残留 {2} 个" -f $newFiles.Count, $oldOnly.Count, $oldOnlyLeft.Count)
    Write-Evidence 'launcher-ini.redacted.txt' ([IO.File]::ReadAllText((Join-Path $game 'Launcher.ini')))

    # ---------- 4. 运行单机版：服务器正常 → 注册 → 登录 → 开始游戏 ----------
    $script:cdpPort = Get-FreePort
    $launcherEnv = @{
        WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=$($script:cdpPort)"
        WEBVIEW2_USER_DATA_FOLDER             = $dirs.webview
    }
    $launcher1 = Start-OwnedProcess -Name '单机版（第 1 次）' -FilePath (Join-Path $game 'DfoLauncherLocal.exe') -WorkingDirectory $game -Environment $launcherEnv
    $null = Invoke-CdpChecked @('wait-page', '--timeout', '60')
    $null = Wait-Ui "document.querySelector('.srv span') && document.querySelector('.srv span').textContent.trim() === '服务器正常'" 30
    $state = Get-UiState 'dom-01-ready.json'
    Save-Shot '01-ready.jpg'
    Add-Check 'R-1' '服务器状态正常' ($state.server.label -eq '服务器正常' -and $state.server.s -eq 'ok' -and $state.title -eq '服务器正常' -and
        -not $state.retry -and @($state.sub).Count -eq 0) ("胶囊 {0}，标题 {1}" -f $state.server.label, $state.title)
    Add-Check 'R-2' 'WebView2 用户数据在临时目录' (Test-Path (Join-Path $dirs.webview 'EBWebView')) $dirs.webview

    $null = Invoke-CdpChecked @('click', '.acct .linkbtn', '--text', '注册账号')
    $null = Wait-Ui "document.querySelector('.acct h2') && document.querySelector('.acct h2').textContent.trim() === '注册账号'" 10
    $null = Invoke-CdpChecked @('input', '#reg-id', $account)
    $null = Invoke-CdpChecked @('input', '#reg-pwd', $password)
    $null = Invoke-CdpChecked @('input', '#reg-pwd2', $password)
    $null = Invoke-CdpChecked @('click', '.acct button.login')
    $null = Wait-Ui "document.querySelector('.acct .notice') && document.querySelector('.acct .notice').textContent.trim() === '账号注册成功，请登录。'" 20
    $state = Get-UiState 'dom-02-registered.json'
    Save-Shot '02-registered.jpg'
    Add-Check 'R-3' '注册成功提示' ($state.account.notice -eq '账号注册成功，请登录。' -and $state.account.form -eq '账号登录') `
        ("提示 {0}，表单 {1}" -f $state.account.notice, $state.account.form)

    $null = Invoke-CdpChecked @('input', '#uid', $account)
    $null = Invoke-CdpChecked @('input', '#pwd', $password)
    $null = Invoke-CdpChecked @('eval', "(() => { const c = document.querySelector('.acct .row input[type=checkbox]'); if (!c.checked) c.click(); return c.checked; })()")
    $null = Wait-Ui "document.querySelector('.acct .row input[type=checkbox]').checked" 5
    $null = Invoke-CdpChecked @('click', '.acct button.login', '--text', '登录')
    $null = Wait-Ui "!!document.querySelector('.acct .who')" 10
    $state = Get-UiState 'dom-03-signed-in.json'
    Save-Shot '03-signed-in.jpg'
    Add-Check 'R-4' '本地登录（记住账号和密码）' ($state.account.signedIn -and $state.account.who -eq $account -and
        $state.account.whoNote -eq '已记住账号和密码' -and $state.primary.text -eq '开始游戏' -and -not $state.primary.disabled) `
        ("账号卡 {0}（{1}），开始游戏可用 {2}" -f $state.account.who, $state.account.whoNote, (-not $state.primary.disabled))

    $launchPath = Join-Path $game 'fake-dnf-launch.json'
    $clickAt = [DateTime]::UtcNow
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $click = Invoke-Cdp @('click', '.bar .go .primary', '--text', '开始游戏')
    Add-Note ("点击开始游戏：launcher_cdp 退出码 {0}，输出 {1}" -f $click.Code, $click.Out.Trim())
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (-not (Test-Path -LiteralPath $launchPath) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
    $launchSeen = Test-Path -LiteralPath $launchPath
    $launchSeenMs = $clock.ElapsedMilliseconds
    $closed = Wait-OwnedExit $launcher1 ([Math]::Max(0, 10000 - [int]$clock.ElapsedMilliseconds))
    $closedMs = $clock.ElapsedMilliseconds
    Add-Check 'R-5' '假游戏写出 fake-dnf-launch.json' $launchSeen ("点击后 {0} ms" -f $launchSeenMs)
    Add-Check 'R-6' '单机版在 10 秒内关窗退出' $closed ("点击后 {0} ms 退出，退出码 {1}" -f $closedMs, $launcher1.ExitCode)
    if (-not $launchSeen) { throw '没有等到 fake-dnf-launch.json。' }

    $launch = [IO.File]::ReadAllText($launchPath, $utf8) | ConvertFrom-Json
    $fakeGame = Register-OwnedProcess -Name '假游戏 DNF.exe' -ProcessId ([int]$launch.pid) -ExpectedPath (Join-Path $game 'DNF.exe') -NotBeforeUtc $clickAt
    $argv = @($launch.args)
    $slots = if ($argv.Count -eq 1) { [string]$argv[0] -split '\?' } else { @() }
    $requests = Invoke-E2eHttp -Client (New-E2eHttpClient) -Url ($mockUrl + '/mock/requests')
    $requestList = @($requests.Json)
    $registerOk = @($requestList | Where-Object { $_.path -like '*/register' -and $_.loginId -eq $account -and $_.statusCode -eq 201 -and $_.authorizationValid })
    $loginOk = @($requestList | Where-Object { $_.path -like '*/login' -and $_.loginId -eq $account -and $_.statusCode -eq 200 -and $_.authorizationValid })
    Write-Evidence 'mock-requests.json' $requests.Text
    $slotsOk = $slots.Count -eq 35 -and $slots[0] -eq '9' -and $slots[1] -eq '127.0.0.1' -and $slots[2] -eq [string]$channelPort -and
        $slots[3] -match '^[0-9]{6}$' -and $slots[3] -eq '100001' -and $slots[4] -match '^[0-9A-Fa-f]{32}$' -and $slots[34] -eq '4D87'
    $fakeWorkingDirectory = ([string]$launch.workingDirectory).TrimEnd('\')
    $gameTrimmed = $game.TrimEnd('\')
    Add-Check 'R-7' '启动参数为 A21 格式且来自本次登录' ($slotsOk -and $registerOk.Count -eq 1 -and $loginOk.Count -eq 1 -and
        (Test-E2eSamePath $fakeWorkingDirectory $gameTrimmed) -and $null -ne $fakeGame) `
        ("{0} 个槽位；第 2、3 槽 {1}:{2}；mId {3}；ticket {4} 位十六进制；mock 记录注册 201 {5} 次、登录 200 {6} 次；假游戏身份核对 {7}" -f
            $slots.Count, $slots[1], $slots[2], $slots[3], $slots[4].Length, $registerOk.Count, $loginOk.Count, ($null -ne $fakeGame))
    $ticket = if ($slots.Count -gt 4) { $slots[4] } else { $null }
    $launchText = [IO.File]::ReadAllText($launchPath, $utf8)
    if ($ticket) { $launchText = $launchText.Replace($ticket, '<ticket：32 位十六进制，已隐去>') }
    Write-Evidence 'fake-dnf-launch.redacted.json' $launchText

    $prefsPath = Join-Path $game 'Launcher.local.preferences.json'
    $prefsOk = $false
    if (Test-Path -LiteralPath $prefsPath) {
        $prefs = [IO.File]::ReadAllText($prefsPath, $utf8) | ConvertFrom-Json
        $prefsOk = $prefs.loginId -eq $account -and $prefs.remember -eq $true -and $prefs.password -eq $password
        $redacted = [ordered]@{ loginId = $prefs.loginId; password = $(if ($prefs.password) { '***' } else { $null }); remember = $prefs.remember }
        Write-Evidence 'preferences.redacted.json' ((ConvertTo-Json -InputObject $redacted) + "`n")
    }
    Add-Check 'R-8' 'Launcher.local.preferences.json 含该账号' ($prefsOk -and -not (Test-Path (Join-Path $game 'Launcher.preferences.json'))) `
        ("存在 {0}；未写旧文件名 Launcher.preferences.json" -f (Test-Path $prefsPath))
    Add-Check 'R-9' '第 1 次运行的 WebView2 进程随单机版退出' (Wait-WebViewGone $dirs.webview) ''

    # ---------- 5. 结束假游戏 ----------
    if ($null -ne $fakeGame) {
        Write-E2eText -Path (Join-Path $game 'fake-dnf.stop') -Text 'stop'
        $fakeExited = Wait-OwnedExit $fakeGame 10000
        if ($fakeExited) { $fakeGame.Outcome = 'exited-via-stop-file' }
        Add-Check 'R-10' '假游戏按 fake-dnf.stop 自行退出并已不在' ($fakeExited -and (Test-OwnedGone $fakeGame)) ("退出码 {0}" -f $fakeGame.ExitCode)
    }

    # ---------- 6. token 错误 ----------
    Write-E2eText -Path (Join-Path $game 'Launcher.ini') -Text ("[Launcher]`r`nBaseUrl={0}/`r`nToken={1}`r`n" -f $mockUrl, $badToken)
    $script:cdpPort = Get-FreePort
    $launcherEnv.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=$($script:cdpPort)"
    $launcher2 = Start-OwnedProcess -Name '单机版（第 2 次，token 错误）' -FilePath (Join-Path $game 'DfoLauncherLocal.exe') -WorkingDirectory $game -Environment $launcherEnv
    $null = Invoke-CdpChecked @('wait-page', '--timeout', '60')
    $null = Wait-Ui "document.querySelector('.srv span') && document.querySelector('.srv span').textContent.trim() === 'token 错误'" 30
    $state = Get-UiState 'dom-04-token-error.json'
    Save-Shot '04-token-error.jpg'
    $subText = if (@($state.sub).Count -gt 0) { @($state.sub)[0].text } else { $null }
    Add-Check 'T-1' '显示 token 错误' ($state.server.label -eq 'token 错误' -and $state.title -eq 'token 错误' -and
        $subText -eq 'Launcher.ini 中的 Token 与服务端不一致' -and $state.retry -and $state.primary.disabled) `
        ("胶囊 {0}，提示 {1}，开始游戏禁用 {2}" -f $state.server.label, $subText, $state.primary.disabled)
    $close = Invoke-Cdp @('click', '.top .caps button.close')
    $closedByButton = Wait-OwnedExit $launcher2 10000
    if (-not $closedByButton) { Stop-OwnedProcess $launcher2 } else { $launcher2.Outcome = 'exited-via-close-button' }
    Add-Check 'T-2' '点关闭按钮后单机版退出' $closedByButton ("launcher_cdp 退出码 {0}，退出码 {1}" -f $close.Code, $launcher2.ExitCode)
    Add-Check 'T-3' '第 2 次运行的 WebView2 进程随单机版退出' (Wait-WebViewGone $dirs.webview) ''
    if ($closed) { $launcher1.Outcome = 'exited-after-game-start' }
}
catch {
    $failure = $_.Exception.Message
    Add-Check 'X' '运行中断' $false $failure
}
finally {
    # ---------- 7. 收尾：只结束自有进程 ----------
    foreach ($record in @($owned | Where-Object { $_.Name -ne 'mock 服务端' })) { Stop-OwnedProcess $record }
    $mockRecord = @($owned | Where-Object { $_.Name -eq 'mock 服务端' })
    foreach ($record in $mockRecord) { Stop-OwnedProcess $record }
    foreach ($record in $owned) { $null = Test-OwnedGone $record }
    $webviewLeft = @(Get-OwnedWebView $dirs.webview)
    $underRoot = @(Select-E2eStopTargets -Table (Get-E2eProcessTable) -Root $Root -PathPrefix $Root)
    Add-Check 'C-1' '自有进程全部已不在（PID、创建时间、可执行文件核对）' (@($owned | Where-Object { -not $_.Gone }).Count -eq 0) `
        (($owned | ForEach-Object { "{0}:{1}" -f $_.Name, $_.Outcome }) -join '；')
    Add-Check 'C-2' '临时目录下没有残留进程（含 WebView2）' ($webviewLeft.Count -eq 0 -and $underRoot.Count -eq 0) `
        ("WebView2 {0} 个，可执行文件在临时目录下 {1} 个" -f $webviewLeft.Count, $underRoot.Count)
    $localAppDataAfter = Test-Path -LiteralPath $localAppDataDir
    Add-Note ("%LOCALAPPDATA%\DfoLauncherLocal 运行前存在 {0}，运行后存在 {1}" -f $localAppDataBefore, $localAppDataAfter)
    if (-not $localAppDataBefore) {
        Add-Check 'C-3' '没有写入真实的 %LOCALAPPDATA%\DfoLauncherLocal' (-not $localAppDataAfter) ''
    }
    foreach ($record in $owned) { $record.Process.Dispose() }
}

# ---------------- 证据 ----------------

$processes = @($owned | ForEach-Object {
    [ordered]@{ name = $_.Name; pid = $_.Pid; startTime = $_.StartTime; path = $_.Path; outcome = $_.Outcome; exitCode = $_.ExitCode; gone = $_.Gone }
})
Write-Evidence 'processes.json' ((ConvertTo-Json -InputObject $processes -Depth 5) + "`n")
Write-Evidence 'deploy.json' ((ConvertTo-Json -InputObject $deploy -Depth 5) + "`n")

$passed = @($checks | Where-Object { -not $_.Pass }).Count -eq 0
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('# TASK-05 实际运行记录（AC-007）')
$lines.Add('')
$lines.Add(('- 运行时间（UTC）：{0:o} — {1:o}' -f $startedAt, [DateTime]::UtcNow))
$lines.Add('- 脚本：`Run-StandaloneAcceptance.ps1`（Windows PowerShell 5.1）')
$lines.Add(('- 结论：**{0}**' -f $(if ($passed) { '全部通过' } else { '有检查失败' })))
$lines.Add('- token、密码在本目录所有文件中替换为 `***`；ticket 已隐去。')
$lines.Add('')
$lines.Add('## 检查')
$lines.Add('')
$lines.Add('| ID | 检查 | 结果 | 细节 |')
$lines.Add('|---|---|---|---|')
foreach ($check in $checks) {
    $lines.Add(('| {0} | {1} | {2} | {3} |' -f $check.Id, $check.Name, $(if ($check.Pass) { '通过' } else { '失败' }), ($check.Detail -replace '\|', '\|')))
}
$lines.Add('')
$lines.Add('## 过程')
$lines.Add('')
foreach ($note in $notes) { $lines.Add('- ' + $note) }
$lines.Add('')
$lines.Add('## 文件')
$lines.Add('')
$lines.Add('- DOM 状态：`dom-01-ready.json`、`dom-02-registered.json`、`dom-03-signed-in.json`、`dom-04-token-error.json`')
$lines.Add('- 截图：`01-ready.jpg`、`02-registered.jpg`、`03-signed-in.jpg`、`04-token-error.jpg`')
$lines.Add('- 假游戏记录的参数：`fake-dnf-launch.redacted.json`；mock 请求记录：`mock-requests.json`')
$lines.Add('- 偏好文件：`preferences.redacted.json`；Launcher.ini：`launcher-ini.redacted.txt`')
$lines.Add('- 覆盖部署：`deploy.json`；自有进程：`processes.json`')
Write-Evidence 'run.md' (($lines -join "`n") + "`n")

# token 与密码搜索：逐个文件按字节查找（含截图）。
$hits = New-Object System.Collections.Generic.List[string]
$latin1 = [Text.Encoding]::GetEncoding(28591)
foreach ($file in Get-ChildItem -LiteralPath $evidence -File) {
    $content = $latin1.GetString([IO.File]::ReadAllBytes($file.FullName))
    $labels = @('token', 'badToken', 'password')
    for ($i = 0; $i -lt $secrets.Count; $i++) {
        if ($content.Contains($latin1.GetString($utf8.GetBytes($secrets[$i])))) { $hits.Add(('{0} 含 {1}' -f $file.Name, $labels[$i])) }
    }
}
$searchPass = $hits.Count -eq 0
$searchLine = '- 证据搜索：在 {0} 个文件中按字节搜索本次的 token、错误 token 与密码，命中 {1} 处{2}。' -f `
    @(Get-ChildItem -LiteralPath $evidence -File).Count, $hits.Count, $(if ($hits.Count -gt 0) { '：' + ($hits -join '，') } else { '' })
[IO.File]::AppendAllText((Join-Path $evidence 'run.md'), "`n## token 搜索`n`n$searchLine`n", $utf8)
Write-Host $searchLine

if (-not $KeepTemp -and @($owned | Where-Object { -not $_.Gone }).Count -eq 0) {
    try {
        Remove-Item -LiteralPath $Root -Recurse -Force
        Write-Host "已删除临时目录 $Root"
    }
    catch {
        Write-Host ("删除临时目录失败：{0}" -f $_.Exception.Message)
    }
}

Restore-OutputEncoding
if ($passed -and $searchPass) {
    Write-Host '全部通过。'
    exit 0
}
Write-Host '有检查失败，见 run.md。'
exit 1
