---
layout: default
title: 1.6 to 1.7 upgrade runbook
---

**English** | [中文](upgrade-runbook-zh.md)

# The 1.6 → 1.7 upgrade, step by step

The [Cookbook](cookbook.md) lists one tool per problem. This page is the order those problems were actually solved in, on one install: ~628 enabled mods, a 72 MiB colony save written by `1.6.4871`, moved onto the 1.7 (Waylith) engine. It is the repeatable path — what to set up first, what to check before you touch the game, how a mod is carried forward, how a save is kept alive, and which parts still need a human in the loop.

The theory is on [Compatibility layer](compatibility-layer.md). Here it is the procedure.

## 0. Before anything: two installs that do not overwrite each other

The default data folder (`%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`) is shared by every version on the machine. Running 1.6 and 1.7 against the same `Config` means the two installs overwrite each other's `ModsConfig.xml`, and every switch silently loses the other's loadout.

So each version needs its own save-data folder, launched with `-savedatafolder=...`:

```
<RIMWORLD_ROOT>\1.6\                       game root (Unity: RimWorldWin64.exe)
<RIMWORLD_ROOT>\1.6-SaveData\             Config / Saves / Logs, 1.6 only
<RIMWORLD_ROOT>\1.7\                       game root (Waylith: RimWorld.exe)
<RIMWORLD_ROOT>\1.7-SaveData\              Config / Saves / Logs, 1.7 only
```

Workshop mods are updated in place by Steam. A frozen 1.6 should keep a copy of the workshop mods as it was; 1.7 links to the live workshop through directory junctions so it follows author updates. Local self-built mods point at one source tree and are shared between versions.

The check that matters: `config` (rimworld-build) resolves both roots, `hasMods` and `hasAssembly` are true for each. If either is false, fix the layout before grading mods — a missing assembly index makes every later "type not found" a false negative.

## 1. Grade the risk before touching a single mod

On a few-hundred-mod install you cannot port everything by hand, and you do not need to. Grade the enabled list against the target version first:

```
compat_plan  { "version": "1.7", "source": "workshop", "grade": "xml_only" }
```

The grades, cheapest to hardest:

| grade | what it means | action |
| --- | --- | --- |
| `ready` | already declares 1.7, references resolve | leave alone |
| `dll_clean` | metadata passed: every referenced type/member still exists in 1.7 | candidate for a port copy, but runtime still unverified |
| `xml_only` | no DLL, or a DLL the metadata check accepts | cheapest carry-forward |
| `needs_testing` | unresolved references or uncertain metadata | inspect per mod |
| `broken` | references types/members that do not exist in 1.7 | do not pack; expect a code fix or a replacement |

Bulk audit, hashed and cached per DLL so a second run only rechecks what changed:

```
audit_mods  { "version": "1.7", "strictVersion": true }
```

`strictVersion: true` is what turns noise into a work list. On a dual 1.6/1.7 install without it the audit mixes both versions and reports ~11,871 errors; with it, ~561 DLLs remain and the list is actionable.

Read the distribution in `byCode`: it tells you at a glance whether you are missing a type, a member, or a signature.

## 2. Carry a mod forward as an untouched copy

The port never edits the original. `compat_pack` builds a 1.7 copy under `_Compat/1.7/MICVCHAN_UP_<id>/`, rewrites **only the copy's** `About.xml`, and generates a `LoadFolders.xml` pointing 1.7 at whichever content directory the mod actually has:

```
compat_pack  { "version": "1.7", "packages": "Author.SomeMod", "confirm": true }
```

Two rules the copy depends on:

- **`packageId` is preserved on purpose.** The save matches mods by ID only; keeping it means the old save still recognises the mod after the move. Do not rename the ID to "make it 1.7".
- **Do not enable original and copy together.** They share the ID by design, and the load-order check reports `duplicate_package_id` — correctly, because two mods are claiming one identity.

Two things the grade does *not* prove:

- `dll_clean` is a metadata pass, not a runtime pass. A DLL can reference only existing types and still misbehave when called.
- A mod with no DLL can still be a problem: `LoadFolders.xml` that only lists a `v1.6` folder means it loads on 1.7 with **no content**. The generated `LoadFolders.xml` covers that case; verify the content folder actually exists before enabling.

### Local self-built mods

For mods you compile yourself there is no frozen copy to keep. Mark 1.7 in the source `About.xml` directly, keep the junction to the dev tree, and both versions see the same source. The build script writes the DLL into that source tree; do not copy the built DLL into a separate 1.7 folder by hand.

## 3. The ones that need code, not a flag

A mod that `broken`s — a missing type, a dropped member, a signature that drifted — cannot be carried by a copy alone. Static answers first, before you open a decompiler:

```
api_check   { "version": "1.7", "dll": "<built DLL path>" }
type_info    { "version": "1.7", "type": "Verse.PawnRenderer" }
check_mod   { "version": "1.7", "path": "<mod folder>" }
```

