# e2e 验收用的操作函数：网关管理 API、公开 API、mock 服务端与 mock CDN 的控制、发布新版本、启动器与游戏目录的操作。
# 用法（Windows PowerShell 5.1）：
#   . .\Tool\e2e\lib\E2eApi.ps1
#   Use-E2eEnvironment                 # 读取 artifacts/e2e/env.json 与 secrets.json，后续函数都基于它
#   Get-E2eGatewayStatus
# 函数名一律以 E2e 开头；出错直接抛出，返回值是解析后的 JSON（或 { Status, Text, Json }）。

. (Join-Path $PSScriptRoot 'E2eCommon.ps1')

$global:DfoE2e = $null

function Use-E2eEnvironment {
    param([string]$Root)
    $resolved = Resolve-E2eRoot $Root
    $envPath = Join-Path $resolved 'env.json'
    if (-not (Test-Path -LiteralPath $envPath)) {
        throw "找不到 $envPath：先运行 Tool\e2e\Start-LocalEnvironment.ps1。"
    }
    $environment = Read-E2eJson $envPath
    $global:DfoE2e = [pscustomobject]@{
        Root    = $resolved
        Env     = $environment
        Secrets = Read-E2eJson $environment.files.secrets
        Http    = New-E2eHttpClient
    }
    return $environment
}

function Get-E2eContext {
    if ($null -eq $global:DfoE2e) { [void](Use-E2eEnvironment) }
    return $global:DfoE2e
}

function Assert-E2eStatus {
    param($Response, [int[]]$Expected, [string]$What)
    if ($Expected -notcontains $Response.Status) {
        throw ("{0}：期望 HTTP {1}，实际 {2}：{3}" -f $What, ($Expected -join '/'), $Response.Status, $Response.Text)
    }
}

# ---- 网关公开 API（启动器看到的接口）----

function Invoke-E2ePublic {
    param([string]$Method = 'GET', [string]$Path, $Body = $null)
    $context = Get-E2eContext
    return Invoke-E2eHttp -Client $context.Http -Method $Method -Url ($context.Env.urls.publicApi + $Path) -Body $Body
}

# GET status，返回 { status, reason?, server? }。
function Get-E2eGatewayStatus {
    $response = Invoke-E2ePublic -Path 'status'
    Assert-E2eStatus $response 200 'GET status'
    return $response.Json
}

# 等网关 status 变成期望值（含 reason），超时抛出。网关每 PollIntervalSeconds 轮询一次服务端。
function Wait-E2eGatewayStatus {
    param([string]$Status, [string]$Reason, [int]$TimeoutSeconds = 30)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $last = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        $last = Get-E2eGatewayStatus
        if ($last.status -eq $Status -and ([string]::IsNullOrEmpty($Reason) -or $last.reason -eq $Reason)) { return $last }
        Start-Sleep -Milliseconds 500
    }
    throw ("等待网关 status={0} {1} 超时，最后一次：{2}" -f $Status, $Reason, ($last | ConvertTo-Json -Compress))
}

# GET content：返回 { Text（签名版本文件原文）, Version }；没有有效版本时 Version 为 $null。
function Get-E2eGatewayContent {
    $response = Invoke-E2ePublic -Path 'content'
    if ($response.Status -eq 404) { return [pscustomobject]@{ Status = 404; Text = $response.Text; Version = $null } }
    Assert-E2eStatus $response 200 'GET content'
    return [pscustomobject]@{ Status = 200; Text = $response.Text; Version = ($response.Text | ConvertFrom-Json).version }
}

function Get-E2eGatewayLauncher {
    $response = Invoke-E2ePublic -Path 'launcher'
    if ($response.Status -eq 404) { return [pscustomobject]@{ Status = 404; Text = $response.Text; Version = $null } }
    Assert-E2eStatus $response 200 'GET launcher'
    return [pscustomobject]@{ Status = 200; Text = $response.Text; Version = ($response.Text | ConvertFrom-Json).version }
}

