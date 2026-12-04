#Requires -Version 5.1
<#
.SYNOPSIS
    用 HTTP 方式跑三个 MCP 服务，给只认 URL、不肯拉子进程的客户端用（豆包「自定義聯接器」等）。

.DESCRIPTION
    三个服务本身默认是 stdio —— 由 MCP 客户端自己拉进程、走标准输入输出。
    有些客户端只让你填一个 URL，那就用这个脚本把同一份 exe 以 `--http <端口>` 拉起来：

        rimworld-build     http://127.0.0.1:8811/mcp
        rimworld-loadout   http://127.0.0.1:8812/mcp
        rimworld-log       http://127.0.0.1:8813/mcp

    端点只绑 127.0.0.1，没有鉴权 —— 千万别改成对外监听：这些工具能编译、能往 Mods 里装 DLL、
    能改 ModsConfig.xml，暴露到局域网等于把这些权限交给同网段任何人。
    HTTP 模式下每个连接是独立的，温度计式的「上一轮结果」不会跨客户端串（stdio 单进程也一样）。

.PARAMETER Action
    start（默认）/ stop / status / restart。

.PARAMETER Service
    只起某一个服务时用，取值 build / loadout / log；默认三个都起。

.PARAMETER Root
    RIMWORLD_ROOT，默认取环境变量，再退到 E:\RimWorld。

.EXAMPLE
    pwsh -File serve-http.ps1
    pwsh -File serve-http.ps1 -Action status
    pwsh -File serve-http.ps1 -Service log -Action restart
#>
param(
    [ValidateSet('start', 'stop', 'status', 'restart')]
    [string]$Action = 'start',
    [ValidateSet('build', 'loadout', 'log', '')]
    [string]$Service = '',
    [string]$Root = '',
    # RimArcho 的位置（只有它走桥接，argos 里写死会不好搬家）
    [string]$ArchoDir = 'E:\RimWorldDev\Tools\RimArcho'
)

$ErrorActionPreference = 'Stop'

$repo = $PSScriptRoot
$stateDir = Join-Path $env:LOCALAPPDATA 'rimworld-mcp\http'
New-Item -ItemType Directory -Force -Path $stateDir | Out-Null

if (-not $Root) { $Root = if ($env:RIMWORLD_ROOT) { $env:RIMWORLD_ROOT } else { 'E:\RimWorld' } }

$services = [ordered]@{
    build   = @{ Port = 8811; Project = 'RimworldBuildMCP';  Exe = 'RimworldBuildServer.exe' }
    loadout = @{ Port = 8812; Project = 'RimworldLoadoutMCP'; Exe = 'RimworldLoadoutServer.exe' }
    log     = @{ Port = 8813; Project = 'RimworldLogMCP';     Exe = 'RimworldLogServer.exe' }
    # RimArcho 只有 stdio（archo mcp），用通用桥把它摆到 HTTP 上；桥接层原样镜像它的 30 个核心工具
    archo   = @{
        Port    = 8814
        Project = 'RimworldStdioBridge'
        Exe     = 'RimworldStdioBridge.exe'
        Extra   = @('--name', 'rimarcho', '--', (Join-Path $ArchoDir 'archo.exe'), 'mcp')
    }
}
if ($Service) { $services = [ordered]@{ $Service = $services[$Service] } }

function Resolve-Exe([string]$project, [string]$exe) {
    # 只在「自包含 dist」和「源码构建」之间挑最新的那份：dist 不依赖 .NET 运行时，
    # 但源码改过之后 bin 里的才是带新功能的，别无脑优先 dist（会跑到旧 exe 上）。
    $candidates = @((Join-Path $repo "src\$project\bin\Release\net10.0\$exe"))
    $dist = Join-Path $repo 'dist'
    if (Test-Path $dist) {
        $candidates += Get-ChildItem $dist -Recurse -Filter $exe -File -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty FullName
    }
    $best = $candidates | Where-Object { Test-Path $_ } |
        ForEach-Object { Get-Item $_ } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($best) { return $best.FullName }
    return $candidates[0]
}