- `api_check` compares arity, full parameter types and base-class chains, and reads Harmony targets from the attribute blob. It is not name matching: a gained nullable parameter is reported, not ignored.
- `type_info` shows what actually exists when a check says something is missing. The usual finding is that the method survived but its signature did not.
- `check_mod` scans the whole package without building: XML `Class=` attributes, reflection strings in source, Harmony targets.

The failures that cost real hours on this install, and their non-obvious shape, are catalogued on [Compatibility layer](compatibility-layer.md): the `.rimunity` rename, the DefOf early-binding trap, a batch that dies because one Harmony patch mismatches. Read that page before assuming "the API changed".

### Repair as a separate assembly

The repair principle throughout is **do not modify other people's mods**. A broken patch is re-declared correctly in a separate assembly, guarded so it steps aside once the author fixes it. A broken DefOf binding is repaired by binding late, not by editing the mod that bound early. On this install that separate assembly is the local compat bundle: its patches cover null-type guards, empty `modContentPack` on option categories, late DefOf rebinding, and a Harmony finalizer on the affected hot path so the symptom is survivable until the real fix lands.

## 4. Bring the old save across after the list is settled

Do this after step 2 and 3, not before: the mod list the save matches against has to be in place first.

```
save_upgrade  { "path": "latest", "version": "1.6", "gameVersion": "1.7.5021 rev1365" }
```

Dry run by default. With `confirm: true` it backs the file up to `.bak-before-upgrade`, rewrites `<gameVersion>`, rebinds legacy `packageId`s in `<modIds>` (exact match → normalized same-mod detection → your explicit `map`), then re-reads the file to prove the old IDs are gone.

What it does not do:

- It does not synthesise placeholder Defs for content the new version dropped. A save referencing a Def that exists nowhere still needs a judgement call — a different Def, a stub, or nothing.
- IDs with no local counterpart come back under `unresolved`. They are listed, not dropped; silently removing a mod reference from a save is how a colony loses its furniture.

Save encoding matters alongside the list. If the save was written by a compression mod, the other side needs that same mod or the file fails to open outright — see [Compatible mods](compat-mods.md), Save-file encoding. `save_format` names the active encoder; `save_plain` decompresses to a new file under `_State\plain\`, original untouched.

## 5. Verify against the running game

Static checks are tripwires, not acceptance. The loop from [Testing](testing.md):

```text
game_status                 # already running? which exe, which log
build_mod / install_dll     # compile, install (old DLL backed up)
smoke_test confirm:true      # launch, watch the log delta, pass / warn / fail_fast
log_summary                  # attribute whatever smoke_test flagged
game_stop confirm:true       # leave no process behind
```

What each verdict means:

- `fail_fast` — exited inside the observation window; almost always a startup crash. Take `exceptionTypes` to `log_summary`; do not keep clicking through menus.
- `warn` — alive, but the delta contains exception lines. A mod failed to load while the game carried on. Still a failure; attribute it.
- `pass` — alive for the window, no new exception lines. It proves "starts, nothing new crashed"; it says nothing about whether a feature works or a colony loads.

On this install the accepted run was: launch, load the save (the mod-count mismatch dialog — 623 recorded vs 628 enabled — answered "load anyway"), play several in-game hours, quit clean. Two runs, zero `Application Error` events, zero `TypeLoadException`, zero `InvalidProgramException`. The numbers behind it are on [Runtime errata](runtime-errata.md).

Two acceptance traps to keep in mind:

- **Load-time red is not a crash.** Most `ERROR` lines land inside the first two seconds of loading; a repeatable error after load finishes is the real health signal. Counting errors is not the metric.
- **A patch can install and never run.** A Harmony patch aimed at another mod's method reports success, then the JIT inlines the original body and the patch silently does nothing. A feature that "did nothing" with a clean log is in this class.

## 6. Review when the author catches up

When a workshop mod you ported later declares 1.7 natively, the port copy does not get deleted automatically. A review compares identity (`packageId`, name, author, PublishedFileId), the file tree against the port snapshot, DLL hashes, and risky-string scanning, and leaves a report. Only after a real in-game check do you switch back to the workshop build; the port copy is archived, never removed.

The split of responsibility here: Def/patch/Harmony runtime attribution goes to RimArcho; `packageId` shadowing, content fingerprints, save list matching and DLL/API static checks go to these servers. If the two disagree on a log, the Archo Monitor runtime reading wins.

## What this runbook does not cover

- Balancing, flavour, or "compatible in spirit" — the tools answer whether code binds and references resolve; the rest is a person's call.
- Linux/macOS: path resolution assumes the Windows Steam layout.
- Any online lookup: workshop subscriptions, vote ratios, comments and author history are read separately, on an explicit request — nothing here phones home.
