# 把工作副本里的三个工程同步进仓库 src\ ，排除构建产物与本地缓存。
# 用法：.\sync.ps1            （默认源目录 E:\RimWorldDev\Tools）
#       .\sync.ps1 -ToolsRoot D:\path\to\Tools

param(
    [string]$ToolsRoot = "E:\RimWorldDev\Tools"
)

$repoRoot = $PSScriptRoot
$projects = @('RimworldLogMCP', 'RimworldLoadoutMCP', 'RimworldBuildMCP')

foreach ($p in $projects) {
    $src = Join-Path $ToolsRoot $p
    if (-not (Test-Path $src)) { Write-Warning "跳过 $p ：$src 不存在"; continue }

    $dst = Join-Path $repoRoot "src\$p"
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dst | Out-Null

    $files = Get-ChildItem $src -Recurse -File | Where-Object {
        $_.FullName -notmatch '\\(bin|obj)\\' -and
        $_.Extension -notin @('.dll', '.pdb', '.exe', '.gz', '.json.gz') -and
        $_.Name -ne 'README.md'
    }

    foreach ($f in $files) {
        $rel = $f.FullName.Substring($src.Length).TrimStart('\')
        $target = Join-Path $dst $rel
        $dir = Split-Path $target -Parent
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        Copy-Item $f.FullName $target
    }

    $n = (Get-ChildItem $dst -Recurse -File).Count
    Write-Host "$p -> src\$p ($n 个文件)"
}

Write-Host "完成。检查一下 git status 再提交。"
