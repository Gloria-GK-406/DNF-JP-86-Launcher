# 本地 e2e 环境的公共函数：路径、JSON 读写、进程启动与结束、端口等待、HTTP 调用。
# 只支持 Windows PowerShell 5.1（在 5.1 上编写与验证）。由 Start-LocalEnvironment.ps1、Stop-LocalEnvironment.ps1 与 E2eApi.ps1 点源引用。

$global:DfoE2eLibRoot = $PSScriptRoot
$global:DfoE2eRepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$global:DfoE2eUtf8 = New-Object System.Text.UTF8Encoding($false)

# 根目录标记：-Clean 只清空带这个标记的目录，防止误删别处。
$global:DfoE2eRootMarker = '.dfo-e2e-root'

function Resolve-E2eRoot {
    param([string]$Root)
    if ([string]::IsNullOrWhiteSpace($Root)) {
        return [IO.Path]::GetFullPath((Join-Path $global:DfoE2eRepoRoot 'artifacts\e2e'))
    }
    if ([IO.Path]::IsPathRooted($Root)) {
        return [IO.Path]::GetFullPath($Root)
    }
    return [IO.Path]::GetFullPath((Join-Path (Get-Location).ProviderPath $Root))
}

function Write-E2eText {
    param([string]$Path, [string]$Text)
    $directory = Split-Path -Parent $Path
    if ($directory -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    [IO.File]::WriteAllText($Path, $Text, $global:DfoE2eUtf8)
}

function Write-E2eJson {
    param([string]$Path, $Value)
    # 用 -InputObject 而不是管道：空数组与单元素数组也照原样写成 JSON 数组。
    Write-E2eText -Path $Path -Text ((ConvertTo-Json -InputObject $Value -Depth 20) + "`n")
}

function Read-E2eJson {
    param([string]$Path)
    return ([IO.File]::ReadAllText($Path, $global:DfoE2eUtf8) | ConvertFrom-Json)
}

function Get-E2eSha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# 随机十六进制串（密码、token 用），只存在于 Root 下的 secrets.json。
function New-E2eSecret {
    param([int]$Bytes = 24)
    $buffer = New-Object byte[] $Bytes
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($buffer) } finally { $rng.Dispose() }
    return (($buffer | ForEach-Object { $_.ToString('x2') }) -join '')
}