# 经网关注册或登录（与启动器走同一接口）；返回 { Status, Text, Json }，不判断状态码。
function Invoke-E2eGatewayRegister {
    param([string]$LoginId, [string]$Password)
    return Invoke-E2ePublic -Method POST -Path 'register' -Body @{ loginId = $LoginId; password = $Password }
}

function Invoke-E2eGatewayLogin {
    param([string]$LoginId, [string]$Password)
    return Invoke-E2ePublic -Method POST -Path 'login' -Body @{ loginId = $LoginId; password = $Password }
}

# ---- 网关管理 API（后台）----

function Connect-E2eAdmin {
    $context = Get-E2eContext
    $response = Invoke-E2eHttp -Client $context.Http -Method POST -Url ($context.Env.urls.adminApi + 'session') `
        -Body @{ password = $context.Secrets.adminPassword }
    Assert-E2eStatus $response 200 '后台登录'
    return $response.Json
}

# 调用 /admin/api/<Path>；未登录（401 unauthorized）时自动登录一次再重试。返回 { Status, Text, Json }。
function Invoke-E2eAdmin {
    param([string]$Method = 'GET', [string]$Path, $Body = $null)
    $context = Get-E2eContext
    $url = $context.Env.urls.adminApi + $Path
    $needsBody = @('POST', 'PUT', 'PATCH') -contains $Method.ToUpperInvariant()
    if ($needsBody -and $null -eq $Body) { $Body = '{}' }
    $response = Invoke-E2eHttp -Client $context.Http -Method $Method -Url $url -Body $Body
    if ($response.Status -eq 401 -and $null -ne $response.Json -and $response.Json.code -eq 'unauthorized') {
        [void](Connect-E2eAdmin)
        $response = Invoke-E2eHttp -Client $context.Http -Method $Method -Url $url -Body $Body
    }
    return $response
}

function Get-E2eOverview {
    $response = Invoke-E2eAdmin -Path 'overview'
    Assert-E2eStatus $response 200 'GET overview'
    return $response.Json
}

function Get-E2eServer {
    $response = Invoke-E2eAdmin -Path 'server'
    Assert-E2eStatus $response 200 'GET server'
    return $response.Json
}

# 立即让网关轮询一次服务端，返回服务端视图。
function Invoke-E2eServerRefresh {
    $response = Invoke-E2eAdmin -Method POST -Path 'server/refresh'
    Assert-E2eStatus $response 200 'POST server/refresh'
    return $response.Json
}

# 绑定服务端；返回 { Status, Text, Json }（失败时 400 + code：token_rejected / not_a_server / server_not_ready / unreachable）。
function Set-E2eServerBinding {
    param([string]$Name, [string]$Address, [string]$Token)
    return Invoke-E2eAdmin -Method POST -Path 'server/bind' -Body @{ name = $Name; address = $Address; token = $Token }
}

function Set-E2eMaintenance {
    param([Parameter(Mandatory = $true)][bool]$Enabled)
    $response = Invoke-E2eAdmin -Method PUT -Path 'maintenance' -Body @{ maintenance = $Enabled }
    Assert-E2eStatus $response 200 'PUT maintenance'
    return $response.Json
}

function Get-E2eManifestPath {
    param([ValidateSet('content', 'launcher')][string]$Kind, [string]$Version)
    $context = Get-E2eContext
    return (Join-Path $context.Env.dirs.cdn ("manifests\{0}-{1}.json" -f $Kind, $Version))
}

# 更新内容的默认文字：取 env.json 中该版本的 notes，没有时用一句占位。
function Get-E2eDefaultNotes {
    param([ValidateSet('content', 'launcher')][string]$Kind, [string]$Version)
    $entry = (Get-E2eContext).Env.$Kind | Where-Object { $_.version -eq $Version }
    if ($null -ne $entry -and $entry.notes) { return $entry.notes }
    return "e2e $Kind $Version"
}

# 预检游戏版本（不写库）。ManifestPath 缺省时取 cdn/manifests/content-<Version>.json。返回 { Status, Text, Json }。
function Test-E2eContentVersion {
    param([string]$Version, [string]$ManifestPath)
    if (-not $ManifestPath) { $ManifestPath = Get-E2eManifestPath content $Version }
    $manifest = [IO.File]::ReadAllText($ManifestPath, $global:DfoE2eUtf8)
    return Invoke-E2eAdmin -Method POST -Path 'versions/content/preview' -Body @{ manifest = $manifest }
}

# 添加游戏版本。返回 { Status, Text, Json }：成功 201，失败 400（code 为第一条错误）。
function Add-E2eContentVersion {
    param([string]$Version, [string]$ManifestPath, [string]$Notes)
    if (-not $ManifestPath) { $ManifestPath = Get-E2eManifestPath content $Version }
    if (-not $Notes) { $Notes = Get-E2eDefaultNotes content $Version }
    $manifest = [IO.File]::ReadAllText($ManifestPath, $global:DfoE2eUtf8)
    return Invoke-E2eAdmin -Method POST -Path 'versions/content' -Body @{ manifest = $manifest; notes = $Notes }
}

function Test-E2eLauncherVersion {
    param([string]$Version, [string]$ManifestPath)
    if (-not $ManifestPath) { $ManifestPath = Get-E2eManifestPath launcher $Version }
    $manifest = [IO.File]::ReadAllText($ManifestPath, $global:DfoE2eUtf8)
    return Invoke-E2eAdmin -Method POST -Path 'versions/launcher/preview' -Body @{ manifest = $manifest }
}

function Add-E2eLauncherVersion {
    param([string]$Version, [string]$ManifestPath, [string]$Notes)
    if (-not $ManifestPath) { $ManifestPath = Get-E2eManifestPath launcher $Version }
    if (-not $Notes) { $Notes = Get-E2eDefaultNotes launcher $Version }
    $manifest = [IO.File]::ReadAllText($ManifestPath, $global:DfoE2eUtf8)
    return Invoke-E2eAdmin -Method POST -Path 'versions/launcher' -Body @{ manifest = $manifest; notes = $Notes }
}

function Add-E2eNotice {
    param([string]$Title, [string]$Body)
    $response = Invoke-E2eAdmin -Method POST -Path 'notices' -Body @{ title = $Title; body = $Body }
    Assert-E2eStatus $response 201 'POST notices'
    return $response.Json
}

# 添加活动。StartsAt/EndsAt 为 DateTime（按 UTC 发送）或 $null。
function Add-E2eEvent {
    param([string]$Name, [string]$Summary = '', $StartsAt = $null, $EndsAt = $null, [bool]$Carousel = $false)
    $body = @{ name = $Name; summary = $Summary; carousel = $Carousel }
    if ($null -ne $StartsAt) { $body.startsAt = ([DateTime]$StartsAt).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
    if ($null -ne $EndsAt) { $body.endsAt = ([DateTime]$EndsAt).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
    $response = Invoke-E2eAdmin -Method POST -Path 'events' -Body $body
    Assert-E2eStatus $response 201 'POST events'
    return $response.Json
}

function Get-E2eAudit {
    param([int]$Page = 1, [int]$PageSize = 20)
    $response = Invoke-E2eAdmin -Path ("audit?page={0}&pageSize={1}" -f $Page, $PageSize)
    Assert-E2eStatus $response 200 'GET audit'
    return $response.Json
}

# ---- mock 游戏服务端 ----

# 切换模式（healthy / unauthorized / invalid / down / ratelimited / notready / gatedisabled）、报告的 PVF、注册开关；只给出的项会改。返回当前状态。
function Set-E2eMockServer {
    param(
        [ValidateSet('healthy', 'unauthorized', 'invalid', 'down', 'ratelimited', 'notready', 'gatedisabled')][string]$Mode,
        [string]$Pvf,
        $Registration = $null
    )
    $context = Get-E2eContext
    $body = @{}
    if ($Mode) { $body.mode = $Mode }
    if ($Pvf) { $body.pvfSha256 = $Pvf }
    if ($null -ne $Registration) { $body.registration = [bool]$Registration }
    $response = Invoke-E2eHttp -Client $context.Http -Method POST -Url ($context.Env.urls.gameServer + 'mock/control') -Body $body
    Assert-E2eStatus $response 200 'mock 服务端 /mock/control'
    return $response.Json
}

# 让 mock 服务端报告某个游戏版本的 Script.pvf 哈希（版本号取 env.json 的 content 列表）。
function Set-E2eMockPvf {
    param([string]$ContentVersion, [string]$Sha256)
    if (-not $Sha256) {
        $entry = (Get-E2eContext).Env.content | Where-Object { $_.version -eq $ContentVersion }
        if ($null -eq $entry) { throw "env.json 里没有游戏版本 $ContentVersion。" }
        $Sha256 = $entry.pvfSha256
    }
    return Set-E2eMockServer -Pvf $Sha256
}

# mock 服务端收到的注册与登录请求（路径、loginId、X-Forwarded-For、token 是否正确、状态码）。
function Get-E2eMockServerRequests {
    $context = Get-E2eContext
    $response = Invoke-E2eHttp -Client $context.Http -Url ($context.Env.urls.gameServer + 'mock/requests')
    Assert-E2eStatus $response 200 'mock 服务端 /mock/requests'
    return @($response.Json)
}

# ---- mock CDN ----

# mock CDN 收到的请求（按到达顺序：method、path、range、statusCode、receivedAt）。
function Get-E2eCdnRequests {
    $context = Get-E2eContext
    $response = Invoke-E2eHttp -Client $context.Http -Url ($context.Env.urls.cdn + 'mock/requests')
    Assert-E2eStatus $response 200 'mock CDN /mock/requests'
    return @($response.Json)
}

function Get-E2eObjectPath {
    param([string]$Sha256)
    $sha = $Sha256.ToLowerInvariant()
    return (Join-Path (Get-E2eContext).Env.dirs.cdn ("objects\{0}\{1}" -f $sha.Substring(0, 2), $sha))
}

# 把 CDN 上的一个对象挪开（改名为 .hidden），之后请求它得到 404；Restore-E2eCdnObject 挪回来。
function Hide-E2eCdnObject {
    param([string]$Sha256)
    $path = Get-E2eObjectPath $Sha256
    Move-Item -LiteralPath $path -Destination ($path + '.hidden')
    return $path
}

function Restore-E2eCdnObject {
    param([string]$Sha256)
    $path = Get-E2eObjectPath $Sha256
    Move-Item -LiteralPath ($path + '.hidden') -Destination $path
    return $path
}

# 某个已发布游戏版本中某个文件的条目（path、size、sha256、zsize）。
function Get-E2eManifestFile {
    param([string]$Version, [string]$Path)
    $manifest = Read-E2eJson (Get-E2eManifestPath content $Version)
    return ($manifest.files | Where-Object { $_.path -eq $Path })
}

# ---- 发布新版本（写到 cdn/，之后用 Add-E2eContentVersion / Add-E2eLauncherVersion 加进网关）----

# 用发布工具发布一个游戏版本。Base 为上一版版本号（取 cdn/manifests/content-<Base>.json）。返回版本文件路径。
function Publish-E2eContent {
    param([string]$Source, [string]$Version, [string]$Base)
    $context = Get-E2eContext
    $arguments = @('content', '--source', $Source, '--version', $Version, '--key', $context.Env.files.privateKey,
        '--out', $context.Env.dirs.cdn, '--object-base', $context.Env.urls.objectBase)
    if ($Base) { $arguments += @('--base', (Get-E2eManifestPath content $Base)) }
    [void](Invoke-E2eNative -Name "publish-content-$Version" -FilePath $context.Env.tools.releaseTool -Arguments $arguments `
        -LogDirectory $context.Env.dirs.logs)
    return (Get-E2eManifestPath content $Version)
}

