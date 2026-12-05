#Requires -Version 7.0
<#
.SYNOPSIS
    打「解压即用」的单文件 exe：三个服务和 stdio→HTTP 桥接器，各自一个（自包含，目标机不用装 .NET）。

.DESCRIPTION
    dotnet publish + PublishSingleFile + SelfContained。每个程序各自一个 exe，
    输出到 dist/，附 SHA256SUMS.txt 和一个 zip。默认 win-x64。

    带 native 库自解压（IncludeNativeLibrariesForSelfExtract）：单文件里既要有托管代码，
    也要有 SQLite 之类的原生件，不加这个 exe 跑起来会找不到库。

.PARAMETER Runtime
    win-x64 / win-arm64 / linux-x64。跨平台发布需要对应 SDK 支持，默认 win-x64。

.PARAMETER Only
    只打某一个服务，名字取自下面的 $projects（如 -Only loadout）。

.EXAMPLE
    pwsh -File publish.ps1
    pwsh -File publish.ps1 -Only loadout -NoZip
#>
param(
    [string]$Runtime = 'win-x64',
    [string]$OutDir,
    [string]$Label = (Get-Date -Format 'yyyyMMdd'),
    [switch]$NoZip,
    [string[]]$Only
)

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $repo 'dist' }

# 构建 net10.0 要先指到 SDK 10；机器上没设 DOTNET_ROOT 时按已知位置兜底
$dotnet = 'dotnet'
if (-not $env:DOTNET_ROOT -and (Test-Path 'C:\Users\MicV\.dotnet-sdk10\dotnet.exe')) {
    $env:DOTNET_ROOT = 'C:\Users\MicV\.dotnet-sdk10'
}
if (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe')) {
    $dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
}

$projects = @(
    @{ Key = 'loadout'; Name = 'RimworldLoadoutServer'; Path = 'src/RimworldLoadoutMCP/RimworldLoadoutServer.csproj'; Role = '模组/排序/存档' }
    @{ Key = 'log';     Name = 'RimworldLogServer';     Path = 'src/RimworldLogMCP/RimworldLogServer.csproj';         Role = '日志' }
    @{ Key = 'build';   Name = 'RimworldBuildServer';   Path = 'src/RimworldBuildMCP/RimworldBuildMCP.csproj';       Role = '构建/扫描' }
    @{ Key = 'bridge';  Name = 'RimworldStdioBridge';   Path = 'src/RimworldStdioBridge/RimworldStdioBridge.csproj'; Role = 'stdio→HTTP 桥接' }
)
if ($Only) { $projects = $projects | Where-Object { $Only -contains $_.Key -or $Only -contains $_.Name } }
if (-not $projects) { throw "没有匹配的工程：-Only $($Only -join ',')" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stage = Join-Path $OutDir "tools-$Label-$Runtime"
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$built = @()
foreach ($p in $projects) {
    $csproj = Join-Path $repo $p.Path
    if (-not (Test-Path $csproj)) { throw "找不到工程：$csproj" }
    $pub = Join-Path $repo "artifacts/publish/$($p.Name)"
    if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }

    Write-Host "==> publish $($p.Name) ($Runtime, self-contained single file)"
    $t0 = Get-Date
    & $dotnet publish $csproj -c Release -r $Runtime --self-contained true -o $pub `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw "publish 失败：$($p.Name)" }

    $exe = Get-ChildItem $pub -Filter "$($p.Name).exe" -ErrorAction SilentlyContinue |
           Select-Object -First 1
    if (-not $exe) { $exe = Get-ChildItem $pub -Filter $p.Name | Select-Object -First 1 }
    if (-not $exe) { throw "publish 输出里没有 $($p.Name)：$(Get-ChildItem $pub | Select-Object -First 5 | ForEach-Object Name)" }

    Copy-Item $exe.FullName (Join-Path $stage $exe.Name) -Force
    $mb = [math]::Round($exe.Length / 1MB, 1)
    $secs = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
    Write-Host "    $($exe.Name)  $mb MB  ${secs}s"
    $built += [pscustomobject]@{ Name = $exe.Name; MB = $mb; Seconds = $secs; Role = $p.Role }
}

# 校验值：发布说明里要引用，用户下完能核对
$sums = Join-Path $stage 'SHA256SUMS.txt'
Get-ChildItem $stage -Filter *.exe | Sort-Object Name |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } |
    Set-Content -LiteralPath $sums -Encoding utf8

$zip = $null
if (-not $NoZip) {
    $zip = Join-Path $OutDir "tools-$Label-$Runtime.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host "    zip: $zip  $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
}

$total = ($built | Measure-Object MB -Sum).Sum
Write-Host ''
Write-Host ("完成：{0} 个 exe，共 {1} MB，输出 {2}" -f $built.Count, [math]::Round($total, 1), $stage)
$built | Format-Table Name, MB, Seconds, Role -AutoSize | Out-String | Write-Host