function Test-Health([int]$port) {
    try {
        $r = Invoke-WebRequest "http://127.0.0.1:$port/health" -TimeoutSec 3 -UseBasicParsing
        return $r.Content
    } catch { return $null }
}

function Get-PidFile([string]$name) { Join-Path $stateDir "$name.pid" }

switch ($Action) {
    'stop' {
        foreach ($name in $services.Keys) {
            $pf = Get-PidFile $name
            if (Test-Path $pf) {
                $procId = [int](Get-Content $pf -Raw).Trim()
                $p = Get-Process -Id $procId -ErrorAction SilentlyContinue
                if ($p) { Stop-Process -Id $procId -Force; "已停止 $name (pid $procId)" }
                Remove-Item $pf -Force -ErrorAction SilentlyContinue
            } else {
                "$name 没有 pid 文件，跳过"
            }
        }
    }
    'status' {
        foreach ($name in $services.Keys) {
            $port = $services[$name].Port
            $h = Test-Health $port
            if ($h) { "[up]   $name  :$port  $h  → http://127.0.0.1:$port/mcp" }
            else { "[down] $name  :$port" }
        }
    }
    default {
        if ($Action -eq 'restart') {
            & $PSCommandPath -Action stop -Root $Root -Service $Service
            Start-Sleep -Seconds 1
        }

        $env:RIMWORLD_ROOT = $Root
        # 源码构建的 exe 是 framework-dependent，net10.0 的 ASP.NET 运行时只在 SDK 目录里
        if (-not $env:DOTNET_ROOT -and (Test-Path 'C:\Users\MicV\.dotnet-sdk10\dotnet.exe')) {
            $env:DOTNET_ROOT = 'C:\Users\MicV\.dotnet-sdk10'
        }

        foreach ($name in $services.Keys) {
            $svc = $services[$name]
            $port = $svc.Port
            $existing = Test-Health $port
            if ($existing) { "跳过 $name：:$port 已经有服务在跑（$existing）"; continue }

            $exe = Resolve-Exe $svc.Project $svc.Exe
            if (-not (Test-Path $exe)) { "找不到 $exe —— 先 dotnet build -c Release src\$($svc.Project)" ; continue }
            # 桥接类服务下游还有自己的 exe；下游不存在就别起，否则起一个连不上的空壳
            if ($svc.ContainsKey('Extra')) {
                $down = $svc.Extra[($svc.Extra.IndexOf('--') + 1)]
                if (-not (Test-Path $down)) { "跳过 $name：找不到下游 $down" ; continue }
                $svcArgs = @('--http', $port) + $svc.Extra
            } else {
                $svcArgs = @('--http', $port)
            }

            $p = Start-Process -FilePath $exe -ArgumentList $svcArgs `
                -WorkingDirectory (Split-Path $exe) `
                -RedirectStandardOutput (Join-Path $stateDir "$name.out.log") `
                -RedirectStandardError (Join-Path $stateDir "$name.err.log") `
                -WindowStyle Hidden -PassThru
            Set-Content (Get-PidFile $name) $p.Id
            "已启动 $name (pid $($p.Id)) → http://127.0.0.1:$port/mcp"
        }

        # 等端口真的应答，别让客户端先连上再吃 connection refused
        foreach ($name in $services.Keys) {
            $port = $services[$name].Port
            $ok = $null
            for ($i = 0; $i -lt 30 -and -not $ok; $i++) {
                Start-Sleep -Milliseconds 300
                $ok = Test-Health $port
            }
            if ($ok) { "  ✓ $name 就绪：$ok" }
            else { "  ✗ $name 未就绪，看日志 $(Join-Path $stateDir "$name.err.log")" }
        }

        ""
        "客户端填：(传输型别 HTTP)"
        foreach ($name in $services.Keys) { "  $name  →  http://127.0.0.1:$($services[$name].Port)/mcp" }
    }
}