# 用发布工具打包并签名一个启动器版本（Source 为启动器发布目录或 zip）。返回启动器配置路径。
function Publish-E2eLauncher {
    param([string]$Source, [string]$Version)
    $context = Get-E2eContext
    $arguments = @('launcher', '--source', $Source, '--version', $Version, '--key', $context.Env.files.privateKey,
        '--out', $context.Env.dirs.cdn, '--url-base', $context.Env.urls.cdn.TrimEnd('/'))
    [void](Invoke-E2eNative -Name "publish-launcher-$Version" -FilePath $context.Env.tools.releaseTool -Arguments $arguments `
        -LogDirectory $context.Env.dirs.logs)
    return (Get-E2eManifestPath launcher $Version)
}

# 用测试私钥给任意 JSON 签名（不做内容校验）。返回输出文件路径。
function New-E2eSignedJson {
    param([string]$Json, [string]$OutFile)
    $context = Get-E2eContext
    $unsigned = $OutFile + '.unsigned.json'
    Write-E2eText -Path $unsigned -Text $Json
    [void](Invoke-E2eNative -Name ('sign-' + [IO.Path]::GetFileNameWithoutExtension($OutFile)) -FilePath $context.Env.tools.e2eSigner `
        -Arguments @('--key', $context.Env.files.privateKey, '--in', $unsigned, '--out', $OutFile) -LogDirectory $context.Env.dirs.logs)
    return $OutFile
}

