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
    'beginner-guide.md'         = 'Beginner-Guide.md'
    'beginner-guide-zh.md'      = 'Beginner-Guide-zh.md'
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
    'testing.md'                = 'Testing.md'
    'testing-zh.md'             = 'Testing-zh.md'
    'runtime-errata.md'         = 'Runtime-Errata.md'
    'runtime-errata-zh.md'      = 'Runtime-Errata-zh.md'
    'mod-safety.md'             = 'Mod-Safety.md'
    'mod-safety-zh.md'          = 'Mod-Safety-zh.md'
    'workshop-enrichment.md'    = 'Workshop-Enrichment.md'
    'workshop-enrichment-zh.md' = 'Workshop-Enrichment-zh.md'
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

# --- sidebar -------------------------------------------------------------
# GitHub renders _Sidebar.md down the left side of every wiki page. It is
# generated from $map rather than typed by hand, so a renamed page cannot
# leave a dead link behind; an unknown source file fails loudly instead.
function WikiPage([string]$src) {
    if (-not $map.Contains($src)) { throw "侧边栏引用了未映射的页面: $src" }
    return [IO.Path]::GetFileNameWithoutExtension($map[$src])
}

$en = @(
    @('getting-started.md',          'Getting started'),
    @('beginner-guide.md',           'Beginner guide'),
    @('troubleshooting.md',          'Troubleshooting'),
    @('cookbook.md',                 'Cookbook'),
    @('compatibility-layer.md',      'Compatibility layer'),
    @('compat-mods.md',              'Compatible mods'),
    @('external-tools.md',           'External tools'),
    @('rimworlddataserver.md',       'Pairing with RimworldDataServer'),
    @('testing.md',                  'Automated test loop'),
    @('runtime-errata.md',           'Runtime errata'),
    @('mod-safety.md',               'Mod safety'),
    @('workshop-enrichment.md',      'Workshop enrichment'),
    @('security.md',                 'Security model'),
    @('faq.md',                      'FAQ'),
    @('ai-collaboration.md',         'AI collaboration'),
    @('issue-triage.md',             'Issue triage')
)
$zh = @(
    @('getting-started-zh.md',       '安装与连接'),
    @('beginner-guide-zh.md',        '小白入门指南'),
    @('troubleshooting-zh.md',       '排障'),
    @('cookbook-zh.md',              '配方集'),
    @('compatibility-layer-zh.md',   '兼容层'),
    @('compat-mods-zh.md',           '兼容模组分类'),
    @('external-tools-zh.md',        '外部程序'),
    @('rimworlddataserver-zh.md',    '与 RimworldDataServer 搭配'),
    @('testing-zh.md',               '自动测试回路'),
    @('runtime-errata-zh.md',        '运行期错误台账'),
    @('mod-safety-zh.md',            '模组安全'),
    @('workshop-enrichment-zh.md',   '工坊元数据增强'),
    @('security-zh.md',              '安全模型'),
    @('faq-zh.md',                   '常见问答'),
    @('ai-collaboration-zh.md',      'AI 协同说明'),
    @('issue-triage-zh.md',          'Issue 处理规范')
)

$sb = [System.Collections.Generic.List[string]]::new()
$sb.Add('**RimWorld MCP Toolkit**')
$sb.Add('')
$sb.Add(('[Home](' + (WikiPage 'index.md') + ') · [中文首页](' + (WikiPage 'index-zh.md') + ')'))
$sb.Add('')
$sb.Add('[Repository](https://github.com/micvchan/rimworld-mcp) · [Issues](https://github.com/micvchan/rimworld-mcp/issues) · [Releases](https://github.com/micvchan/rimworld-mcp/releases)')
$sb.Add('')
$sb.Add('**English**')
foreach ($e in $en) { $sb.Add(('- [' + $e[1] + '](' + (WikiPage $e[0]) + ')')) }
$sb.Add('')
$sb.Add('**中文**')
foreach ($e in $zh) { $sb.Add(('- [' + $e[1] + '](' + (WikiPage $e[0]) + ')')) }
$sb.Add('')
$sb.Add('AI-assisted project. Every page exists in both languages; the `-zh` suffix is the Chinese one.')

Set-Content -LiteralPath (Join-Path $wiki '_Sidebar.md') -Value ($sb -join "`n") -Encoding UTF8
$written++

# --- footer --------------------------------------------------------------
# Shown under the body of every page. One line on purpose: it is read after
# the article, not instead of it.
$footer = @(
    'AI-assisted project · MIT · Maintainer [micvchan](https://github.com/micvchan)'
    ('— before filing an issue, read [Issue triage](' + (WikiPage 'issue-triage.md') + ') / [Issue 处理规范](' + (WikiPage 'issue-triage-zh.md') + ').')
    'Replies drafted by the assistant say so.'
) -join ' '

Set-Content -LiteralPath (Join-Path $wiki '_Footer.md') -Value $footer -Encoding UTF8
$written++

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
