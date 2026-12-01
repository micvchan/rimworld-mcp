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

    $triagePath0 = Join-Path $OutDir 'TRIAGE.md'
    if (-not (Test-Path $triagePath0)) {
        @(
            '# Issue 分诊台账'
            ''
            '规则见 https://github.com/micvchan/rimworld-mcp/wiki/Issue-Triage-zh'
            ''
            '状态：`待分诊` → `已定位` → `已修待验证` → `已修` / `不修`'
            ''
            '| # | 类型 | 阻塞或影响 | 我们的方案 | 状态 | 回复 |'
            '| --- | --- | --- | --- | --- | --- |'
        ) | Set-Content -LiteralPath $triagePath0 -Encoding UTF8
    }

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

# ---------- triage ledger ----------
# Created once, appended to afterwards. Never rewritten: the columns that matter
# (type / what it blocks / our answer / state) are filled in by hand, and an
# overwrite would silently erase the decisions.

$triagePath = Join-Path $OutDir 'TRIAGE.md'
$open = $issues | Where-Object { $_.state -eq 'OPEN' } | Sort-Object number

if (-not (Test-Path $triagePath)) {
    $t = New-Object System.Text.StringBuilder
    [void]$t.AppendLine('# Issue 分诊台账')
    [void]$t.AppendLine('')
    [void]$t.AppendLine("规则见 https://github.com/micvchan/rimworld-mcp/wiki/Issue-Triage-zh")
    [void]$t.AppendLine('')
    [void]$t.AppendLine('状态：`待分诊` → `已定位` → `已修待验证` → `已修` / `不修`')
    [void]$t.AppendLine('')
    [void]$t.AppendLine('| # | 类型 | 阻塞或影响 | 我们的方案 | 状态 | 回复 |')
    [void]$t.AppendLine('| --- | --- | --- | --- | --- | --- |')
    foreach ($i in $open) {
        [void]$t.AppendLine("| #$($i.number) | | $($i.title) | | 待分诊 | - |")
    }
    Set-Content -LiteralPath $triagePath -Value $t.ToString() -Encoding UTF8
    "已创建分诊台账：$triagePath（$($open.Count) 条）"
} else {
    $lines = Get-Content -LiteralPath $triagePath
    $known = New-Object System.Collections.Generic.HashSet[int]
    foreach ($l in $lines) {
        $m = [regex]::Match($l, '^\|\s*#(\d+)\s*\|')
        if ($m.Success) { [void]$known.Add([int]$m.Groups[1].Value) }
    }
    $new = $open | Where-Object { -not $known.Contains($_.number) }
    if ($new) {
        # insert after the last table row so the markdown table stays contiguous
        $lastRow = -1
        for ($k = 0; $k -lt $lines.Count; $k++) { if ($lines[$k] -match '^\|') { $lastRow = $k } }
        if ($lastRow -lt 0) { $lastRow = $lines.Count - 1 }
        $insert = @($new | ForEach-Object { "| #$($_.number) | | $($_.title) | | 待分诊 | - |" })
        $out = @()
        if ($lastRow -ge 0) {
            $out += $lines[0..$lastRow]
            $out += $insert
            if ($lastRow + 1 -lt $lines.Count) { $out += $lines[($lastRow + 1)..($lines.Count - 1)] }
        } else {
            $out = $lines + $insert
        }
        Set-Content -LiteralPath $triagePath -Value ($out -join "`n") -Encoding UTF8
        "台账追加 $($new.Count) 条：$((($new | ForEach-Object { "#$($_.number)" }) -join ', '))"
    } else {
        '台账无新增条目'
    }
}

"同步 $($issues.Count) 条 issue → $OutDir"
$issues | Sort-Object number | ForEach-Object {
    $nC = if ($_.comments) { $_.comments.Count } else { 0 }
    "  #$($_.number) [$($_.state)] $($_.title)  (评论 $nC)"
}
