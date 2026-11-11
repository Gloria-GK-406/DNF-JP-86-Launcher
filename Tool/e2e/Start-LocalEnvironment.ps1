<#
.SYNOPSIS
  一键准备并启动本地 e2e 环境（RQ-053）：测试密钥、各组件构建与发布、三个内容版本与三个启动器版本、
  mock CDN、mock 游戏服务端、网关及其初始化、装有旧版本的游戏目录，最后写出 env.json。只支持 Windows PowerShell 5.1。

.DESCRIPTION
  全部产物都在 Root（默认 <仓库>/artifacts/e2e，已被 git 忽略）之下：
    bin/        各组件的发布输出（发布工具、mocks、假游戏、网关、签名小工具、两版 AOT 引导器、三版启动器）
    keys/       测试签名密钥（signing.key / signing.pub）
    secrets.json  后台初始密码与服务端 token（只在这里，不进仓库、不写进 env.json）
    client/v1..v3 假客户端三个版本的源目录
    cdn/        发布工具输出（objects/、manifests/、launcher/），由 mock CDN 托管
    gateway/    网关数据库、会话密钥
    game/       已安装 content 1.0.0 与启动器 1.0.0 的游戏目录
    webview2/   Start-E2eLauncher 启动的启动器的 WebView2 用户数据
    logs/       各进程与构建日志
    pids.json   后台进程记录（停止脚本用）
    env.json    地址、端口、目录、产物路径
  进程在后台运行，脚本结束后继续运行；用 Stop-LocalEnvironment.ps1 停止。

.PARAMETER Clean
  Root 不为空时先停止环境、再清空 Root。没有这个开关而 Root 不为空时直接报错。

.PARAMETER ReuseBuild
  与 -Clean 一起用：保留 bin/ 与 keys/（上次完整构建的产物与对应的测试密钥），跳过构建，其余全部重建。