# 构造一份"签名有效、内容违规"的游戏版本文件：以已发布的 BaseVersion 为底，改版本号，追加一个路径为 Path 的条目
# （内容借用 Script.pvf 的对象，下载本身能成功）。默认 Path 为 ../evil.txt。写到 Root/forged/。
function New-E2eForgedContent {
    param([string]$BaseVersion = '1.0.0', [string]$Version = '9.0.0', [string]$Path = '../evil.txt')
    $context = Get-E2eContext
    $manifest = Read-E2eJson (Get-E2eManifestPath content $BaseVersion)
    $manifest.PSObject.Properties.Remove('signature')
    $manifest.version = $Version
    $pvf = $manifest.files | Where-Object { $_.path -eq 'Script.pvf' }
    $entry = [ordered]@{ path = $Path; size = $pvf.size; sha256 = $pvf.sha256 }
    if ($null -ne $pvf.PSObject.Properties['zsize']) { $entry.zsize = $pvf.zsize }
    $manifest.files = @($manifest.files) + @([pscustomobject]$entry)
    $directory = Join-Path $context.Root 'forged'
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $outFile = Join-Path $directory ("content-{0}.json" -f $Version)
    if (Test-Path -LiteralPath $outFile) { Remove-Item -LiteralPath $outFile -Force }
    return New-E2eSignedJson -Json ($manifest | ConvertTo-Json -Depth 20) -OutFile $outFile
}

