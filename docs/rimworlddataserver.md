---
layout: default
title: Pairing with RimworldDataServer
---

**English** | [中文](rimworlddataserver-zh.md)

# Pairing with RimworldDataServer

Nothing here requires [RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP). The three servers work on their own. But on an install with several hundred mods the two cover different halves of the same question, and used together they save a lot of guessing.

## What each side is

RimworldDataServer (repo `afbqwer/RimworldDataMCP`, 14 tools) is the **data side**: game and mod discovery with activation state and duplicate detection, a Def database built from every content pack's XML with inheritance resolved and patches applied, cached in `defdb.db` with incremental updates, plus localization (`DefInjected` and `Keyed`). It also resolves the assembly path a mod would actually load for a given version, so DecompilerServer can `load_assembly` it. Building it needs the .NET 10 SDK.

This toolkit is the **failure side**: logs, load-order health, compiling and statically verifying assemblies, and saves.

One sentence: DataServer tells you *what the game's data says*; this toolkit tells you *why the launch failed and what will break next*.

## Where it stops, and what covers that here

| the question | RimworldDataServer | here |
| --- | --- | --- |
| 220 errors in one session — which mod is behind them? | no log tools at all | `log_summary` / `log_attribute` / `log_diff` / `log_watch` |
| Does this DLL still compile against 1.7? Is its Harmony target still there? | returns the path and hands off to DecompilerServer; does not compile or diff signatures | `api_check` / `check_mod` / `audit_mods` / `type_info` |
| Is this load order even legal, and what did it look like when the save last loaded? | reports activation state and duplicates, not order health | `check_load_order` / `sort_plan` / `sort_apply` / `save_baseline` |
| Can a player without my save-compression mod open this save? | does not read saves | `save_format` / `save_plain` / `check_save` / `save_upgrade` |
| Is there an executable, a fake double extension, a DTD-bearing XML or a junction in this mod? | not scanned | `scan_mod` / `inspect_script` |

## Where this toolkit stops, and it covers that

- Def inheritance and patch resolution across the whole load order — merged XML, `get_def_patches`, templates
- "What is this Def called in Chinese" — `find_translation`, `list_languages`
- "Which DLL does this mod load on 1.7" — we only know build outputs and static metadata

No second Def database is built here, on purpose. Two caches of the same truth go stale independently, and when they disagree there is no way to tell which one is wrong. One data owner is better than two.

## A handoff that matters more than it looks

DataServer's query scope defaults to active content. When a Def or a translation seems to be missing, one plausible cause is that it is defined by a mod that is installed but not enabled — and from inside the data server that looks exactly like "it does not exist".

`diagnose` tells the two apart. It walks every mod assembly, enabled or not, and marks which mods are actually active:

```
log_summary { path: "latest" }            -> mod + packageId + type
diagnose    { text: "<the signature>" }   -> "defined by X, which is NOT enabled"
```

Then, in RimworldDataServer:

```
initialize_def_database { includeInactive: true }
get_def_data            { defName: "..." }
```

Without that verdict the natural conclusion is "the Def is gone", and the next hour goes into writing a patch for something that is merely switched off.

It works in the other direction too: `log_attribute` returns a `packageId`, which is exactly what `search_mods` / `get_mod_info` take, so "which mod is this" in a log becomes "where does it live and which DLL does it load" without retyping anything.

## Both read the same files

Neither is authoritative over the other; both read `<version>\Mods` and the workshop tree. Three places where that matters:

- `compat_pack` stages copies in `<root>\_Compat\<ver>\`, outside every Mods directory, so DataServer does not mistake them for installed mods. Copy one into `<version>\Mods` while the original is still enabled and DataServer will report a duplicate `packageId` — the same fact `duplicate_package_id` reports, seen from the other side.
- `sort_apply` rewrites `ModsConfig.xml` only. In its current code DataServer detects the active-order change and re-sorts its cached entries without re-parsing XML, so sorting does not force a rebuild. Adding, removing or editing mod files is the case that re-parses — and only the changed files.
- DataServer keys its cache on file mtime and length. A tool that rewrote a mod's XML in place without changing either would be invisible to it. Nothing here does that: `install_dll` writes a new DLL and re-reads it to verify, and every other write goes to `_State` or `_Compat`.

## Running both

Four MCP entries in one client config:

```json
{
  "mcpServers": {
    "rimworld-data":    { "command": "X:\\tools\\RimworldDataServer.exe", "args": ["--game-dir", "E:\\RimWorld"] },
    "rimworld-log":     { "command": "X:\\tools\\RimworldLogServer.exe" },
    "rimworld-loadout": { "command": "X:\\tools\\RimworldLoadoutServer.exe" },
    "rimworld-build":   { "command": "X:\\tools\\RimworldBuildServer.exe" }
  }
}
```

Different runtimes: DataServer targets .NET 10, this toolkit targets .NET 8. Having both installed is normal and they do not conflict.

## What this page does not claim

- It has not been tested against every DataServer version. The tool names above come from its README and its `Tools/` directory as of this writing; if a name changes, the split still holds and only the call needs renaming.
- "Blind spot" here means *out of scope*, not *bug*. A data server that does not read logs is making a design choice, not a mistake.
