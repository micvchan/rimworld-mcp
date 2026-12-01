# Pull GitHub issues into the local workspace, and reply from here.
#
# The maintainer's workflow is: work locally, edit the code here, push from here,
# answer the issue from here. This script is the "from here" part.
#
#   .\sync-issues.ps1                    # pull all open issues + comments
#   .\sync-issues.ps1 -All               # include closed ones
#   .\sync-issues.ps1 -Reply 12 -Body "..." -AiDrafted
#   .\sync-issues.ps1 -Reply 12 -BodyFile .\reply.md
#   .\sync-issues.ps1 -Close 12 -AiDrafted
#
# Output goes under <RIMWORLD_ROOT>\_State\issues\ , outside the repository:
# issue bodies are other people's words, not project source, and must not be
# committed.

param(
    [switch]$All,
    [string]$OutDir,

    [int]$Reply = 0,
    [string]$Body,
    [string]$BodyFile,
    [int]$Close = 0,
    [switch]$AiDrafted,

    [string]$Repo = 'micvchan/rimworld-mcp'
)

$ErrorActionPreference = 'Stop'

$gh = 'C:\Program Files\GitHub CLI\gh.exe'
if (-not (Test-Path $gh)) {
    $cmd = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $cmd) { throw '找不到 gh.exe。安装 GitHub CLI 或把路径填进 $gh。' }
    $gh = $cmd.Source
}

# ---------- reply / close mode ----------

if ($Reply -gt 0 -or $Close -gt 0) {
    $n = if ($Reply -gt 0) { $Reply } else { $Close }

    if ($Reply -gt 0) {
        $text = $Body
        if (-not $text -and $BodyFile) {
            if (-not (Test-Path $BodyFile)) { throw "找不到正文文件：$BodyFile" }
            $text = Get-Content $BodyFile -Raw -Encoding UTF8
        }
        if (-not $text) { throw '回复要有内容：-Body "..." 或 -BodyFile path' }

        if ($AiDrafted) {
            $text = "> AI 助手起草，维护者已确认。`n`n" + $text.Trim()
        }

        $tmp = [IO.Path]::GetTempFileName()
        try {
            Set-Content -LiteralPath $tmp -Value $text -Encoding UTF8 -NoNewline
            & $gh issue comment $n --repo $Repo --body-file $tmp
            if ($LASTEXITCODE -ne 0) { throw "回复 #$n 失败" }
            "已回复 #$n"
        } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    }

    if ($Close -gt 0) {
        $args = @('issue', 'close', "$Close", '--repo', $Repo)
        if ($Body -or $BodyFile) {
            $text = $Body
            if (-not $text -and $BodyFile) { $text = Get-Content $BodyFile -Raw -Encoding UTF8 }
            if ($AiDrafted) { $text = "> AI 助手起草，维护者已确认。`n`n" + $text.Trim() }
            $tmp = [IO.Path]::GetTempFileName()
            Set-Content -LiteralPath $tmp -Value $text -Encoding UTF8 -NoNewline
            $args += @('--comment-file', $tmp)
        }
        & $gh @args
        "已关闭 #$Close"
    }
    return
}

# ---------- sync mode ----------

if (-not $OutDir) {
    $root = if ($env:RIMWORLD_ROOT) { $env:RIMWORLD_ROOT } else { 'E:\RimWorld' }
    $OutDir = Join-Path $root '_State\issues'
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$state = if ($All) { 'all' } else { 'open' }
$json = & $gh issue list --repo $Repo --state $state --limit 200 `
    --json number,title,state,author,createdAt,updatedAt,labels,body,comments,url
if ($LASTEXITCODE -ne 0) { throw '拉取 issue 失败（检查 gh auth status）' }

$issues = $json | ConvertFrom-Json
if (-not $issues) {
    $empty = "无 issue（state=$state）。仓库当前没有待处理条目。`n"
    Set-Content -LiteralPath (Join-Path $OutDir 'INDEX.md') -Value $empty -Encoding UTF8
    "无 issue。输出目录：$OutDir"
    return
}

$idx = New-Object System.Text.StringBuilder
[void]$idx.AppendLine("# Issue 同步（state=$state）")
[void]$idx.AppendLine('')
[void]$idx.AppendLine("生成时间：$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')　仓库：$Repo")
[void]$idx.AppendLine('')
[void]$idx.AppendLine('| # | 状态 | 标题 | 作者 | 最后更新 | 评论 |')
[void]$idx.AppendLine('| --- | --- | --- | --- | --- | --- |')

foreach ($i in ($issues | Sort-Object number)) {
    $labels = if ($i.labels) { ($i.labels | ForEach-Object { $_.name }) -join ', ' } else { '' }
    $nComments = if ($i.comments) { $i.comments.Count } else { 0 }
    [void]$idx.AppendLine("| #$($i.number) | $($i.state) | $($i.title) | $($i.author.login) | $($i.updatedAt.Substring(0,10)) | $nComments |")

    $md = New-Object System.Text.StringBuilder
    [void]$md.AppendLine("# #$($i.number) — $($i.title)")
    [void]$md.AppendLine('')
    [void]$md.AppendLine("- 状态：$($i.state)")
    [void]$md.AppendLine("- 作者：@$($i.author.login)")
    [void]$md.AppendLine("- 创建：$($i.createdAt)")
    [void]$md.AppendLine("- 更新：$($i.updatedAt)")
    [void]$md.AppendLine("- 标签：$(if ($labels) { $labels } else { '（无）' })")
    [void]$md.AppendLine("- 链接：$($i.url)")
    [void]$md.AppendLine('')
    [void]$md.AppendLine('## 正文')
    [void]$md.AppendLine('')
    [void]$md.AppendLine($i.body)
    if ($i.comments) {
        [void]$md.AppendLine('')
        [void]$md.AppendLine("## 评论（$($i.comments.Count)）")
        foreach ($c in ($i.comments | Sort-Object createdAt)) {
            [void]$md.AppendLine('')
            [void]$md.AppendLine("### @$($c.author.login) — $($c.createdAt)")
            [void]$md.AppendLine('')
            [void]$md.AppendLine($c.body)
        }
    }
    Set-Content -LiteralPath (Join-Path $OutDir "issue-$($i.number).md") -Value $md.ToString() -Encoding UTF8
}

Set-Content -LiteralPath (Join-Path $OutDir 'INDEX.md') -Value $idx.ToString() -Encoding UTF8

"同步 $($issues.Count) 条 issue → $OutDir"
$issues | Sort-Object number | ForEach-Object {
    $nC = if ($_.comments) { $_.comments.Count } else { 0 }
    "  #$($_.number) [$($_.state)] $($_.title)  (评论 $nC)"
}