# 起一个"冒牌网关"：用 mock CDN 静态托管当前网关 status、notices、events、changelog、launcher 的快照，
# 只把 content 换成 ContentManifest 指定的文件。用来把网关不会接受的版本文件直接交给启动器。返回它的基地址。
function Start-E2eRogueGateway {
    param([string]$ContentManifest, [int]$Port = 0)
    $context = Get-E2eContext
    if ($Port -eq 0) { $Port = [int]$context.Env.ports.rogue }
    $root = Join-Path $context.Root 'rogue'
    $api = Join-Path $root 'api\launcher\v2'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    New-Item -ItemType Directory -Path $api -Force | Out-Null
    foreach ($name in @('status', 'notices', 'events', 'launcher')) {
        $response = Invoke-E2ePublic -Path $name
        Assert-E2eStatus $response 200 "GET $name"
        Write-E2eText -Path (Join-Path $api $name) -Text $response.Text
    }
    $changelog = Invoke-E2ePublic -Path 'changelog?page=1&pageSize=50'
    Assert-E2eStatus $changelog 200 'GET changelog'
    Write-E2eText -Path (Join-Path $api 'changelog') -Text $changelog.Text
    Copy-Item -LiteralPath $ContentManifest -Destination (Join-Path $api 'content')

    $record = Start-E2eBackground -Name 'rogue-gateway' -FilePath $context.Env.tools.mocks `
        -Arguments @('cdn', '--port', [string]$Port, '--root', $root) -WorkingDirectory (Split-Path -Parent $context.Env.tools.mocks) `
        -LogDirectory $context.Env.dirs.logs
    Add-E2ePidRecord $context.Root $record
    Wait-E2ePort -Port $Port -Record $record
    return ("http://127.0.0.1:{0}/" -f $Port)
}

