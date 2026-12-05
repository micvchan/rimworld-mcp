# Compose the GitHub Release body from the two changelogs.
#
#   .\make-release-notes.ps1 -Tag v0.3.0
#   .\make-release-notes.ps1 -Tag v0.3.0 -OutFile notes.md
#
# The release page is the first thing anyone sees on a download, and it used to
# be empty. This reads the section for one version out of CHANGELOG.md and
# CHANGELOG.zh-CN.md, so the notes say what actually changed, in both languages,
# and there is still exactly one place to edit.

param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$OutFile = 'release-notes.md',
    # Override when the attached zip is not named after the tag (v0.1.0 shipped
    # as rimworld-mcp-0.1.0-win-x64.zip, without the leading v).
    [string]$AssetName,
    [string]$Root = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'

$version = $Tag -replace '^v', ''

function Get-VersionSection([string]$Path, [string]$Version) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $text = (Get-Content -LiteralPath $Path -Raw) -replace "`r`n", "`n"
    # From "## [1.2.3] — date" up to the next version heading or the link block.
    $pattern = '(?m)^## \[' + [regex]::Escape($Version) + '\][^\n]*\n(?<body>.*?)' +
               '(?=^## \[|^\[Unreleased\]:|\z)'
    $m = [regex]::Match($text, $pattern, [System.Text.RegularExpressions.RegexOptions]::Singleline)
    if (-not $m.Success) { return $null }
    return $m.Groups['body'].Value.Trim()
}

$en = Get-VersionSection (Join-Path $Root 'CHANGELOG.md')        $version
$zh = Get-VersionSection (Join-Path $Root 'CHANGELOG.zh-CN.md')  $version

if (-not $en) { Write-Warning "CHANGELOG.md 里没有 $version 的小节" }
if (-not $zh) { Write-Warning "CHANGELOG.zh-CN.md 里没有 $version 的小节" }

$asset = if ($AssetName) { $AssetName } else { "rimworld-mcp-$Tag-win-x64.zip" }
$compare = "https://github.com/micvchan/rimworld-mcp/compare/v0.1.0...$Tag"

$sb = [System.Collections.Generic.List[string]]::new()
$sb.Add('<!-- 由 make-release-notes.ps1 生成，内容来自 CHANGELOG.md 与 CHANGELOG.zh-CN.md；请改那两个文件，别改这里 -->')
$sb.Add('')
$sb.Add('**English**')
$sb.Add('')
if ($en) { $sb.Add($en) } else { $sb.Add("_No changelog entry for ``$version`` yet — see [CHANGELOG.md](https://github.com/micvchan/rimworld-mcp/blob/master/CHANGELOG.md)._") }
$sb.Add('')
$sb.Add('**中文**')
$sb.Add('')
if ($zh) { $sb.Add($zh) } else { $sb.Add("_``$version`` 还没有中文条目——见 [CHANGELOG.zh-CN.md](https://github.com/micvchan/rimworld-mcp/blob/master/CHANGELOG.zh-CN.md)。_") }
$sb.Add('')
$sb.Add('---')
$sb.Add('')
$sb.Add("``$asset`` — three stdio MCP servers plus the stdio→HTTP bridge, Windows x64, needs the .NET 10 runtime; ``rimworld-mcp-$Tag-win-x64-selfcontained.zip`` is the same build with the runtime inside. Unzip anywhere and give each MCP client one entry per ``*Server.exe``.")
$sb.Add('')
$sb.Add("``$asset`` — 三个 stdio MCP server 加一个 stdio→HTTP 桥接器，Windows x64，需要 .NET 10 运行时；``rimworld-mcp-$Tag-win-x64-selfcontained.zip`` 是同一份构建、运行时装在包里。解压到任意目录，为每个 ``*Server.exe`` 各配一条 MCP 客户端条目。")
$sb.Add('')
$sb.Add("**Full changelog / 完整更新记录:** [English](https://github.com/micvchan/rimworld-mcp/blob/master/CHANGELOG.md) · [中文](https://github.com/micvchan/rimworld-mcp/blob/master/CHANGELOG.zh-CN.md) · [compare]($compare)")

# An absolute -OutFile must not be joined onto the repo root — Join-Path turns
# "E:\repo" + "C:\temp\x.md" into a path under the repo instead.
$path = if ([System.IO.Path]::IsPathRooted($OutFile)) { $OutFile } else { Join-Path $Root $OutFile }
Set-Content -LiteralPath $path -Value ($sb -join "`n") -Encoding UTF8
"已生成 $OutFile（$version，英文 $($en ? '有' : '缺')，中文 $($zh ? '有' : '缺')）"