#>
[CmdletBinding()]
param(
    [string]$Root,
    [int]$GatewayPort = 18180,
    [int]$CdnPort = 18181,
    [int]$GameServerPort = 18182,
    [int]$RoguePort = 18183,
    [switch]$Clean,
    [switch]$ReuseBuild
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\E2eApi.ps1')

$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Step {
    param([string]$Text)
    Write-Host ("[{0,6:N1}s] {1}" -f $clock.Elapsed.TotalSeconds, $Text)
}

$repo = $global:DfoE2eRepoRoot.TrimEnd('\')
$Root = (Resolve-E2eRoot $Root).TrimEnd('\')

# ---- 0. 检查 Root 与端口 ----

Assert-E2eRoot -Root $Root

$bin = Join-Path $Root 'bin'
$keys = Join-Path $Root 'keys'
$buildMarker = Join-Path $bin '.build-complete.json'
$marker = Join-Path $Root $global:DfoE2eRootMarker

if ((Test-Path -LiteralPath $Root) -and @(Get-ChildItem -LiteralPath $Root -Force).Count -gt 0) {
    if (-not $Clean) {
        throw "Root 不为空：$Root。加 -Clean 先停止环境并清空。"
    }
    Assert-E2eRoot -Root $Root -RequireMarker
    Write-Step '停止已有环境'
    & (Join-Path $PSScriptRoot 'Stop-LocalEnvironment.ps1') -Root $Root
    if ($LASTEXITCODE -ne 0) { throw '已有环境没能停干净，先处理残留进程。' }
    $keep = @($global:DfoE2eRootMarker)
    if ($ReuseBuild) {
        if (-not (Test-Path -LiteralPath $buildMarker) -or -not (Test-Path -LiteralPath (Join-Path $keys 'signing.key'))) {
            throw '没有可复用的完整构建（bin/.build-complete.json 或 keys/ 缺失），去掉 -ReuseBuild 重新构建。'
        }
        $keep += @('bin', 'keys')
    }
    Write-Step ('清空 ' + $Root + $(if ($ReuseBuild) { '（保留 bin/、keys/）' } else { '' }))
    foreach ($item in Get-ChildItem -LiteralPath $Root -Force) {
        if ($keep -contains $item.Name) { continue }
        for ($attempt = 0; ; $attempt++) {
            try {
                Remove-Item -LiteralPath $item.FullName -Recurse -Force
                break
            }
            catch {
                if ($attempt -ge 10) { throw }
                Start-Sleep -Milliseconds 300
            }
        }
    }
}
elseif ($ReuseBuild) {
    throw '-ReuseBuild 只能和 -Clean 一起用于已有环境。'
}

New-Item -ItemType Directory -Path $Root -Force | Out-Null
Write-E2eText -Path $marker -Text "本目录由 Tool/e2e/Start-LocalEnvironment.ps1 创建，-Clean 会清空它。`n"

foreach ($port in @($GatewayPort, $CdnPort, $GameServerPort, $RoguePort)) {
    if (Test-E2ePortOpen $port) {
        throw "端口 $port 已被占用。先运行 Stop-LocalEnvironment.ps1，或换端口。"
    }
}

$logs = Join-Path $Root 'logs'
$buildLogs = Join-Path $logs 'build'
$cdn = Join-Path $Root 'cdn'
$clients = Join-Path $Root 'client'
$game = Join-Path $Root 'game'
$gatewayData = Join-Path $Root 'gateway'
New-Item -ItemType Directory -Path $logs, $cdn, $clients, $gatewayData -Force | Out-Null

$gatewayUrl = "http://127.0.0.1:$GatewayPort/"
$cdnUrl = "http://127.0.0.1:$CdnPort/"
$gameServerUrl = "http://127.0.0.1:$GameServerPort/"
$objectBase = $cdnUrl + 'objects/'

$tools = [ordered]@{
    releaseTool   = Join-Path $bin 'releasetool\Dfo.ReleaseTool.exe'
    mocks         = Join-Path $bin 'mocks\Dfo.Launcher.Mocks.exe'
    gateway       = Join-Path $bin 'gateway\Dfo.Launcher.Gateway.exe'
    e2eSigner     = Join-Path $bin 'e2esigner\Dfo.E2eSigner.exe'
    fakeGame      = Join-Path $bin 'fakegame'
    bootstrappers = [ordered]@{
        '1.0.0' = Join-Path $bin 'bootstrapper-1.0.0\DfoLauncher.exe'
        '1.0.1' = Join-Path $bin 'bootstrapper-1.0.1\DfoLauncher.exe'
    }
}

# 三个启动器版本：1.0.2 是损坏版本，包内的 Dfo.Launcher.exe 换成假游戏程序，启动后不会确认。
$launcherBuilds = @(
    [ordered]@{ version = '1.0.0'; source = Join-Path $bin 'launcher-1.0.0'; bootstrapper = '1.0.0'; broken = $false; notes = "首个启动器版本" },
    [ordered]@{ version = '1.0.1'; source = Join-Path $bin 'launcher-1.0.1'; bootstrapper = '1.0.1'; broken = $false; notes = "启动器 1.0.1`n- 附带新的引导器" },
    [ordered]@{ version = '1.0.2'; source = Join-Path $bin 'launcher-1.0.2-broken'; bootstrapper = '1.0.1'; broken = $true; notes = "启动器 1.0.2`n- 损坏版本，用于回退测试" }
)

$failed = $true
try {
    # ---- 1. PATH：NativeAOT 链接时 vcvarsall 按名字调用 vswhere.exe ----

    $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path -LiteralPath $installer) {
        if (-not (($env:PATH -split ';') -contains $installer)) {
            $env:PATH = $installer + ';' + $env:PATH
        }
        Write-Step "PATH 已包含 $installer"
    }
    else {
        Write-Step "警告：没有找到 $installer，引导器 AOT 发布可能找不到 vswhere.exe"
    }

    # ---- 2. 构建与发布、生成测试密钥 ----

    function Publish-Project {
        param([string]$Name, [string]$Project, [string[]]$Extra = @())
        Write-Step "发布 $Name"
        $arguments = @('publish', (Join-Path $repo $Project), '-c', 'Release', '-o', (Join-Path $bin $Name), '--nologo') + $Extra
        [void](Invoke-E2eNative -Name "publish-$Name" -FilePath 'dotnet' -Arguments $arguments -LogDirectory $buildLogs)
    }

    if ($ReuseBuild) {
        Write-Step '复用 bin/ 与 keys/，跳过构建'
        $publicKey = ([IO.File]::ReadAllText((Join-Path $keys 'signing.pub'))).Trim()
        if ((Read-E2eJson $buildMarker).publicKey -ne $publicKey) { throw 'bin/ 的构建与 keys/ 中的公钥不一致，去掉 -ReuseBuild 重新构建。' }
    }
    else {
        if (Test-Path -LiteralPath $bin) { Remove-Item -LiteralPath $bin -Recurse -Force }
        Publish-Project 'releasetool' 'Launcher\Dfo.ReleaseTool'
        Publish-Project 'mocks' 'Launcher\Dfo.Launcher.Mocks'
        Publish-Project 'fakegame' 'Launcher\Dfo.Launcher.FakeGame'
        Publish-Project 'gateway' 'Launcher\Dfo.Launcher.Gateway'
        Publish-Project 'e2esigner' 'Tool\e2e\E2eSigner'
        foreach ($version in $tools.bootstrappers.Keys) {
            Publish-Project "bootstrapper-$version" 'Launcher\Dfo.Launcher.Bootstrapper' @('-r', 'win-x64', "-p:Version=$version")
        }

        Write-Step '生成测试签名密钥'
        if (Test-Path -LiteralPath $keys) { Remove-Item -LiteralPath $keys -Recurse -Force }
        [void](Invoke-E2eNative -Name 'keygen' -FilePath $tools.releaseTool -Arguments @('keygen', '--out', $keys) -LogDirectory $buildLogs)
        $publicKey = ([IO.File]::ReadAllText((Join-Path $keys 'signing.pub'))).Trim()

        foreach ($build in $launcherBuilds | Where-Object { -not $_.broken }) {
            Publish-Project ('launcher-' + $build.version) 'Launcher\Dfo.Launcher' @(
                '-r', 'win-x64', '--self-contained', 'false', "-p:Version=$($build.version)", "-p:LauncherSigningPublicKey=$publicKey")
            Copy-Item -LiteralPath $tools.bootstrappers[$build.bootstrapper] -Destination $build.source -Force
        }

        Write-Step '组装损坏的启动器 1.0.2'
        $broken = $launcherBuilds | Where-Object { $_.broken }
        Copy-Item -LiteralPath (Join-Path $bin 'launcher-1.0.1') -Destination $broken.source -Recurse
        Copy-Item -LiteralPath (Join-Path $tools.fakeGame 'DNF.exe') -Destination (Join-Path $broken.source 'Dfo.Launcher.exe') -Force
        foreach ($name in @('DNF.dll', 'DNF.runtimeconfig.json', 'DNF.deps.json')) {
            Copy-Item -LiteralPath (Join-Path $tools.fakeGame $name) -Destination $broken.source -Force
        }
        Copy-Item -LiteralPath $tools.bootstrappers[$broken.bootstrapper] -Destination $broken.source -Force

        Write-E2eJson -Path $buildMarker -Value ([ordered]@{ publicKey = $publicKey; builtAt = [DateTime]::UtcNow.ToString('o') })
    }

    $bootstrapperHashes = [ordered]@{}
    foreach ($version in $tools.bootstrappers.Keys) {
        $bootstrapperHashes[$version] = Get-E2eSha256 $tools.bootstrappers[$version]
    }
    if ($bootstrapperHashes['1.0.0'] -eq $bootstrapperHashes['1.0.1']) {
        Write-Step '警告：两版引导器字节相同，"引导器随包更新"无法通过哈希观察'
    }

    # ---- 3. 后台密码与服务端 token：只写进 Root/secrets.json ----

    Write-Step '生成后台密码与服务端 token'
    $secretsPath = Join-Path $Root 'secrets.json'
    $secrets = [ordered]@{ adminPassword = 'e2e-' + (New-E2eSecret 16); serverToken = New-E2eSecret 20 }
    Write-E2eJson -Path $secretsPath -Value $secrets

    # ---- 4. 假客户端三个版本（固定种子的伪随机数据，内容每次相同）----

    function New-SeededFile {
        param([string]$Path, [long]$Size, [int]$Seed)
        New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
        $random = New-Object System.Random($Seed)
        $buffer = New-Object byte[] 65536
        $stream = [IO.File]::Create($Path)
        try {
            $remaining = $Size
            while ($remaining -gt 0) {
                $random.NextBytes($buffer)
                $count = [int][Math]::Min($remaining, $buffer.Length)
                $stream.Write($buffer, 0, $count)
                $remaining -= $count
            }
        }
        finally {
            $stream.Dispose()
        }
    }

    function New-TextFile {
        param([string]$Path, [long]$MinimumSize)
        $builder = New-Object System.Text.StringBuilder
        $line = 0
        $bytes = 0
        while ($bytes -lt $MinimumSize) {
            $line++
            $text = "第 $line 行：本地测试用的说明文本，内容重复，可以压缩。0123456789 abcdefghijklmnopqrstuvwxyz`n"
            [void]$builder.Append($text)
            $bytes += $global:DfoE2eUtf8.GetByteCount($text)
        }
        Write-E2eText -Path $Path -Text $builder.ToString()
    }

    Write-Step '生成假客户端 v1、v2、v3'
    $v1 = Join-Path $clients 'v1'
    $v2 = Join-Path $clients 'v2'
    $v3 = Join-Path $clients 'v3'
    New-Item -ItemType Directory -Path $v1 -Force | Out-Null
    Get-ChildItem -LiteralPath $tools.fakeGame -File | Where-Object { $_.Extension -ne '.pdb' } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $v1 }
    New-SeededFile (Join-Path $v1 'Script.pvf') 4MB 1001
    New-SeededFile (Join-Path $v1 'ImagePacks2\sprite_a.NPK') 1MB 1101
    New-SeededFile (Join-Path $v1 'ImagePacks2\sprite_b.NPK') 2MB 1102
    New-SeededFile (Join-Path $v1 'ImagePacks2\sprite_c.NPK') 3MB 1103
    New-TextFile (Join-Path $v1 'data\manual.txt') 2MB
    New-SeededFile (Join-Path $v1 'data\sub\flags.dat') 4KB 1201

    # v2：改 Script.pvf；改 sprite_b；删 sprite_c；新增 8 MiB 的 sprite_d（让限速下的下载持续几秒，便于暂停与继续）。
    Copy-Item -LiteralPath $v1 -Destination $v2 -Recurse
    New-SeededFile (Join-Path $v2 'Script.pvf') 4MB 2001
    New-SeededFile (Join-Path $v2 'ImagePacks2\sprite_b.NPK') 2MB 2102
    Remove-Item -LiteralPath (Join-Path $v2 'ImagePacks2\sprite_c.NPK')
    New-SeededFile (Join-Path $v2 'ImagePacks2\sprite_d.NPK') 8MB 2104

    # v3：在 v2 的基础上，Script.pvf 与 sprite_b 回到 v1 的内容（"应用中断后有效版本变化"的场景）。
    Copy-Item -LiteralPath $v2 -Destination $v3 -Recurse
    Copy-Item -LiteralPath (Join-Path $v1 'Script.pvf') -Destination (Join-Path $v3 'Script.pvf') -Force
    Copy-Item -LiteralPath (Join-Path $v1 'ImagePacks2\sprite_b.NPK') -Destination (Join-Path $v3 'ImagePacks2\sprite_b.NPK') -Force

    $contentBuilds = @(
        [ordered]@{ version = '1.0.0'; source = $v1; base = $null; notes = "首个版本`n- 初始客户端文件" },
        [ordered]@{ version = '1.0.1'; source = $v2; base = '1.0.0'; notes = "- 更新 Script.pvf`n- 更新 ImagePacks2/sprite_b.NPK`n- 删除 ImagePacks2/sprite_c.NPK`n- 新增 ImagePacks2/sprite_d.NPK" },
        [ordered]@{ version = '1.0.2'; source = $v3; base = '1.0.1'; notes = "- Script.pvf 与 ImagePacks2/sprite_b.NPK 回到 1.0.0 的内容" }
    )

    # ---- 5. 发布产物到 cdn/ ----

    $manifests = Join-Path $cdn 'manifests'
    foreach ($build in $contentBuilds) {
        Write-Step ('发布游戏内容 ' + $build.version)
        $arguments = @('content', '--source', $build.source, '--version', $build.version, '--key', (Join-Path $keys 'signing.key'),
            '--out', $cdn, '--object-base', $objectBase)
        if ($build.base) { $arguments += @('--base', (Join-Path $manifests ("content-{0}.json" -f $build.base))) }
        [void](Invoke-E2eNative -Name ('release-content-' + $build.version) -FilePath $tools.releaseTool -Arguments $arguments -LogDirectory $logs)
    }
    foreach ($build in $launcherBuilds) {
        Write-Step ('发布启动器 ' + $build.version)
        [void](Invoke-E2eNative -Name ('release-launcher-' + $build.version) -FilePath $tools.releaseTool -Arguments @(
                'launcher', '--source', $build.source, '--version', $build.version, '--key', (Join-Path $keys 'signing.key'),
                '--out', $cdn, '--url-base', $cdnUrl.TrimEnd('/')) -LogDirectory $logs)
    }

    $pvf1 = Get-E2eSha256 (Join-Path $v1 'Script.pvf')

    # ---- env.json（先写一份，初始化网关时 E2eApi 函数要用；最后再补写一次）----

    $environment = [ordered]@{
        root      = $Root
        repo      = $repo
        ready     = $false
        ports     = [ordered]@{ gateway = $GatewayPort; cdn = $CdnPort; gameServer = $GameServerPort; rogue = $RoguePort }
        urls      = [ordered]@{
            gateway    = $gatewayUrl
            admin      = $gatewayUrl + 'admin/'
            adminApi   = $gatewayUrl + 'admin/api/'
            publicApi  = $gatewayUrl + 'api/launcher/v2/'
            cdn        = $cdnUrl
            objectBase = $objectBase
            gameServer = $gameServerUrl
        }
        dirs      = [ordered]@{
            game    = $game
            cdn     = $cdn
            logs    = $logs
            keys    = $keys
            bin     = $bin
            clients = $clients
            webView2 = Join-Path $Root 'webview2'
            gateway = $gatewayData
        }
        files     = [ordered]@{
            secrets         = $secretsPath
            pids            = Get-E2ePidsPath $Root
            privateKey      = Join-Path $keys 'signing.key'
            publicKey       = Join-Path $keys 'signing.pub'
            gatewayDatabase = Join-Path $gatewayData 'gateway.db'
            launcherIni     = Join-Path $game 'Launcher.ini'
            installed       = Join-Path $game '.dnfupdate\installed.json'
            currentPointer  = Join-Path $game 'launcher\current.json'
            fakeGameLaunch  = Join-Path $game 'fake-dnf-launch.json'
            fakeGameStop    = Join-Path $game 'fake-dnf.stop'
        }
        tools     = [ordered]@{
            releaseTool   = $tools.releaseTool
            mocks         = $tools.mocks
            gateway       = $tools.gateway
            e2eSigner     = $tools.e2eSigner
            fakeGame      = $tools.fakeGame
            bootstrappers = [ordered]@{
                '1.0.0' = [ordered]@{ path = $tools.bootstrappers['1.0.0']; sha256 = $bootstrapperHashes['1.0.0'] }
                '1.0.1' = [ordered]@{ path = $tools.bootstrappers['1.0.1']; sha256 = $bootstrapperHashes['1.0.1'] }
            }
        }
        gateway   = [ordered]@{ serverName = '本地测试'; pollIntervalSeconds = 2; signingPublicKey = $publicKey }
        content   = @($contentBuilds | ForEach-Object {
                [ordered]@{
                    version   = $_.version
                    source    = $_.source
                    manifest  = Join-Path $manifests ("content-{0}.json" -f $_.version)
                    pvfSha256 = Get-E2eSha256 (Join-Path $_.source 'Script.pvf')
                    notes     = $_.notes
                    inGateway = ($_.version -eq '1.0.0')
                }
            })
        launcher  = @($launcherBuilds | ForEach-Object {
                [ordered]@{
                    version            = $_.version
                    source             = $_.source
                    manifest           = Join-Path $manifests ("launcher-{0}.json" -f $_.version)
                    package            = Join-Path $cdn ("launcher\Dfo.Launcher-{0}-win-x64.zip" -f $_.version)
                    broken             = $_.broken
                    bootstrapperSha256 = $bootstrapperHashes[$_.bootstrapper]
                    notes              = $_.notes
                    inGateway          = ($_.version -eq '1.0.0')
                }
            })
    }
    $envPath = Join-Path $Root 'env.json'
    Write-E2eJson -Path $envPath -Value $environment

    # ---- 6. 启动后台进程 ----

    Write-Step "启动 mock CDN（$cdnUrl）"
    $mocksDirectory = Split-Path -Parent $tools.mocks
    $cdnRecord = Start-E2eBackground -Name 'mock-cdn' -FilePath $tools.mocks -Arguments @('cdn', '--port', [string]$CdnPort, '--root', $cdn) `
        -WorkingDirectory $mocksDirectory -LogDirectory $logs
    Add-E2ePidRecord $Root $cdnRecord
    Wait-E2ePort -Port $CdnPort -Record $cdnRecord

    Write-Step "启动 mock 游戏服务端（$gameServerUrl，PVF=$pvf1）"
    # token 经环境变量传入：命令行能被本机任何进程读到。
    $serverRecord = Start-E2eBackground -Name 'mock-gameserver' -FilePath $tools.mocks -Arguments @(
        'gameserver', '--port', [string]$GameServerPort, '--pvf', $pvf1) `
        -WorkingDirectory $mocksDirectory -LogDirectory $logs -Environment @{ DFO_MOCK_SERVER_TOKEN = $secrets.serverToken }
    Add-E2ePidRecord $Root $serverRecord
    Wait-E2ePort -Port $GameServerPort -Record $serverRecord

    Write-Step "启动网关（$gatewayUrl）"
    $gatewayRecord = Start-E2eBackground -Name 'gateway' -FilePath $tools.gateway -Arguments @() `
        -WorkingDirectory (Split-Path -Parent $tools.gateway) -LogDirectory $logs -Environment @{
        ASPNETCORE_URLS                 = $gatewayUrl.TrimEnd('/')
        ASPNETCORE_ENVIRONMENT          = 'Production'
        Gateway__DatabasePath           = $environment.files.gatewayDatabase
        Gateway__SigningPublicKey       = $publicKey
        Gateway__Admin__InitialPassword = $secrets.adminPassword
        Gateway__PollIntervalSeconds    = '2'
    }
    Add-E2ePidRecord $Root $gatewayRecord
    Wait-E2ePort -Port $GatewayPort -Record $gatewayRecord

    # ---- 7. 初始化网关（管理 API）----

    [void](Use-E2eEnvironment -Root $Root)
    Write-Step '初始化网关：登录后台'
    [void](Connect-E2eAdmin)

    Write-Step '初始化网关：绑定服务端"本地测试"'
    $response = Set-E2eServerBinding -Name '本地测试' -Address $gameServerUrl.TrimEnd('/') -Token $secrets.serverToken
    Assert-E2eStatus $response 200 '绑定服务端'

    Write-Step '初始化网关：添加游戏版本 1.0.0'
    Assert-E2eStatus (Add-E2eContentVersion -Version '1.0.0') 201 '添加游戏版本 1.0.0'

    Write-Step '初始化网关：添加启动器版本 1.0.0'
    Assert-E2eStatus (Add-E2eLauncherVersion -Version '1.0.0') 201 '添加启动器版本 1.0.0'

    Write-Step '初始化网关：公告与活动'
    [void](Add-E2eNotice -Title '本地测试服开放' -Body "欢迎来到本地测试服。`n这是 e2e 环境脚本添加的公告。")
    $now = [DateTime]::UtcNow
    [void](Add-E2eEvent -Name '本地测试活动' -Summary '进行中，开启轮播' -StartsAt $now.AddDays(-1) -EndsAt $now.AddDays(30) -Carousel $true)

    # ---- 8. 游戏目录：装好 content 1.0.0 与启动器 1.0.0 ----

    Write-Step '准备游戏目录'
    New-Item -ItemType Directory -Path $game -Force | Out-Null
    Copy-Item -Path (Join-Path $v1 '*') -Destination $game -Recurse
    Copy-Item -LiteralPath $tools.bootstrappers['1.0.0'] -Destination (Join-Path $game 'DfoLauncher.exe')
    $appDirectory = Join-Path $game 'launcher\app-1.0.0'
    New-Item -ItemType Directory -Path $appDirectory -Force | Out-Null
    Copy-Item -Path (Join-Path $launcherBuilds[0].source '*') -Destination $appDirectory -Recurse
    Write-E2eText -Path $environment.files.currentPointer -Text "{`n  `"current`": `"1.0.0`",`n  `"previous`": null,`n  `"confirmed`": true,`n  `"attempts`": 0`n}`n"
    New-Item -ItemType Directory -Path (Split-Path -Parent $environment.files.installed) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $manifests 'content-1.0.0.json') -Destination $environment.files.installed
    Set-E2eLauncherBaseUrl -Url $gatewayUrl

    # ---- 9. 自检并写出 env.json ----

    Write-Step '自检：网关 status 为 ready，content 与 launcher 为 1.0.0'
    $status = Wait-E2eGatewayStatus -Status 'ready' -TimeoutSeconds 30
    $content = Get-E2eGatewayContent
    $launcher = Get-E2eGatewayLauncher
    if ($content.Version -ne '1.0.0' -or $launcher.Version -ne '1.0.0') {
        throw "网关有效版本不对：content=$($content.Version)，launcher=$($launcher.Version)"
    }
    $mismatches = Compare-E2eGameFiles -Version '1.0.0'
    if ($mismatches.Count -gt 0) { throw ("游戏目录与 content 1.0.0 不一致：" + ($mismatches | ConvertTo-Json -Compress)) }

    $environment.ready = $true
    $environment['startedAt'] = [DateTime]::UtcNow.ToString('o')
    $environment['startSeconds'] = [Math]::Round($clock.Elapsed.TotalSeconds, 1)
    Write-E2eJson -Path $envPath -Value $environment
    $failed = $false

    Write-Host ''
    Write-Host '本地环境已就绪：'
    Write-Host ("  网关        {0}（status={1}，server.launch={2}）" -f $gatewayUrl, $status.status, $status.server.launch)
    Write-Host ("  运营后台    {0}admin/（密码见 {1}）" -f $gatewayUrl, $secretsPath)
    Write-Host ("  mock CDN    {0}" -f $cdnUrl)
    Write-Host ("  mock 服务端 {0}" -f $gameServerUrl)
    Write-Host ("  游戏目录    {0}（入口 DfoLauncher.exe）" -f $game)
    Write-Host ("  env.json    {0}" -f $envPath)
    Write-Host ("  用时 {0:N1} 秒" -f $clock.Elapsed.TotalSeconds)
}
catch {
    Write-Host ''
    Write-Host ("启动失败：{0}" -f $_.Exception.Message) -ForegroundColor Red
    if ($_.InvocationInfo) { Write-Host $_.InvocationInfo.PositionMessage }
}
finally {
    if ($failed) {
        Write-Host '正在停止已启动的进程……'
        & (Join-Path $PSScriptRoot 'Stop-LocalEnvironment.ps1') -Root $Root | Out-Host
    }
}

if ($failed) { exit 1 }
exit 0
