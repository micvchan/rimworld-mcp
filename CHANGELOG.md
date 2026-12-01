# Changelog

All notable changes to this project. Dates are ISO. Versions follow [SemVer](https://semver.org/): the tool *names* and *argument names* are the public API, and breaking either one bumps the major.

## [Unreleased]

### Added — release notes that say what changed, in both languages

The v0.3.0 download page was an empty body with a zip on it. Anyone landing there had to open the changelog in another tab to find out whether the release was worth downloading.

- `CHANGELOG.zh-CN.md` — a Chinese changelog covering every version, keeping tool and argument names untranslated because they are the public API.
- `make-release-notes.ps1 -Tag v0.4.0` — pulls that version's section out of both changelogs and writes `release-notes.md`: English, then 中文, then what is inside the zip and where the full history lives. It warns instead of failing when one side has no entry, so a release cannot be blocked by a missing paragraph.
- `.github/workflows/release.yml` runs it before attaching the asset and passes `body_path`, so a tagged release arrives with notes already written. `-AssetName` exists because v0.1.0 shipped as `rimworld-mcp-0.1.0-win-x64.zip` without the leading `v`.
- Backfilled: v0.3.0 and v0.2.0 replaced their empty bodies with the generated notes; v0.1.0 kept its hand-written English body and gained a 中文 section after it.
- Verified end to end by dispatching the workflow against v0.3.0: the compose step logged `已生成 release-notes.md（0.3.0，英文 有，中文 有）` and the release page came back bilingual without anyone editing it. That test also caught `-OutFile` ignoring an absolute path, fixed here.

### Added — a wiki sidebar and footer, generated instead of typed

Twenty-four pages with only the Home table to navigate them is a reading problem on a phone.

- `publish-wiki.ps1` now also writes `_Sidebar.md`, which GitHub renders down the left of every wiki page: English list, Chinese list, then the repo/issues/releases links. The page names come from the same `$map` that publishes the pages, so renaming a page can no longer leave a dead link behind — an unmapped source file throws instead of silently producing one.
- Sidebar is deliberately flat: eleven entries per language, no nesting, because the wiki column is about 200 px wide.
- `_Footer.md` is generated the same way: one line stating the project is AI-assisted, the licence and maintainer, a pointer to the triage standard in both languages, and the promise that assistant-drafted replies are labelled.

### Added — the data side is named, and the handoff is written down

The toolkit had never said out loud that [RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP) is the other half rather than a competitor. Verified against a local clone of `afbqwer/RimworldDataMCP` (14 tools, .NET 10, `defdb.db` cache) before writing a word of it.

- `docs/rimworlddataserver.md` / `docs/rimworlddataserver-zh.md` (wiki `RimworldDataServer` / `RimworldDataServer-zh`) — what the data side owns (Def inheritance and patches, localization, per-version assembly paths), what this side owns (logs, order health, compile and static API checks, saves, suspicious files), and the coexistence points that actually bite: `_Compat` living outside every Mods directory, `sort_apply` not forcing a `defdb.db` rebuild because the active order is part of the cache key, and no tool here rewriting mod XML in place.
- The handoff worth knowing: its queries default to active content, so a Def defined by a **disabled** mod is indistinguishable from a missing Def. `diagnose` separates them and points at `includeInactive=true`.
- Explicitly no second Def database: two caches of one truth go stale independently, and nothing in the output tells you which one is wrong.
- Cross-linked from both READMEs, `docs/index` and `docs/external-tools`; `publish-wiki.ps1` now maps 24 pages.

### Added — a reply standard, and a triage ledger

A reply that only asks for more information is now a documented failure mode, not a style choice.

- `docs/issue-triage.md` / `docs/issue-triage-zh.md` (wiki `Issue-Triage` / `Issue-Triage-zh`) — every issue has to end as **fixed**, **actionable workaround**, or **explicitly not fixing with a reason**. Replies follow a three-part shape: attribution to a concrete code path, a matching answer, and only then a specific one-shot question. If the reporter is blocked by something in this repository, the rule is to fix our side first and reply afterwards, not to make them route around it.
- `sync-issues.ps1` now maintains `_State\issues\TRIAGE.md`: created once, new rows appended, existing rows never overwritten. Columns: number, type, what it blocks, our answer, state, replied-yet.
- The ledger is created empty on a repository with no issues, so the mechanism exists before the first report does.

### Added — stated AI collaboration, and an issue loop that lives locally

The project is now explicit about how it is built, and the issue tracker is no longer a place the maintainer only visits in a browser.

- `docs/ai-collaboration.md` / `docs/ai-collaboration-zh.md` — who decides, who writes, who verifies, what the assistant is not allowed to claim, and what that means for anyone filing an issue. Linked from both READMEs and published to the wiki as `AI-Collaboration` / `AI-Collaboration-zh`.
- README badge + a short block above the fold in `README.md` and `README.zh-CN.md`.
- `sync-issues.ps1` — pulls every issue and its comments into `<RIMWORLD_ROOT>\_State\issues\` as `INDEX.md` + one markdown file per issue, so triage and fixes happen against the real code. The same script replies (`-Reply <n> -Body ...` / `-BodyFile`), closes (`-Close <n>`), and can prefix a reply with an "AI drafted, maintainer confirmed" note (`-AiDrafted`) so the promise on that page is mechanically true rather than a habit.
- Issue content deliberately lands **outside** the repository: it is other people's words, not project source.

### Added — the docs are bilingual

Every page under `docs/` now exists in English and Chinese, with a `**English** | [中文](...)` switch at the top of each. English pages keep their existing filenames, so all nine existing GitHub Pages URLs (`compat-mods.html` etc.) still resolve; the Chinese pages are `*-zh.md`.

- Chinese counterparts: `index-zh.md`, `getting-started-zh.md`, `troubleshooting-zh.md`, `cookbook-zh.md`, `compatibility-layer-zh.md`, `compat-mods-zh.md`, `external-tools-zh.md`, `security-zh.md`, `faq-zh.md`.
- `getting-started.md` and `troubleshooting.md` had only ever been written in Chinese; both now exist in English as well, and the Chinese body moved to the `-zh` file rather than being lost.
- `publish-wiki.ps1` maps all 18 files, so the wiki gets `Home-zh`, `Compatible-Mods-zh` etc. next to the English pages.
- `troubleshooting.md` gained two entries that cost real time here: the 40,000-files / 3.3 GB junction miscount, and how to allowlist a preloader without suppressing the executable category.

## [0.3.0] — 2026-12-01

### Added — save-file portability

A save written with a compression mod is a zstd frame, not XML. Send it to a player who does not have that mod and their game fails to open it. Two tools now make that a solvable problem instead of an explanation.

- **`save_format`** (read-only) — reads the first four bytes of a `.rws` and reports `zstd` / `gzip` / `zip` / `xml`, plus which active mod is responsible (matched on `AmCh.SaveFileCompression`, `Revolus.Compressor`, `Mlie.SavegameCompressor`, `InsertKey.RWSCompressor`, `Keepercraft.RimKeeperSaves`) and what happens on the other side.
- **`save_plain`** — decompresses to a **new** file under `_State\plain\`, leaves the original untouched, and re-reads the output's first bytes to prove it starts with `<?xml`. Handles a UTF-8 BOM, which real saves have and a naive first-byte check rejects. Measured on a real save: 5,280,818 B zstd → 75,175,986 B XML.

### Fixed — `scan_mod` followed directory junctions

`scan_mod` used `RecurseSubdirectories = true` with `AttributesToSkip = 0`. The intent was to see hidden and system files; the effect was to **walk into junctions**, so workshop folders linked under `<version>\Mods\` were counted a second time. A 36,888-file install reported `files: 40000, truncated: true, 3.3 GB` — the real numbers are 36,888 files / 1.66 GB.

The scan now recurses itself, records a junction as `link` (level `review`), and does not descend. Hidden and system files are still reported, because `AttributesToSkip` is no longer used to control either.

### Added — allowlist for `scan_mod`

`ignore` takes comma-separated case-insensitive path substrings, and `<root>\_State\scan_allow.txt` is merged into every call (one per line, `#` comments). This is for files you built yourself or have already vouched for — the alternative is suppressing a whole category, which hides the next real finding too.

### Added — documentation by mod category

- `docs/compat-mods.md` — mods grouped by what they change on disk (save encoding, patch frameworks, preloaders, save manipulation), each with the `packageId`, the conflict set, and the tool that deals with it.
- `docs/external-tools.md` — RimArcho, the workshop, decompilers: which file each one owns and in what order they overwrite each other.

## [0.2.0] — 2026-12-01

### Security — `rimworld-build` no longer executes mod code by default

A mod project can ship a `build.ps1` in its root. `build_mod` used to run it unconditionally, which meant any downloaded mod carrying that file was arbitrary PowerShell one call away. That path is now gated.

- **`build_mod` does not run `build.ps1` unless asked.** It compiles with `csc` and returns the script's `sha256`, byte size, line count and findings under a new `script` field. `method` reads `csc (build.ps1 未执行)`. The resulting DLL is the same; only the script's post-processing is skipped, and `install_dll` covers that.
- New argument **`runProjectScript`** (default `false`) opts back into the project script.
- New argument **`allowUnsafeScript`** (default `false`). When the script grades `dangerous`, `runProjectScript: true` alone returns `method: blocked`, `exitCode: -3` and the matching lines instead of running it.
- New tool **`inspect_script`** — fingerprints a script without executing it: sha256, line count, and two tiers of findings. `dangerous`: download-and-execute, dynamic execution, `-EncodedCommand`, base64 blobs over 200 chars, process/service/registry spawning, reflection loading. `suspicious`: execution policy, writes toward system or startup paths, credential paths, obfuscation. Comment lines are skipped; files over 2 MB are fingerprinted but not line-scanned.
- New tool **`scan_mod`** — lists what does not belong in a mod directory: executables, scripts, double extensions ending in an executable, extensionless `MZ` files, symlinks and junctions (not followed), files over 32 MB, hidden or system attributes, XML with `<!DOCTYPE`/`<!ENTITY`, assemblies outside `Assemblies\`. Verdict: `clean` / `review` / `suspicious`.
- `SECURITY.md` and a new [security model](https://micvchan.github.io/rimworld-mcp/security.html) page document exactly what executes and what does not. The short version: no mod DLL is ever loaded — all assembly analysis goes through `System.Reflection.Metadata`.

### Added

- `docs/security.md` on the Pages site.
- `publish-wiki.ps1` sets a git identity inside the temporary wiki clone, so a fresh `%TEMP%` checkout can commit.

### Fixed

- `publish-wiki.ps1` treated a failed `git commit` as success and printed `Everything up-to-date`. Commit and push now check `$LASTEXITCODE`.

## [0.1.0] — 2026-12-01

First public release. Three MCP servers, 20 tools.

### `rimworld-log`

- `list_logs`, `log_summary`, `log_attribute`, `log_diff`, `log_watch`
- Collapses a six-figure-line log into attributable error signatures, naming the mod behind each one
- Reads `ArchoMonitor.log` / `ArchoMonitor-prev.log` from `*-SaveData`, so a RimArcho session can be analyzed without copying files
- `log_watch` reads by byte offset, so repeat calls on a growing log do not duplicate entries

### `rimworld-loadout`

- `list_mods`, `check_load_order`, `check_save`, `sort_plan`, `sort_apply`, `save_baseline`
- `compat_plan` — grades every enabled mod for a target version: `ready` / `dll_clean` / `xml_only` / `needs_testing` / `broken`
- `compat_pack` — builds an upgraded copy under `_Compat/<ver>/`, rewriting only the copy's `About.xml` and generating a `LoadFolders.xml`; `packageId` is preserved so old saves keep matching
- `save_upgrade` — rewrites `gameVersion`, rebinds legacy `packageId`s inside `modIds` by exact match then normalized same-mod detection, backs up, re-reads to prove the edit landed
- Writes zstd frames with a frame content size, matching what RimWorld produces
- Reports an `environment` block: whether RimArcho is installed, whether it manages this `ModsConfig.xml`, and that its next save will overwrite the ordering written here

### `rimworld-build`

- `config`, `list_projects`, `build_mod`, `api_check`, `check_mod`, `install_dll`, `type_info`, `audit_mods`, `diagnose`
- Static check compares arity, full parameter types and base-class chains, not just member names; Harmony attribute targets are read from the attribute blob
- `audit_mods` caches per DLL by SHA-256, so a second run only re-checks what changed, and writes a full CSV beside the cache
- `strictVersion=true` skips DLLs belonging to another version — the difference between 11871 mixed-version errors and 561 actionable ones
- `diagnose` closes the cross-tool loop: extract type names from a log signature, check the vanilla index, walk every mod assembly for who defines and who references each type, scan patch XML for `Class=`
- Reads `.rimunity` assemblies alongside `.dll` — RimWorld 1.7's renamed mod assembly format, same PE container
- `build_mod` accepts `extraRefs`, so a compat patch can be compiled against another mod's assembly

### Repository

- MIT license
- Bilingual README (`README.md` in English, `README.zh-CN.md`), with screenshots of real output
- CI builds all three projects on push and PR
- Everything runs locally: no network calls, caches under `<RIMWORLD_ROOT>\_State\`, deletable at any time

[Unreleased]: https://github.com/micvchan/rimworld-mcp/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/micvchan/rimworld-mcp/releases/tag/v0.1.0
