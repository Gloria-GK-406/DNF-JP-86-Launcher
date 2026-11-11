# 游戏内容发布工具的 Windows 启动脚本（由同目录的 启动发布工具.cmd 调用）。
# 资源管理器双击启动时，PATH 可能拿不到 node：例如 nvm-windows 把 %NVM_SYMLINK% 写进了
# 不会展开变量的用户 PATH（REG_SZ）。所以这里先找 PATH，再展开注册表里的 PATH 逐项找，最后查常见安装位置。

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Find-Node {
    $command = Get-Command node.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $raw = @()
    foreach ($key in 'HKCU:\Environment', 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment') {
        $item = Get-Item -LiteralPath $key -ErrorAction SilentlyContinue
        if ($item) { $raw += $item.GetValue('Path', '', 'DoNotExpandEnvironmentNames') -split ';' }
    }
    # 注册表里的 %NVM_SYMLINK% 等变量要用注册表里的值展开，当前进程里可能没有。
    foreach ($name in 'NVM_SYMLINK', 'NVM_HOME') {
        if (-not [Environment]::GetEnvironmentVariable($name)) {
            $value = [Environment]::GetEnvironmentVariable($name, 'User')
            if (-not $value) { $value = [Environment]::GetEnvironmentVariable($name, 'Machine') }
            if ($value) { [Environment]::SetEnvironmentVariable($name, $value) }
        }
    }
    $candidates = @($raw | Where-Object { $_ } | ForEach-Object { [Environment]::ExpandEnvironmentVariables($_) })
    $candidates += @(
        [Environment]::GetEnvironmentVariable('NVM_SYMLINK'),
        'C:\nvm4w\nodejs',
        (Join-Path $env:ProgramFiles 'nodejs'),
        (Join-Path $env:LOCALAPPDATA 'Programs\nodejs'),
        (Join-Path $env:LOCALAPPDATA 'Volta\bin'),
        (Join-Path $env:USERPROFILE 'scoop\shims')
    )
    foreach ($dir in $candidates) {
        if (-not $dir) { continue }
        $exe = Join-Path $dir 'node.exe'
        if (Test-Path -LiteralPath $exe) { return $exe }
    }
    return $null
}

# 出错时在这里暂停让人看清提示，然后以 0 退出，免得 cmd 入口再暂停一次。
# 脚本本身起不来（如被组策略拦下）时，cmd 入口按非 0 退出码暂停。
function Pause-AndExit([int] $code) {
    Write-Host ''
    Read-Host '按回车键关闭窗口' | Out-Null
    exit 0
}

$node = Find-Node
if (-not $node) {
    Write-Host '没有找到 Node.js。请安装 Node.js 22.15 或更高版本：https://nodejs.org/' -ForegroundColor Red
    Pause-AndExit 1
}

$version = (& $node -p 'process.versions.node').Trim()
$parts = $version.Split('.') | ForEach-Object { [int] $_ }
if ($parts[0] -lt 22 -or ($parts[0] -eq 22 -and $parts[1] -lt 15)) {
    Write-Host "Node.js 版本过低（$node，$version），需要 22.15 或更高版本。" -ForegroundColor Red
    Pause-AndExit 1
}

Write-Host "使用 Node.js $version（$node）"
& $node server.js @args
if ($LASTEXITCODE -ne 0) { Pause-AndExit $LASTEXITCODE }
