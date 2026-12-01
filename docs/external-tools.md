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

A mod manager / save manager distributed outside Steam. It keeps its own database rather than editing `ModsConfig.xml` on every click.

| | |
| --- | --- |
| state | `%APPDATA%\RimArcho\archo.db` (SQLite) |
| authority | it considers itself the owner of the active mod list |
| how to tell it is installed | `list_mods` returns an `environment` block with `archoPresent` |

**The one thing to know:** RimArcho writes `ModsConfig.xml` on its own schedule, typically when you close the game from its launcher. If you sort the load order with `sort_apply` and then start the game through RimArcho, your ordering can be replaced by its stored ordering before the game ever reads the file.

The tools report this rather than fight it — `sort_apply` returns `environment.archoManagesThisConfig: true` when it detects the database, meaning "this ordering will survive until RimArcho next saves". If you want your order to be the one that sticks, make the change inside RimArcho, or remove the game from its management first.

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