# 结束冒牌网关：从 pids.json 的记录出发（核对 PID、启动时间与可执行文件），连同它在 Root 之下的子进程。
function Stop-E2eRogueGateway {
    $context = Get-E2eContext
    $record = @(Read-E2ePidRecords $context.Root | Where-Object { $_.name -eq 'rogue-gateway' })
    if ($record.Count -eq 0) { return @() }
    $rows = Select-E2eStopTargets -Table (Get-E2eProcessTable) -Root $context.Root -Records $record
    return (Stop-E2eProcessRows -Rows $rows)
}

# ---- 游戏目录与启动器 ----

# 改游戏目录 Launcher.ini 的 BaseUrl（缺省恢复为网关地址）。
function Set-E2eLauncherBaseUrl {
    param([string]$Url)
    $context = Get-E2eContext
    if (-not $Url) { $Url = $context.Env.urls.gateway }
    Write-E2eText -Path $context.Env.files.launcherIni -Text ("[Launcher]`r`nBaseUrl={0}`r`n" -f $Url)
}

# 从游戏目录启动引导器 DfoLauncher.exe（玩家的入口）。CdpPort 非 0 时打开 WebView2 远程调试端口，供 CDP 驱动界面。
# WebView2 的用户数据放到 Root\webview2（WEBVIEW2_USER_DATA_FOLDER），不与本机正常使用的启动器共用浏览器进程。
# 启动器代码在 BlazorWebViewInitializing 里显式指定了 UserDataFolder；WebView2 的环境变量优先于代码传入的参数，
# 实测见 TASK-13 Result 第 2 轮。
function Start-E2eLauncher {
    param([int]$CdpPort = 9333, [string[]]$Arguments = @())
    $context = Get-E2eContext
    $game = $context.Env.dirs.game
    $webView2Data = Join-Path $context.Root 'webview2'
    New-Item -ItemType Directory -Path $webView2Data -Force | Out-Null
    $names = @('WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS', 'WEBVIEW2_USER_DATA_FOLDER')
    $saved = @{}
    foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
    if ($CdpPort -ne 0) {
        [Environment]::SetEnvironmentVariable('WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS', "--remote-debugging-port=$CdpPort", 'Process')
    }
    [Environment]::SetEnvironmentVariable('WEBVIEW2_USER_DATA_FOLDER', $webView2Data, 'Process')
    try {
        $startArgs = @{ FilePath = (Join-Path $game 'DfoLauncher.exe'); WorkingDirectory = $game; PassThru = $true }
        if ($Arguments.Count -gt 0) { $startArgs.ArgumentList = (Join-E2eArguments $Arguments) }
        return (Start-Process @startArgs)
    }
    finally {
        foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    }
}

