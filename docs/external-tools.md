---
layout: default
title: External tools
---

**English** | [中文](external-tools-zh.md)

# External tools

Things that sit outside RimWorld, touch the same files these servers read and write, and can therefore undo each other's work. Knowing the order they act in is more useful than knowing any one of them in detail.

## The shared surface

Almost every conflict in this list comes down to two files:

- **`<version>-SaveData\Config\ModsConfig.xml`** — the active mod list and its order
- **`\<version>-SaveData\Saves\*.rws`** — the saves themselves

Anything that writes either file can make a tool's report stale. The tools here never cache across an external write; each call re-reads from disk. What they cannot do is stop the other program from overwriting afterwards.

## RimArcho

A mod manager / save manager distributed outside Steam, with a CLI, a TUI, and its own MCP server (`archo mcp`, stdio). It keeps its own database rather than editing `ModsConfig.xml` on every click, and it considers itself the owner of the active mod list.

| | |
| --- | --- |
| state | `%APPDATA%\RimArcho\` — `archo.db` (SQLite), `backups\saves\`, `cache\source\<dll hash>\` |
| the only game file it writes | `<version>-SaveData\Config\ModsConfig.xml`, when you save inside RimArcho; the previous copy stays as `ModsConfig.xml.rimarcho.bak` |
| how these servers detect it | `environment` block on `check_load_order` / `sort_plan` / `sort_apply`: `installed`, `dataDir`, `modsConfigManaged`, `backup` |

**The one thing to know:** RimArcho edits a workspace copy and writes `ModsConfig.xml` on its own schedule — typically when you close the game from its launcher. An ordering written here survives only until its next save, which replaces the file with its stored list; and because it is editing a copy it read earlier, that save also throws away anything it did not read back.

So the write path declines by default. On a managed config, `sort_apply` returns `error: managed_by_rimarcho` together with the backup path and two options: sort inside RimArcho (`archo sort` then `archo save`), or pass `overrideRimArcho: true` and reload the config inside RimArcho afterwards (press `L` in the TUI) so its workspace stops being stale. A write that goes through that way returns `rimArchoWorkspaceStale: true`, saying the same thing in the result. `sort_plan` still previews normally and attaches `rimArchoNote`.

### Which server answers which question

Both sides expose diagnostics, and the natural impulse is to ask both and compare the counts. Don't — they count different things.

| Question | Ask |
| --- | --- |
| is this mod a copy of another one, what changed between versions | RimArcho (`find_mods`, `get_mod`, `list_changes`) |
| which Def does this mod add, did a patch find its target, is a Harmony patch live | RimArcho (`get_def`, `get_patches`, `get_harmony`, `explain_relation`) |
| what do the errors in `Player.log` belong to | RimArcho (`analyze_log`) |
| read me that decompiled method | RimArcho (`read_source`) |
| the same `packageId` in two places, one of them not enabled | **these servers** — `check_shadow`; RimArcho's `problems` does not look at inactive copies |
| did a DLL change since it was last verified | **these servers** — `check_fingerprint` |
| will this save load against the current list | **these servers** — `check_save` |
| start / watch / stop the game, smoke test, scaffold a mod, compile | **these servers** — `rimworld-build` |

`check_load_order` repeats that split in a field so an agent reading a result does not have to know it in advance: `authority.defAndPatch` → RimArcho (it merges Defs and simulates `PatchOperation`s), `authority.packageIdAndOrder` → here (shadow copies included).

A number that looks like a disagreement usually is not one. RimArcho's `problems` counts missing or inactive dependencies, missing Def parents, abstract collisions, patch misses and log-derived items; `check_load_order` counts only `packageId` uniqueness and ordering constraints. "7 errors" and "4 errors" can both be true of the same install.

### What is deliberately not done

- **No wrapping `archo.exe`.** Same reason as everything else on this page: a tool that shells out to a 61 MB binary whose behaviour is not auditable elsewhere cannot present the result as evidence. The two run side by side; neither drives the other.
- **No reading `archo.db`.** It is an internal SQLite schema, not an interface. The only stable entry point to it is `archo` itself.
- **References only travel one way.** `pkg:<packageId>` is portable — drop the prefix and it is a packageId these servers understand. `#<4 letters>`, `p:<6 hex>` and `log:E3` are RimArcho's own ids; resolving them needs its database, so ask RimArcho to expand them.

The reverse direction is cheaper: everything here keys on `packageId`, so paste a `pkg:` reference into any tool on this site and only the prefix needs removing.

## Steam Workshop

Not a tool you run, but the source of most files. Two facts shape everything else:

- Workshop mods live under `steamapps\workshop\content\294100\<id>` and are **updated in place**. A mod you audited last week can be a different build this week — hashes in `audit_mods` exist to catch exactly that.
- A local copy under `<version>\Mods\` takes precedence over the workshop copy for the same `packageId`. That is how a fixed copy can shadow a broken original without unsubscribing.

Directory junctions are common here: a `<version>\Mods\<id>\` entry that is really a link to the workshop folder. `scan_mod` reports these as `link` and **does not follow them**, so the same files are not counted twice. Before that was fixed, a 36,888-file install reported 40,000 files and 3.3 GB because the workshop tree was being walked a second time through the links.

## Decompilers

`ilspycmd` is not part of the toolkit but is the fastest way to answer "what does this `.rimunity` actually do" when a static check is not enough:

```
ilspycmd -l c  <file>.rimunity          # list types
ilspycmd -t RimWorld.DefOfHelper <file> # one type, full signature
```

`.rimunity` is a plain PE assembly with a different extension; nothing special is needed to read it. Note that `Verse.DefOfHelper` does not exist — the helper type lives in `RimWorld`, which is a five-second check that saves an hour of confusion.

## RimworldDataServer and DecompilerServer

Two other MCP servers that read the same install and are worth running alongside these:

- **[RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP)** (`afbqwer/RimworldDataMCP`, .NET 10) — Def database with inheritance and patches resolved, cached in `defdb.db`, plus localization and per-version assembly paths.
- **[DecompilerServer](https://github.com/pardeike/DecompilerServer)** — takes those assembly paths and returns real C# instead of metadata.

They read, they do not write, so they cannot break anything here. The one interaction is the cache: DataServer keys `defdb.db` on XML mtime/length plus content-pack and active order, which is why it needs no rebuild after `sort_apply` and why nothing here rewrites mod XML in place.

Where each one stops, and the handoff between them, is on its own page: **[Pairing with RimworldDataServer](rimworlddataserver.md)**.

## What the tools do not touch

- **No process injection.** The servers read files and spawn `csc` to compile. They never attach to the running game, never patch memory, never load a mod assembly.
- **No network.** Steam, the workshop, and the game can all be closed.
- **No writing outside the mod tree and `_State`**, except the explicit, backed-up writes listed in `SECURITY.md`.

That boundary is deliberate: the moment a diagnostic tool starts modifying the running game, its reports stop being trustworthy evidence.

## Order of authority, in practice

When the game and a tool disagree about which mod list is real, read it in this order:

1. `ModsConfig.xml` on disk — what the game will actually load at next start
2. RimArcho's `archo.db` — what will overwrite point 1 if RimArcho saves
3. `list_mods` / `check_load_order` output — a snapshot of point 1 at call time

If 3 looks wrong, re-run it; it is not cached. If 1 looks wrong, check 2.
