# RimWorld MCP Toolkit

**English** | [中文说明](README.zh-CN.md)

[![build](https://github.com/micvchan/rimworld-mcp/actions/workflows/build.yml/badge.svg)](https://github.com/micvchan/rimworld-mcp/actions/workflows/build.yml)
[![tag](https://img.shields.io/github/v/tag/micvchan/rimworld-mcp?color=blue&label=tag)](https://github.com/micvchan/rimworld-mcp/tags)
[![license](https://img.shields.io/github/license/micvchan/rimworld-mcp)](LICENSE)
[![RimWorld](https://img.shields.io/badge/RimWorld-1.6%20%7C%201.7-informational)](https://rimworldgame.com)
[![MCP](https://img.shields.io/badge/MCP-compatible-blueviolet)](https://modelcontextprotocol.io)
[![AI](https://img.shields.io/badge/AI--assisted%20development-8A2BE2)](docs/ai-collaboration.md)

Three standalone [MCP](https://modelcontextprotocol.io) servers that turn the slowest parts of RimWorld mod troubleshooting into tool calls: **read logs, audit loadouts, build mods, check APIs**.

Built for a concrete situation: several hundred mods, RimWorld 1.6 and 1.7 installed side by side, one broken type flooding the log with thousands of lines, and every config change costing a game launch to verify.

> Unofficial project, not affiliated with Ludeon Studios. You need your own legitimate copy of RimWorld.

> **Built with AI.** This project — the three servers, the tests, the documentation, and the replies in the issue tracker — is developed jointly by a human maintainer and an AI assistant. The human owns the decisions, the acceptance criteria and the final review; the assistant writes most of the code and the prose. [How the split works, and what it means when you open an issue →](docs/ai-collaboration.md)

## The three servers

| server | what it does | tools |
| --- | --- | --- |
| `rimworld-log` | Collapses a 100k-line log into attributable error signatures and names the mod behind each one | 5 |
| `rimworld-loadout` | Mod list, load-order health check, packageId collision and content-change checks, dry-run sorting, save-vs-config matching, porting 1.6 mods to 1.7, save encoding, local AV and workshop lookups, MCP interop | 18 |
| `rimworld-build` | Builds mods, statically verifies DLL/XML references against the target version, batch-audits a whole install, traces errors back to owners, scans for suspicious files and scripts, starts and smoke-tests the game, scaffolds new mods | 16 |

They are independent — install only what you need. They share the same path conventions (below) and the same `_State` cache directory.

## Requirements

- Windows (the tools rely on Steam's layout and the game's install structure)
- .NET 10 SDK
- RimWorld 1.6 and/or 1.7, legitimately owned
- Game directories laid out as `<RIMWORLD_ROOT>\1.6` and `<RIMWORLD_ROOT>\1.7`

### Runtime

The servers target `net10.0`, and there are two ways to get them running — the only difference is what you download:

- **Framework-dependent** — `rimworld-mcp-<tag>-win-x64.zip`, ~2 MB. Unzip and run, but the machine needs the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0). One install, then it is out of the way.
- **Self-contained** — `rimworld-mcp-<tag>-win-x64-selfcontained.zip`, ~100 MB. One `*Server.exe` per server with the runtime inside; unzip, point the client at the exe, install nothing. Three folders, because a bundled runtime is not shared between them.

Building from source needs the .NET 10 **SDK**; a framework-dependent release needs only the runtime.

## Quick start

```powershell
git clone https://github.com/micvchan/rimworld-mcp
cd rimworld-mcp
dotnet build -c Release src/RimworldLogMCP
dotnet build -c Release src/RimworldLoadoutMCP
dotnet build -c Release src/RimworldBuildMCP
```

Then copy `config/mcp.example.json` into your MCP client config and fix the paths.

Before anything else, have the client call **`config`** on `rimworld-build`. It prints the resolved root, Steam path, workshop and local mod directories, and which version folders actually exist. Wrong paths show up there instead of as a mysterious failure three calls later.

## How paths are resolved

Everything can be overridden by environment variables. When nothing is found you get a clear error instead of a silently hardcoded path.

| variable | meaning | default when unset |
| --- | --- | --- |
| `RIMWORLD_ROOT` | working root that contains the `1.6` / `1.7` folders | inferred from the Steam install, but only if that directory really contains `1.6` or `1.7`; otherwise an error |
| `RIMWORLD_STEAM` | Steam root | probes common locations (`Program Files (x86)\Steam`, `D:\Steam`, `SteamLibrary`, …) |
| `RIMWORLD_MODS` | local (self-authored) mod directory | `<RIMWORLD_STEAM>\steamapps\common\RimWorld\Mods` |
| `RIMWORLD_VERSION` | default version, `1.6` or `1.7` | `1.7` |
| `RIMWORLD_CORE_FIRST` | extra package IDs that must load first, comma separated (your own framework mods) | Bootstrap Runtime, Harmony, Loading Progress, Core only |

## Tools

### rimworld-log

| tool | purpose |
| --- | --- |
| `list_logs` | list the logs available for a version and pick the right one |
| `log_summary` | aggregate by signature with counts, first/last position, sample stack, and attribution to a mod |
| `log_attribute` | attribute any exception type, namespace or stack frame to a mod, or rule it vanilla |
| `log_diff` | compare two logs, returning only new / gone / changed signatures |
| `log_watch` | incrementally read a log that is still being written, by byte offset — repeat calls don't duplicate |
| `report_bundle` | fold one analysis into a paste-ready Markdown report: totals, top signatures with mod attribution and confidence, suspect-mod table, and what to do next. Read-only, writes no file |

Real output from `log_summary` on a 281-line session log: 220 error entries collapse into 220 signatures, 124 of them traced to one race mod.

![log_summary output](docs/images/log-summary.png)

### rimworld-loadout

| tool | purpose |
| --- | --- |
| `list_mods` | list mods in the current config with dependencies and missing requirements |
| `check_load_order` | dependencies before dependents, cycles, duplicate packages, plus environment notes |
| `check_save` | does a save match the current config, and which mods are missing |
| `sort_plan` | run the sort script in a temp copy and diff the result — the real config is untouched |
| `sort_apply` | apply sorting (backs up first, refuses while the game is running) |
| `save_baseline` | record a "known to load" baseline and refresh the content-fingerprint ledger; requires explicit confirmation that the save actually loaded |
| `check_shadow` | find packageId collisions, including the copies you never enabled, plus workshop-id mismatches that mark a repackaged mod |
| `check_fingerprint` | compare current mod DLLs against the state you verified: `changed` / `shadow` / `repackaged` / `gone` |
| `workshop_info` | fetch public workshop metadata by `publishedFileId` — title, author, subscriptions, votes, views, timestamps. Offline returns `noop_source`; `RIMWORLD_WORKSHOP_ONLINE=1` goes online. Metadata is a lead, never a verdict |
| `av_check` | one read-only scan of a single file through the local AV engine (Kaspersky `avp.com`, fixed `/i0`): report only, never disinfected or deleted. Off by default, `RIMWORLD_AV_CHECK=1` enables it; an engine hit is a lead, not a high verdict |
| `av_scan_all` | run the same cached verdict over every DLL / executable in the selected mods, serially, reusing the 7-day per-hash cache; returns counts and hits-first detail |
| `compat_plan` | grade every mod for the target version: ready / DLL clean / XML only / needs testing / broken |
| `compat_pack` | build an upgraded copy of an old mod under `_Compat/<ver>/` — the original is never touched |
| `save_upgrade` | migrate an old save: rewrite `gameVersion`, rebind legacy `packageId`s, back up, verify by re-reading |
| `save_format` | decide how a `.rws` is stored (zstd / gzip / zip / plain XML), name the active mod responsible, and state what happens when someone without it opens the file |
| `save_plain` | decompress a save into a plain-text copy you can hand to a player without the compression mod; the original is untouched and the output is re-read to prove it |
| `interop_status` | who owns what across the RimWorld MCPs: thirteen capabilities, the tools each side carries, and which of yours have stepped aside per `_State/mcp-interop.json` (those disappear from `tools/list`). Read this before answering "which MCP should do this" |
| `set_interop` | register or withdraw that handoff: `shadow` = tools comma-separated, `by` = provider (e.g. `ToumanLin/RimArcho`), `reason` = why it fits better; `unshadow` restores. Writes `_State/mcp-interop.json`, effective immediately. Requires `confirm=true` |
| `full_check` | one-shot physical: load order + packageId shadowing + fingerprint + latest save in a single call, returning `level` (`blocking` / `review` / `clean`), per-section summaries and an ordered next-step list. Start here before asking four tools separately. `deep` takes `defs` / `patches` / `both` to fold in `save_defs` (save-vs-installed Def audit, ~10 s) and/or `patch_overlap` (Harmony overlap, ~3 s); default `off` |
| `check_assets` | texture reference audit: index vanilla assets (`Assets.zip`, per-DLC included) plus every enabled mod's `Textures`, scan all `texPath` / `texturePath` in Defs, report missing files, case mismatches, zero-byte files and paths supplied by several mods, rolled up per mod. Missing art shows up in game as pink/white squares |
| `emit_client_config` | emit an `mcpServers` JSON snippet (with `RIMWORLD_ROOT`) for the three servers, locating each exe from the unpack directory, plus where to paste it per client. Text only — never writes a client config |
| `save_defs` | reconcile a save against the current config: every `<def>` in the `.rws` vs every `defName` in Core / DLC / enabled mods' Defs and Patches. Missing ones are traced back to installed-but-disabled mods, then to enabled mods' DLLs (the name is searched as a UTF-16 literal or a UTF-8 constant, so defs a mod creates in code say which mod made them); defs the game generates in code (blueprints, frames, corpses, meat, aptitudes, techprints) are labelled instead of counted as problems |
| `patch_overlap` | Harmony overlap: `[HarmonyPatch]` targets are read exactly from DLL metadata without loading them; `harmony.Patch(...)` calls written by hand are recovered from `ldtoken` in the method body and marked `manual` (byte-level scan, not a full IL decode). Grouped by patched method, listing methods claimed by two or more mods, with prefix / postfix / transpiler / manual. 469 loaded DLLs in about 3 s, cached afterwards |
| `suspect` | correlate the newest log with the patch table: finds the log by mtime (`Player.log`, RimArcho's `ArchoMonitor.log`, `RimDoctor/Logs/*.log`), reads Unity text stacks and JSON-lines, and keeps only stack frames that land on a method other mods patch. Exact target matches score full; same-type siblings are down-weighted and flagged `match: sameType`. When the log is RimArcho's, its own `relatedModIds` / `roles` are returned as `attribution` (who is labelled the patching side, who is only in the stack) plus patch→stack `pairs` — that attribution beats any guessing, and the tool says so. Stack lines carrying Harmony annotations (`- POSTFIX mod: target <- patch`) are used first and returned as `annotated`: literal evidence, not inference. `topErrors` repeats the first few error heads verbatim, which is often enough on its own (`TypeLoadException` names the assembly). Logger and patch-infrastructure frames (`Verse.Log`, `Verse.AI.JobUtility`, `HarmonyLib`) never count as suspects. Validated against two real `Player.log` files: the crash stack named Achtung (FINALIZER/PREFIX on `JobDriver.TryActuallyStartNextToil`), RunAndGun and YokaiVillage (POSTFIX on `JobDriver.SetupToils`); on a log whose errors were one mod's own `TypeLoadException`, it says so instead of inventing a patch conflict. ~3 s |
| `doctor` | self-check for the first run: where `RIMWORLD_ROOT` resolved to, whether `<version>\Data` and `Mods` exist, how many mods were catalogued and from which source, saves and the log `suspect` would read, whether `_State` is writable, and whether the running exe is the self-contained single file or a framework-dependent build. 84 ms from source, 1.06 s cold from the single-file build |

### rimworld-build

| tool | purpose |
| --- | --- |
| `config` | self-check: every resolved path and environment variable |
| `list_projects` | list local mod projects that have source, flagging source newer than the installed DLL |
| `build_mod` | build. Does **not** run the project's `build.ps1` by default (that is arbitrary code); compiles with `csc` from the SDK. Running the script requires explicit opt-in. Given `projectFile` (or a `.csproj` as `projectPath`) it builds from the project definition: only the files `<Compile>` lists, named after `<AssemblyName>`, referencing `<HintPath>` — the only correct path for a multi-project layout, otherwise the CLI's `Main` rides along into the game DLL. Returns `assemblyName` / `sources` / `references` / `buildWarnings` so you can check it yourself. Several csproj in one folder without a named one is **refused** (`exitCode` `-4`, `method` `refused`, `refused-multiple-projects` in `buildWarnings`) — no guessing, because a directory-built artifact loads fine and behaves wrong. References default to the full .NET reference set (`packs\...\ref\net*`, falling back to the shared runtime, managed assemblies only), overridden by the game's own; a missing `extraRefs` path now raises `missing-refs` instead of vanishing |
| `api_check` | check whether the types / members / signatures a DLL references still exist in the target version |
| `check_mod` | whole-package check without building: XML `Class=`, reflection strings, Harmony targets |
| `install_dll` | install the build output into the mod folder, backing up the old DLL and re-verifying its references afterwards; also compares the file name against the DLL's own `AssemblyName` and warns `assembly-name-mismatch` when they differ (`About.xml`'s packageId is shown for reference; packageId and assembly name are not one-to-one, so they are not compared); old backups of that same DLL are then trimmed to the newest 3 (`prunedBackups` / `keptBackups` say what went), and no other file is touched |
| `type_info` | inspect a type in the target version: does it exist, which members, with arity and parameter types |
| `audit_mods` | batch audit every DLL under the version's mod folders, cached by SHA-256 |
| `diagnose` | take error text or a log, extract type names, and report who defines and who references each one |
| `scan_mod` | scan a directory for what does not belong in a mod: executables, fake double extensions, extensionless PE files, symlinks, XML with a DTD |
| `inspect_script` | fingerprint a script without running it: sha256, line count, and download-and-execute / dynamic-execution / encoded-command patterns |
| `game_status` | is an instance already running (PID, memory, responsiveness), which executable, which log, how many mods are enabled |
| `game_launch` | start the game and report the log delta. Cannot click; see [the test loop](docs/testing.md) |
| `smoke_test` | the whole trip: refuse if already running → launch → watch the log delta → `pass` / `warn` / `fail_fast` |
| `game_stop` | close the process gracefully, or kill it when `force` is explicitly set together with `confirm` |
| `scaffold_mod` | generate a mod skeleton that builds with `build_mod` on the first try: `About.xml` with a validated packageId, `LoadFolders.xml`, per-version folders, Harmony bootstrap, `.gitignore`, README |
| `dev_cycle` | the whole loop in one call: build → install into that version's `Assemblies` (old DLL backed up) → a whole-package check afterwards → optional smoke test. Without `confirm` it only returns the plan and writes nothing; a compile failure stops at the build, so a running game never gets half a DLL. `projectFile` is passed through to `build_mod`, so a multi-project layout is corrected, installed and checked in one command (omitted with several projects = refused, nothing installed). The reply carries `build` (`projectFile` / `assemblyName` / `sourceCount` / `buildWarnings`) and `install` (`assemblyName` / `packageId`, an `assembly-name-mismatch` warning when the filename disagrees with the assembly name, and `prunedBackups` for the trimming) |
| `new_def` | write a Def XML skeleton into that version's `Defs` subfolder plus a `DefInjected` language entry. ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef; the minimum that loads, with values and texture still yours to set. Also returns the texture path that Def will expect |
| `new_comp` | generate a ThingComp: a `CompXxx` subclass plus `CompProperties_Xxx`, compiled for verification on request, with a `<comps>` snippet left under `Docs` that can be pasted into a ThingDef |
| `new_patch` | generate a Harmony patch skeleton (prefix / postfix / transpiler) with the target as a **string**, so no reference to the other DLL is needed to write a stub. It then compiles and runs the same target resolution as `api_check`: a misspelled target reports `harmony_missing_member` immediately instead of "undefined method" at runtime |
| `new_xml_patch` | generate an XML `PatchOperation` patch (add / replace / insert / remove / setname) without writing C# or rebuilding. The xpath to the target Def is built for you and `ifMod` wraps it as "only when that mod is present". An unclosed `value` fragment is repaired and reported as `valueRepaired`; mismatched closing tags are refused (`invalid_value_xml`). Existing files are not overwritten — `file_exists` comes back instead |
| `new_texture` | write a placeholder PNG at `Textures/<texPath>.png` (128×128 by default, flat colour with a dark border, obviously a placeholder) — for when `new_def` warns that a missing PNG fails at load. Generates placeholders only; it does not edit existing textures |

Batch audit over a real install — 561 DLLs for 1.7, 1781 skipped as other versions, 113 with errors:

![audit_mods output](docs/images/audit-mods.png)

Cross-tool attribution: the same missing type, walked through the vanilla index, every mod assembly and the patch XML:

![diagnose output](docs/images/diagnose.png)

> Human-readable `message` / `verdict` strings are currently Chinese. All keys, codes and enum values are English, so tooling can rely on them.

## How deep the static check goes

`api_check`, `check_mod` and `audit_mods` don't compare names alone. They also compare:

- **arity** — overloads that share a name but not a parameter count
- **parameter types** — `SetQuality(QualityCategory, ArtGenerationContext)` becoming nullable in 1.7 is reported, not ignored
- **base-class chains** — `Pawn.Map` declared on `Thing` is not a false positive
- **Harmony attribute targets** — read from the attribute blob, not by guessing strings

Severity has three levels: `error` will definitely fail at runtime, `warn` needs a human call (an optional compatibility patch referencing a mod you don't have), `info` is a note.

## Batch upgrade audit

`audit_mods` walks `<root>/<version>/Mods`, `<root>/Mods`, the local mod directory and an optional extra directory, hashing each `*.dll`. Results are cached per DLL by SHA-256 in `_State/build/audit_<version>.json`, so a second run only re-checks what changed, and a full CSV is written next to it.

`strictVersion=true` (the default) skips DLLs whose path belongs to another version, which matters a lot on a 1.6/1.7 dual install: without it the audit mixed both versions together and produced 11871 errors — noise. With it, 561 DLLs remain and the report is actionable.

## Porting a 1.6 mod to 1.7 and keeping the save

A mod that stops at 1.6 usually does not need a rewrite — it needs a `supportedVersions` entry and a version-folder map. Two tools do that without editing a single byte of the original:

```
compat_plan  { version: "1.7", source: "workshop", grade: "xml_only" }
compat_pack  { version: "1.7", packages: "Author.SomeMod", confirm: true }
```

`compat_pack` copies the mod into `_Compat/1.7/MICVCHAN_UP_<id>/`, rewrites only the *copy*'s `About.xml` (`supportedVersions` becomes the target version alone, name gets a `[MICVCHAN 1.7]` prefix) and generates a `LoadFolders.xml` that points the target version at whichever content directory the mod actually has. `packageId` is deliberately preserved, which is what keeps old saves working: their `modIds` still match.

Grading comes from `audit_mods`, so `dll_clean` means "the metadata check passed", not "guaranteed to run". `includeDllClean` is opt-in for exactly that reason.

For the save itself:

```
save_upgrade { path: "latest", version: "1.6", gameVersion: "1.7.5021 rev1365" }
```

Dry run by default. With `confirm=true` it backs up to `.bak-before-upgrade`, rewrites `<gameVersion>`, rebinds legacy `packageId`s inside `<modIds>` — first by exact match, then by normalized same-mod detection (`Solaris.RatkinRaceMod` → `fxz.Solaris.RatkinRaceMod.odyssey`), then by an explicit `map` you supply — and re-reads the file to prove the old ids are gone. IDs with no local counterpart are listed as `unresolved` instead of being silently dropped.

Zstd frames are written with a frame content size, matching what RimWorld itself produces, so the file reads back unchanged apart from the intended edits.

## Cross-tool attribution

`diagnose` closes the loop between the other two servers. Feed it a `log_summary` signature or a raw trace and it will:

1. extract type names from `Could not load type`, `Could not resolve cross-reference`, `Type '...'`, `MissingMethodException` and friends
2. check the vanilla index for the target version
3. walk every mod assembly's metadata (TypeRef/TypeDef) to find who *defines* and who *references* the type, marking which mods are actually enabled
4. scan patch XML for `Class=` mentions
5. hand back a verdict per type: vanilla but overridden, defined by a mod that isn't enabled, or nothing defines it and here are the mods that reference it

## RimArcho compatibility

RimArcho is a separate mod-manager CLI with its own MCP server. Nothing here modifies or wraps it; the two just have to coexist on the same install:

- `rimworld-log` also picks up `ArchoMonitor.log` / `ArchoMonitor-prev.log` from `<root>/<version>-SaveData`, so a session recorded by RimArcho can be analyzed without copying files (`kind: archomonitor`)
- `rimworld-loadout` reports an `environment` block: whether RimArcho is installed, whether this `ModsConfig.xml` is managed by it (presence of `ModsConfig.xml.rimarcho.bak`), and a plain warning that RimArcho's next save/launch will overwrite the ordering written here
- `sort_apply` acts on that warning: on a managed config it refuses to write and returns `error: managed_by_rimarcho` with the backup path and two options. `overrideRimArcho: true` writes anyway and reports `rimArchoWorkspaceStale: true`, which means "reload the config inside RimArcho (press `L` in its TUI) or its next save puts the old copy back". `sort_plan` keeps previewing and attaches `rimArchoNote`
- `check_load_order` returns `authority`, saying which side owns which question: Def/patch/Harmony/log attribution → RimArcho; `packageId` collisions and ordering (including inactive copies) → here. The two servers' error counts measure different things and are not meant to agree
- no wrapping: neither side runs the other as a subprocess, and `archo.db` is not read. `pkg:<packageId>` references travel in one direction (drop the prefix); `#id`, `p:` and `log:E` are RimArcho's own ids

## Pairing with RimworldDataServer

[RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP) is the other half rather than a competitor: a data-side MCP server that builds a Def database from every content pack's XML (inheritance resolved, patches applied, cached in `defdb.db`), resolves localization, and reports which DLL a mod actually loads per version. Nothing here requires it, and nothing here wraps it.

The split is worth stating because neither tool list makes it obvious:

- **It owns the data** — Def values, merged patches, translations, assembly paths. This toolkit deliberately does not build a second Def database: two caches of one truth go stale independently, and when they disagree you cannot tell which one is wrong.
- **This toolkit owns the failure** — logs, load-order health, compile and static API verification, saves, suspicious files. None of that is in its scope: it has no log tools, does not compile, does not read saves.
- **The handoff that matters** — its queries default to active content, so a Def defined by a *disabled* mod looks exactly like a Def that does not exist. `diagnose` separates those two cases and tells you to re-query with `includeInactive=true`, instead of writing a patch for something that is merely switched off.

Same runtime on both sides now: this toolkit and DataServer both target `net10.0`, so one .NET 10 runtime covers the pair.

Full split, the coexistence caveats (`_Compat`, `sort_apply`, cache keys) and a four-entry client config: **[Pairing with RimworldDataServer](docs/rimworlddataserver.md)**.

## Neighbours, and who owns what

GitHub now carries 47 repositories for `rimworld mcp`, and they are not variations on one idea. Naming the neighbours is more useful than claiming a niche:

- **Source and Def lookup** — [RimSage](https://github.com/realloon/RimSage) (104★, productised: hosted endpoint plus self-host) searches game source, files and merged Defs; [Subcore](https://github.com/dyan-premeq/Subcore) rebuilds the modded pipeline (resolves `LoadFolders.xml`, evaluates `PatchOperation` in load order, indexes decompiled assemblies) so its Def lookups match a real modded install; [mushroomTW/rimworld-mod-mcp](https://github.com/mushroomTW/rimworld-mod-mcp) adds decompilation of installed mods and isolated build/test.
- **Runtime control** — [RimBridgeServer](https://github.com/pardeike/RimBridgeServer) (48★, by the Harmony author) runs MCP inside the game process; `rimcp` and `RimAgent` expose 80+ tools over a bridge.
- **Launcher and manager** — [RimArcho](https://github.com/ToumanLin/RimArcho) sorts, saves, launches and ships its own MCP; `rimworld-mod-manager-windows` (1170★) is the GUI one.
- **Diagnosis** — [RimDocPlus](https://github.com/w1ck3ds0d4/RimDocPlus) is the closest in scope: static load-order analysis, per-mod stack attribution and repair recipes, as a Tauri desktop app with no MCP surface. [Rimmerge](https://github.com/Rimmerge-Project/rimmerge) keeps a conflict ledger whose decisions persist across rescans, generates merge patches, and can `verify` — predict a patch failure without launching.

Against that, four things here have no counterpart in the list above: whether a **save** still loads, `packageId` shadowing including disabled copies, content fingerprints of what is actually on disk, and deciding which `ModsConfig.xml` the last launch read by parsing its own log. Everything else overlaps, and overlapping is fine as long as only one side speaks.

### Making the duplicates step aside

`rimworld-loadout` reads `<root>/_State/mcp-interop.json` at startup:

```json
{ "shadows": [ { "tool": "sort_plan", "by": "ToumanLin/RimArcho", "reason": "same ModsConfig, two writers" } ] }
```

A shadowed tool is **removed from `tools/list`**, not made to fail — the agent never sees two answers to one question, and no tool call can reach the hidden one. Editing the file takes effect on the next list request; no restart.

- `interop_status` prints the ten capabilities, which side owns each, and what is currently shadowed
- `set_interop(confirm=true, shadow="sort_plan,sort_apply", by="ToumanLin/RimArcho", reason="…")` registers a handover; `unshadow="sort_plan"` takes it back

The same file is honoured by `rimworld-log` and `rimworld-build` (they carry the same 4 KB module). The default is empty: nothing is hidden until you say so, because a tool that silently disappears is worse than one that overlaps.

## Known limits

- Parameter types are compared as full-name strings; generic parameters use `!0` / `!!0` placeholders and only match an identical spelling
- Field references are compared by name only, not by type
- Reflection strings are only scanned in source code; in mods without source, `Type.GetType("...")` is invisible
- Harmony enum arguments such as `MethodType` are skipped by byte length, not verified
- XML referencing a type from a mod you don't have is reported as `warn`, not `error`; those need a human judgment call
- `compat_pack` stages copies in `_Compat/` and never installs them. Moving a copy into `Mods/` while the original stays enabled gives `duplicate_package_id` — the two have the same `packageId` on purpose
- `save_upgrade` fixes `gameVersion` and `modIds`. It does not synthesize placeholder Defs for content a new version dropped; a save that references removed defs still needs that step

## Privacy

Everything runs locally. No network calls, nothing uploaded. All caches live under `<RIMWORLD_ROOT>\_State\` and can be deleted at any time; they rebuild on the next run.

## What is not in this repo

You have to supply the following yourself:

- RimWorld game files (`Assembly-CSharp.dll`, `UnityStubs.dll`, `UnityEngine*.dll`)
- any mod DLL or XML
- Harmony and its binaries (referenced via NuGet at build time)
- any third-party tool or code from other projects

## Changelog

`CHANGELOG.md` in English, `CHANGELOG.zh-CN.md` in Chinese. One entry per version: what was added, what was fixed, and — where it matters — why the old behaviour was wrong.

The release notes on the download page are generated from these two files by `make-release-notes.ps1`, so a release says what changed in both languages instead of being an empty page with a zip on it. The page also carries the zip's SHA-256, and a published release is treated as immutable: re-running the workflow against an existing tag builds, prints both digests and stops. Overwriting needs `mode=replace`.

## License

MIT, see `LICENSE`. Author: micvchan.

中文说明见 [README.zh-CN.md](README.zh-CN.md).

