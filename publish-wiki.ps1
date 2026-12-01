# Publish the docs/ pages into the GitHub Wiki.
#
# Prerequisite, once only: open https://github.com/micvchan/rimworld-mcp/wiki
# while signed in and create the first page (title "Home", any body).
# GitHub does not create the wiki git repository until a page exists, so there
# is no way to do this from the command line.
#
# After that, run this script to sync docs/*.md into the wiki.

param(
    [string]$Root = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'

$wiki = Join-Path $env:TEMP 'rw-wiki'
if (Test-Path $wiki) { Remove-Item $wiki -Recurse -Force }

git clone https://github.com/micvchan/rimworld-mcp.wiki.git $wiki 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Error "wiki 仓库还不存在。先在浏览器登录 GitHub，打开 https://github.com/micvchan/rimworld-mcp/wiki 创建第一页，再回来跑这个脚本。"
    exit 1
}

# docs/ file -> wiki page name
$map = [ordered]@{
    'index.md'                  = 'Home.md'
    'index-zh.md'               = 'Home-zh.md'
    'getting-started.md'        = 'Getting-Started.md'
    'getting-started-zh.md'     = 'Getting-Started-zh.md'
    'troubleshooting.md'        = 'Troubleshooting.md'
    'troubleshooting-zh.md'     = 'Troubleshooting-zh.md'
    'cookbook.md'               = 'Cookbook.md'
    'cookbook-zh.md'            = 'Cookbook-zh.md'
    'compatibility-layer.md'    = 'Compatibility-Layer.md'
    'compatibility-layer-zh.md' = 'Compatibility-Layer-zh.md'
    'compat-mods.md'            = 'Compatible-Mods.md'
    'compat-mods-zh.md'         = 'Compatible-Mods-zh.md'
    'external-tools.md'         = 'External-Tools.md'
    'external-tools-zh.md'      = 'External-Tools-zh.md'
    'rimworlddataserver.md'     = 'RimworldDataServer.md'
    'rimworlddataserver-zh.md'  = 'RimworldDataServer-zh.md'
    'security.md'               = 'Security.md'
    'security-zh.md'            = 'Security-zh.md'
    'ai-collaboration.md'       = 'AI-Collaboration.md'
    'ai-collaboration-zh.md'    = 'AI-Collaboration-zh.md'
    'issue-triage.md'           = 'Issue-Triage.md'
    'issue-triage-zh.md'        = 'Issue-Triage-zh.md'
    'faq.md'                    = 'FAQ.md'
    'faq-zh.md'                 = 'FAQ-zh.md'
}

$written = 0
foreach ($src in $map.Keys) {
    $path = Join-Path $Root "docs/$src"
    if (-not (Test-Path $path)) { continue }

    $lines = Get-Content $path
    # Drop Jekyll front matter
    if ($lines.Count -gt 0 -and $lines[0].Trim() -eq '---') {
        $end = 1
        while ($end -lt $lines.Count -and $lines[$end].Trim() -ne '---') { $end++ }
        if ($end -lt $lines.Count) { $lines = $lines[($end + 1)..($lines.Count - 1)] }
    }

    $text = ($lines -join "`n")
    # Relative .md links become wiki links: [x](cookbook.md) -> [x](Cookbook)
    foreach ($k in $map.Keys) {
        $target = [IO.Path]::GetFileNameWithoutExtension($map[$k])
        $text = $text -replace ('\]\(' + [regex]::Escape($k) + '\)'), ("](" + $target + ")")
    }

    Set-Content -LiteralPath (Join-Path $wiki $map[$src]) -Value $text -Encoding UTF8
    $written++
}

Push-Location $wiki
try {
    # A fresh clone into %TEMP% does not inherit any identity; set it locally
    # so the script works on a machine where git has never been configured.
    git config user.name  "micvchan"
    git config user.email "micvchan@users.noreply.github.com"
    git add -A
    if (git status --porcelain) {
        git commit -m "docs: sync wiki pages from docs/" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "commit 失败" }
        git push
        if ($LASTEXITCODE -ne 0) { throw "推送失败" }
        "已同步 $written 个页面到 wiki"
    } else {
        "wiki 已是最新，无需更新"
    }
} finally {
    Pop-Location
}