# 按 Windows 命令行规则给参数加引号（含空格或引号时），拼成一个字符串。
function Join-E2eArguments {
    param([string[]]$Arguments)
    $parts = foreach ($argument in $Arguments) {
        if ($argument.Length -gt 0 -and $argument -notmatch '[\s"]') {
            $argument
            continue
        }
        $builder = New-Object System.Text.StringBuilder
        [void]$builder.Append('"')
        $backslashes = 0
        foreach ($ch in $argument.ToCharArray()) {
            if ($ch -eq '\') {
                $backslashes++
                continue
            }
            if ($ch -eq '"') {
                [void]$builder.Append([char]'\', $backslashes * 2 + 1)
            }
            elseif ($backslashes -gt 0) {
                [void]$builder.Append([char]'\', $backslashes)
            }
            $backslashes = 0
            [void]$builder.Append($ch)
        }
        if ($backslashes -gt 0) {
            [void]$builder.Append([char]'\', $backslashes * 2)
        }
        [void]$builder.Append('"')
        $builder.ToString()
    }
    return ($parts -join ' ')
}

# 启动一个进程（隐藏窗口），标准输出与错误由 cmd.exe 重定向到文件；返回 cmd.exe 的进程对象，目标程序是它的子进程。
# 用 ShellExecute 起 cmd.exe，不继承本进程的任何句柄：Start-Process 自带的输出重定向会让子进程继承全部可继承句柄，
# 本脚本的输出被调用方用管道接收时（例如 powershell -File … > log），常驻进程和 MSBuild 节点会一直占着管道写端，
# 调用方就一直等不到结束。参数里不能出现 cmd 的特殊字符（& | < > ^ %）。
function Start-E2eRedirected {
    param([string]$FilePath, [string[]]$Arguments, [string]$WorkingDirectory, [string]$Out, [string]$Err)
    $command = Join-E2eArguments @($FilePath)
    if ($null -ne $Arguments -and $Arguments.Count -gt 0) {
        $command += ' ' + (Join-E2eArguments $Arguments)
    }
    if ($command -match '[&|<>^%]') {
        throw "命令行含有 cmd 特殊字符，不能经 cmd.exe 启动：$command"
    }
    $line = '/d /s /c "' + $command + ' > "' + $Out + '" 2> "' + $Err + '""'
    return (Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList $line `
        -WorkingDirectory $WorkingDirectory -WindowStyle Hidden -PassThru)
}

# 运行一个命令直到结束，标准输出与错误写到 <LogDirectory>/<Name>.log 与 .err.log；退出码非 0 时抛出并附日志末尾。
function Invoke-E2eNative {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$LogDirectory,
        [string]$WorkingDirectory = $global:DfoE2eRepoRoot
    )
    New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null
    $out = Join-Path $LogDirectory "$Name.log"
    $err = Join-Path $LogDirectory "$Name.err.log"
    $process = Start-E2eRedirected $FilePath $Arguments $WorkingDirectory $out $err
    $null = $process.Handle
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) {
        $tail = @()
        if (Test-Path -LiteralPath $out) { $tail += Get-Content -LiteralPath $out -Tail 30 -Encoding UTF8 }
        if (Test-Path -LiteralPath $err) { $tail += Get-Content -LiteralPath $err -Tail 30 -Encoding UTF8 }
        throw ("{0} 失败（退出码 {1}），日志：{2}`n{3}" -f $Name, $process.ExitCode, $out, ($tail -join "`n"))
    }
    return $out
}

# 后台启动一个常驻进程（隐藏窗口），日志重定向到文件；Environment 中的变量只在启动这一刻设置到本进程再继承给子进程，随后恢复。
# 记录的 pid 是外层 cmd.exe 的：它与目标程序同生共死，停止时按进程树一起结束。
function Start-E2eBackground {
    param(
        [string]$Name,
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [string]$LogDirectory,
        [hashtable]$Environment = @{}
    )
    New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null
    $out = Join-Path $LogDirectory "$Name.log"
    $err = Join-Path $LogDirectory "$Name.err.log"
    $saved = @{}
    foreach ($key in $Environment.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, [string]$Environment[$key], 'Process')
    }
    try {
        $process = Start-E2eRedirected $FilePath $Arguments $WorkingDirectory $out $err
    }
    finally {
        foreach ($key in $saved.Keys) {
            [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process')
        }
    }
    $null = $process.Handle
    return [pscustomobject]@{
        name      = $Name
        pid       = $process.Id
        startTime = $process.StartTime.ToUniversalTime().ToString('o')
        path      = [DfoE2e.ProcessImage]::Get($process.Handle)
        exe       = $FilePath
        log       = $out
        errorLog  = $err
    }
}

function Get-E2ePidsPath {
    param([string]$Root)
    return (Join-Path $Root 'pids.json')
}

function Read-E2ePidRecords {
    param([string]$Root)
    $path = Get-E2ePidsPath $Root
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    $records = Read-E2eJson $path
    if ($null -eq $records) { return @() }
    return @($records)
}

function Add-E2ePidRecord {
    param([string]$Root, $Record)
    $records = @(Read-E2ePidRecords $Root | Where-Object { $_.name -ne $Record.name })
    $records += $Record
    Write-E2eJson -Path (Get-E2ePidsPath $Root) -Value @($records)
}

# 两个时间是否为同一时刻（误差小于 1 毫秒）。字符串按往返格式（'o'）解析。
function Test-E2eSameInstant {
    param($Left, $Right)
    if ($null -eq $Left -or $null -eq $Right) { return $false }
    $values = foreach ($value in @($Left, $Right)) {
        if ($value -is [string]) {
            [DateTime]::Parse($value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        }
        else {
            [DateTime]$value
        }
    }
    return ([Math]::Abs(($values[0].ToUniversalTime() - $values[1].ToUniversalTime()).TotalMilliseconds) -lt 1)
}

function Test-E2eSamePath {
    param([string]$Left, [string]$Right)
    if ([string]::IsNullOrEmpty($Left) -or [string]::IsNullOrEmpty($Right)) { return $false }
    return [string]::Equals([IO.Path]::GetFullPath($Left), [IO.Path]::GetFullPath($Right), [StringComparison]::OrdinalIgnoreCase)
}

function Test-E2ePathUnder {
    param([string]$Path, [string]$Directory)
    if ([string]::IsNullOrEmpty($Path) -or [string]::IsNullOrEmpty($Directory)) { return $false }
    return $Path.StartsWith($Directory.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

# 用已打开的进程句柄读可执行文件的完整路径（QueryFullProcessImageName）。
# 不用 Process.Path：它要枚举模块，进程刚创建时会暂时失败。
if (-not ('DfoE2e.ProcessImage' -as [type])) {
    Add-Type -Namespace DfoE2e -Name ProcessImage -MemberDefinition @"
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);
public static string Get(IntPtr handle)
{
    var buffer = new System.Text.StringBuilder(1024);
    int size = buffer.Capacity;
    return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
}
"@
}

# 打开进程句柄，再用这个句柄核对身份：启动时间与 StartTime 相同（误差小于 1 毫秒）、可执行文件与 Path 相同。
# 核对通过时返回 Process（句柄保持打开：在它被释放之前，这个 PID 不会被系统复用），否则返回 $null。
# 本进程永远不返回。
function Open-E2eVerifiedProcess {
    param([int]$ProcessId, $StartTime, [string]$Path)
    if ($ProcessId -eq $PID -or $ProcessId -le 0) { return $null }
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) { return $null }
    try {
        $null = $process.Handle
        $verified = (-not $process.HasExited) -and
            (Test-E2eSameInstant $process.StartTime $StartTime) -and
            (Test-E2eSamePath ([DfoE2e.ProcessImage]::Get($process.Handle)) $Path)
    }
    catch {
        $verified = $false
    }
    if (-not $verified) {
        $process.Dispose()
        return $null
    }
    return $process
}

# 记录的进程（pids.json 中的一项）是否仍是当初那个：PID、启动时间、可执行文件都一致。是则返回打开了句柄的 Process，否则 $null。
function Get-E2eRecordedProcess {
    param($Record)
    if ($null -eq $Record -or $null -eq $Record.PSObject.Properties['path']) { return $null }
    return Open-E2eVerifiedProcess -ProcessId $Record.pid -StartTime $Record.startTime -Path $Record.path
}

function Test-E2ePortOpen {
    param([int]$Port)
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync('127.0.0.1', $Port)
        return ($task.Wait(500) -and $client.Connected)
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

# 等端口可连；进程提前退出或超时就抛出，并附日志末尾。
function Wait-E2ePort {
    param([int]$Port, $Record, [int]$TimeoutSeconds = 60)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-E2ePortOpen $Port) { return }
        if ($null -ne $Record) {
            $process = Get-E2eRecordedProcess $Record
            if ($null -eq $process) {
                $tail = @()
                foreach ($log in @($Record.log, $Record.errorLog)) {
                    if ($log -and (Test-Path -LiteralPath $log)) { $tail += Get-Content -LiteralPath $log -Tail 30 -Encoding UTF8 }
                }
                throw ("{0} 已退出，端口 {1} 未打开。日志：`n{2}" -f $Record.name, $Port, ($tail -join "`n"))
            }
            $process.Dispose()
        }
        Start-Sleep -Milliseconds 250
    }
    throw "等待端口 $Port 超时（$TimeoutSeconds 秒）。"
}

# 全部进程的快照：PID、父 PID、创建时间、名称、可执行文件。
function Get-E2eProcessTable {
    return @(Get-CimInstance -ClassName Win32_Process -Property ProcessId, ParentProcessId, CreationDate, ExecutablePath, Name |
        ForEach-Object {
            [pscustomobject]@{
                Pid       = [int]$_.ProcessId
                ParentPid = [int]$_.ParentProcessId
                Created   = $_.CreationDate
                Name      = $_.Name
                Path      = $_.ExecutablePath
            }
        })
}

# 沿父子关系展开时，Root 之外只收这些名字的后代：控制台宿主与 WebView2。
$global:DfoE2eChildWhitelist = @('conhost.exe', 'msedgewebview2.exe')

# 从进程快照中选出要结束的进程，不结束任何进程。返回快照行，先子后父。
# 起点有两类：
#   - Records（pids.json 的记录）中，PID、启动时间（误差小于 1 毫秒）、可执行文件都与快照一致的进程；
#   - 可执行文件位于 PathPrefix 之下的进程。
# 从起点沿 ParentPid 向下展开，只收两类后代：可执行文件在 Root 之下的，以及名字在白名单里的；不是这两类的后代
# 连同它下面的进程都不收（例如 ShellExecute 带出的 explorer.exe、PID 被复用后挂到我们名下的无关进程）。
# 不用创建时间推断父子关系。本进程永远不收。
function Select-E2eStopTargets {
    param([object[]]$Table, [string]$Root, [string]$PathPrefix, [object[]]$Records = @())
    $byPid = @{}
    $children = @{}
    foreach ($row in $Table) {
        $byPid[$row.Pid] = $row
        if ($row.Pid -eq $row.ParentPid) { continue }
        if (-not $children.ContainsKey($row.ParentPid)) { $children[$row.ParentPid] = New-Object System.Collections.ArrayList }
        [void]$children[$row.ParentPid].Add($row)
    }

    $starts = New-Object System.Collections.ArrayList
    foreach ($record in $Records) {
        if ($null -eq $record -or $null -eq $record.PSObject.Properties['path']) { continue }
        $row = $byPid[[int]$record.pid]
        if ($null -ne $row -and (Test-E2eSameInstant $row.Created $record.startTime) -and (Test-E2eSamePath $row.Path $record.path)) {
            [void]$starts.Add($row)
        }
    }
    if ($PathPrefix) {
        foreach ($row in $Table) {
            if (Test-E2ePathUnder $row.Path $PathPrefix) { [void]$starts.Add($row) }
        }
    }

    $order = New-Object System.Collections.ArrayList
    $seen = @{}
    $visit = {
        param($row)
        if ($seen.ContainsKey($row.Pid)) { return }
        $seen[$row.Pid] = $true
        if ($children.ContainsKey($row.Pid)) {
            foreach ($child in $children[$row.Pid]) {
                # 不在 Root 下、只因名字在白名单里被收入的子进程，必须晚于（或同时于）父进程创建：
                # 父 PID 被环境进程复用时挂过来的孤儿一定早于复用者创建，这样就被排除。
                $underRoot = Test-E2ePathUnder $child.Path $Root
                $whitelisted = $global:DfoE2eChildWhitelist -contains ([string]$child.Name).ToLowerInvariant()
                if ($underRoot -or ($whitelisted -and $null -ne $child.Created -and $null -ne $row.Created -and $child.Created -ge $row.Created)) {
                    & $visit $child
                }
            }
        }
        if ($row.Pid -ne $PID) { [void]$order.Add($row) }
    }
    foreach ($row in $starts) { & $visit $row }
    return @($order)
}

# 结束选出的进程：先对每一行打开句柄并核对身份（Open-E2eVerifiedProcess，对照快照的创建时间与可执行文件），
# 全部核对完再按给定顺序（先子后父）对 Process 对象调用 Kill()。核对不通过或已退出的跳过。
# DryRun 时只核对、不结束。返回每一行的结果：stopped / would-stop / skipped / failed。
function Stop-E2eProcessRows {
    param([object[]]$Rows, [switch]$DryRun)
    $held = New-Object System.Collections.ArrayList
    $results = New-Object System.Collections.ArrayList
    try {
        foreach ($row in $Rows) {
            $process = Open-E2eVerifiedProcess -ProcessId $row.Pid -StartTime $row.Created -Path $row.Path
            if ($null -eq $process) {
                [void]$results.Add([pscustomobject]@{ Pid = $row.Pid; Name = $row.Name; Path = $row.Path; Status = 'skipped' })
                continue
            }
            [void]$held.Add([pscustomobject]@{ Row = $row; Process = $process })
        }
        foreach ($entry in $held) {
            $status = 'would-stop'
            if (-not $DryRun) {
                try {
                    if (-not $entry.Process.HasExited) { $entry.Process.Kill() }
                    $status = 'stopped'
                }
                catch {
                    $status = 'failed'
                }
            }
            [void]$results.Add([pscustomobject]@{ Pid = $entry.Row.Pid; Name = $entry.Row.Name; Path = $entry.Row.Path; Status = $status })
        }
    }
    finally {
        foreach ($entry in $held) { $entry.Process.Dispose() }
    }
    return @($results)
}

# 环境根目录的安全检查（启动、停止两个脚本共用）：不能是仓库目录、仓库的上级或盘符根；
# RequireMarker 时还必须有本脚本创建的标记文件。不通过时抛出。
function Assert-E2eRoot {
    param([string]$Root, [switch]$RequireMarker)
    $full = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    $repo = $global:DfoE2eRepoRoot.TrimEnd('\')
    if ([string]::Equals($full, $repo, [StringComparison]::OrdinalIgnoreCase) -or
        ($repo + '\').StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetPathRoot($full).TrimEnd('\') -eq $full) {
        throw "Root 不能是仓库目录、它的上级或盘符根：$full"
    }
    if ($RequireMarker -and -not (Test-Path -LiteralPath (Join-Path $full $global:DfoE2eRootMarker) -PathType Leaf)) {
        throw "Root 不是 Start-LocalEnvironment.ps1 创建的环境目录（缺少 $($global:DfoE2eRootMarker)）：$full"
    }
}

# ---- HTTP ----

Add-Type -AssemblyName System.Net.Http

# 一个带 Cookie 容器、不走代理、不跟随跳转的 HttpClient（后台登录的 Cookie 存在里面）。
function New-E2eHttpClient {
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $true
    $handler.CookieContainer = New-Object System.Net.CookieContainer
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(600)
    return $client
}

# 发一个请求，返回 { Status, Text, Json, ContentType }。Body 为字符串时原样发送，否则转成 JSON；都按 UTF-8、application/json。
function Invoke-E2eHttp {
    param(
        [System.Net.Http.HttpClient]$Client,
        [string]$Method = 'GET',
        [string]$Url,
        $Body = $null
    )
    $request = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($Method)), $Url)
    try {
        if ($null -ne $Body) {
            $json = if ($Body -is [string]) { $Body } else { ConvertTo-Json -InputObject $Body -Depth 20 -Compress }
            $request.Content = New-Object System.Net.Http.StringContent($json, $global:DfoE2eUtf8, 'application/json')
        }
        $response = $Client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            $text = $global:DfoE2eUtf8.GetString($bytes)
            $contentType = if ($null -ne $response.Content.Headers.ContentType) { $response.Content.Headers.ContentType.MediaType } else { $null }
            $parsed = $null
            if ($text.Trim().Length -gt 0 -and ($contentType -like '*json*')) {
                try { $parsed = $text | ConvertFrom-Json } catch { $parsed = $null }
            }
            return [pscustomobject]@{
                Status      = [int]$response.StatusCode
                Text        = $text
                Json        = $parsed
                ContentType = $contentType
            }
        }
        finally {
            $response.Dispose()
        }
    }
    finally {
        $request.Dispose()
    }
}