# 游戏目录下正在运行的进程（引导器、启动器、假 DNF.exe），按可执行文件路径判断。
function Get-E2eGameProcesses {
    $game = (Get-E2eContext).Env.dirs.game.TrimEnd('\') + '\'
    return @(Get-E2eProcessTable | Where-Object { $_.Path -and $_.Path.StartsWith($game, [StringComparison]::OrdinalIgnoreCase) })
}

# 结束可执行文件在游戏目录下的全部进程（引导器、启动器、假 DNF.exe），连同 conhost、WebView2 子进程。返回每个进程的结果。
# DryRun 时只列出（已逐个打开句柄核对），不结束。结束的正是这次选出并核对过的那一组进程；
# 其中只要有一个既不在 Root 下、也不是 conhost.exe / msedgewebview2.exe，就整组拒绝，什么都不结束。
function Stop-E2eLauncher {
    param([switch]$DryRun)
    $context = Get-E2eContext
    $rows = @(Select-E2eStopTargets -Table (Get-E2eProcessTable) -Root $context.Root -PathPrefix $context.Env.dirs.game)
    $foreign = @($rows | Where-Object {
            -not (Test-E2ePathUnder $_.Path $context.Root) -and
            ($global:DfoE2eChildWhitelist -notcontains ([string]$_.Name).ToLowerInvariant())
        })
    # WebView2 进程还要核对用户数据目录在 Root 下（Start-E2eLauncher 设置的 WEBVIEW2_USER_DATA_FOLDER）。
    $webViewIds = @($rows | Where-Object { ([string]$_.Name).ToLowerInvariant() -eq 'msedgewebview2.exe' } | ForEach-Object { $_.Pid })
    if ($webViewIds.Count -gt 0) {
        $userData = (Join-Path $context.Root 'webview2').TrimEnd('\') + '\'
        foreach ($process in Get-CimInstance -ClassName Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object { $webViewIds -contains [int]$_.ProcessId }) {
            if (-not ([string]$process.CommandLine).Contains($userData)) {
                $foreign += @($rows | Where-Object { $_.Pid -eq [int]$process.ProcessId })
            }
        }
    }
    if ($foreign.Count -gt 0) {
        throw ("拒绝结束：选中了不属于环境的进程：" + (($foreign | ForEach-Object { "{0} ({1}) {2}" -f $_.Name, $_.Pid, $_.Path }) -join '; '))
    }
    return (Stop-E2eProcessRows -Rows $rows -DryRun:$DryRun)
}

# 运行 CDP 驱动 Tool/e2e/launcher_cdp.py。输出是 JSON 时返回解析后的对象，否则返回文本；退出码非 0 时抛出。
function Invoke-E2eUi {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments)
    $script = Join-Path $global:DfoE2eRepoRoot 'Tool\e2e\launcher_cdp.py'
    $savedEncoding = [Console]::OutputEncoding
    $savedIo = $env:PYTHONIOENCODING
    try {
        [Console]::OutputEncoding = $global:DfoE2eUtf8
        $env:PYTHONIOENCODING = 'utf-8'
        $output = & python $script @Arguments
        $code = $LASTEXITCODE
    }
    finally {
        [Console]::OutputEncoding = $savedEncoding
        $env:PYTHONIOENCODING = $savedIo
    }
    $text = (@($output) | ForEach-Object { [string]$_ }) -join "`n"
    if ($code -ne 0) { throw ("launcher_cdp.py {0} 失败（退出码 {1}）：{2}" -f ($Arguments -join ' '), $code, $text) }
    $trimmed = $text.Trim()
    if ($trimmed.StartsWith('{') -or $trimmed.StartsWith('[')) {
        try { return ($trimmed | ConvertFrom-Json) } catch { return $text }
    }
    return $text
}

# 让假 DNF.exe 正常退出（它每 200ms 检查一次 fake-dnf.stop）。
function Stop-E2eFakeGame {
    $game = (Get-E2eContext).Env.dirs.game
    Write-E2eText -Path (Join-Path $game 'fake-dnf.stop') -Text 'stop'
}

# 假 DNF.exe 记录的启动参数（fake-dnf-launch.json），没有时返回 $null。
function Get-E2eFakeGameLaunch {
    $path = Join-Path (Get-E2eContext).Env.dirs.game 'fake-dnf-launch.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    return Read-E2eJson $path
}

# 游戏目录的版本状态：installed.json 的版本、未提交的应用记录、current.json、引导器哈希、版本目录。
function Get-E2eGameState {
    $context = Get-E2eContext
    $game = $context.Env.dirs.game
    $installedPath = Join-Path $game '.dnfupdate\installed.json'
    $installed = if (Test-Path -LiteralPath $installedPath) { (Read-E2eJson $installedPath).version } else { $null }
    $pending = @(Get-ChildItem -LiteralPath (Join-Path $game '.dnfupdate') -Filter 'applying*.json' -ErrorAction SilentlyContinue |
        ForEach-Object { [pscustomobject]@{ File = $_.Name; Version = (Read-E2eJson $_.FullName).version } })
    $currentPath = Join-Path $game 'launcher\current.json'
    $current = if (Test-Path -LiteralPath $currentPath) { Read-E2eJson $currentPath } else { $null }
    $bootstrapper = Join-Path $game 'DfoLauncher.exe'
    return [pscustomobject]@{
        InstalledVersion    = $installed
        PendingRecords      = $pending
        Current             = $current
        BootstrapperSha256  = if (Test-Path -LiteralPath $bootstrapper) { Get-E2eSha256 $bootstrapper } else { $null }
        AppDirectories      = @(Get-ChildItem -LiteralPath (Join-Path $game 'launcher') -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
        StagingFiles        = @(Get-ChildItem -LiteralPath (Join-Path $game '.dnfupdate\staging') -File -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
    }
}

# 按某个已发布游戏版本逐个比对游戏目录中的文件（大小与 sha256），返回不一致的条目；为空表示与该版本完全一致。
# 另报告"该版本没有、但 ExtraPaths 里列出的文件仍然存在"的情况（用来确认被删除的文件确实删掉了）。
function Compare-E2eGameFiles {
    param([string]$Version, [string[]]$ExtraPaths = @())
    $context = Get-E2eContext
    $game = $context.Env.dirs.game
    $manifest = Read-E2eJson (Get-E2eManifestPath content $Version)
    $problems = New-Object System.Collections.ArrayList
    foreach ($file in $manifest.files) {
        $path = Join-Path $game ($file.path -replace '/', '\')
        if (-not (Test-Path -LiteralPath $path)) {
            [void]$problems.Add([pscustomobject]@{ Path = $file.path; Problem = 'missing'; Expected = $file.sha256; Actual = $null })
            continue
        }
        $actual = Get-E2eSha256 $path
        if ($actual -ne $file.sha256.ToLowerInvariant()) {
            [void]$problems.Add([pscustomobject]@{ Path = $file.path; Problem = 'changed'; Expected = $file.sha256; Actual = $actual })
        }
    }
    foreach ($extra in $ExtraPaths) {
        if (Test-Path -LiteralPath (Join-Path $game ($extra -replace '/', '\'))) {
            [void]$problems.Add([pscustomobject]@{ Path = $extra; Problem = 'should-not-exist'; Expected = $null; Actual = 'exists' })
        }
    }
    return @($problems)
}

# 以独占方式打开一个文件并一直占着（另起一个隐藏的 PowerShell 进程），让启动器写入或删除它时失败。
# 用 Stop-E2eFileLock 结束；停止脚本也会结束它。
function Start-E2eFileLock {
    param([string]$Path)
    $context = Get-E2eContext
    $full = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "文件不存在：$full" }
    $escaped = $full.Replace("'", "''")
    $command = "`$f = [IO.File]::Open('$escaped', 'Open', 'ReadWrite', 'None'); while (`$true) { Start-Sleep -Seconds 1 }"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $process = Start-Process -FilePath 'powershell.exe' -ArgumentList ('-NoProfile -NonInteractive -EncodedCommand ' + $encoded) `
        -WindowStyle Hidden -PassThru
    $null = $process.Handle
    $record = [pscustomobject]@{
        name      = 'file-lock-' + $process.Id
        pid       = $process.Id
        startTime = $process.StartTime.ToUniversalTime().ToString('o')
        path      = [DfoE2e.ProcessImage]::Get($process.Handle)
        exe       = 'powershell.exe'
        log       = $null
        errorLog  = $null
        lockPath  = $full
    }
    Add-E2ePidRecord $context.Root $record
    # 等到文件确实被占住。
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $probe = [IO.File]::Open($full, 'Open', 'Read', 'ReadWrite')
            $probe.Dispose()
        }
        catch {
            return $record
        }
        Start-Sleep -Milliseconds 200
    }
    throw "没能占住文件：$full"
}

function Stop-E2eFileLock {
    $context = Get-E2eContext
    $records = @(Read-E2ePidRecords $context.Root)
    foreach ($record in $records | Where-Object { $_.name -like 'file-lock-*' }) {
        # 核对 PID、启动时间与可执行文件后，用已打开的句柄结束，不按 PID 结束。
        $process = Get-E2eRecordedProcess $record
        if ($null -ne $process) {
            try { $process.Kill() } finally { $process.Dispose() }
        }
    }
    Write-E2eJson -Path (Get-E2ePidsPath $context.Root) -Value @($records | Where-Object { $_.name -notlike 'file-lock-*' })
}
