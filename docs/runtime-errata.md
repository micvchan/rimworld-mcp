---
layout: default
title: Runtime errata
---

# What a 628-mod 1.7 install actually produces

**English** | [中文](runtime-errata-zh.md)

This page is not a tutorial. It is the record of two full acceptance runs on one install — the numbers, what each number means, and the two failure modes that looked like hardware bugs and were not. The point is to make the red text in a 1.7 log readable, because most of it is not a crash waiting to happen.

Everything below comes from `Player.log`, `ArchoMonitor.log` and the Windows event log for that machine. No claim here is inferred from "it felt stable".

## The run

| | |
| --- | --- |
| game | `1.7.5021 (64-bit) rev1365`, unstable build, compiled 2026-11-26 |
| runtime | `.NET 10.0.15-waylithclr.dev`, Harmony 3.0.4.0 |
| mods | 628 enabled, `ModsConfig.xml` 628 entries |
| save | 72.40 MiB, written by `1.6.4871`, records 623 mods |
| GPU / CPU | Radeon RX 7900 XTX, Vulkan 1.3.277 / Ryzen 7 9800X3D |
| display | 2560×1440 |
| driver | left on the older Adrenalin line on purpose (7000-series known issues in the current one) |

Method: launch, load the save (the mod-count mismatch dialog is expected — 623 recorded vs 628 enabled — and answered with "load anyway"), play 9 in-game hours at 3× speed, then quit to desktop and confirm.

Result, twice: process gone within two seconds, log ends with `INFO Log closed.`, **zero** `Application Error` events, **zero** `InvalidProgramException`, **zero** `TypeLoadException`, **zero** `Error while instantiating a mod`. The `coreclr.dll 0xc0000005` crash that started this investigation did not reproduce in either run.

Load time for that 72 MB save: 2 min 35 s.

## The Vulkan fallback ratchet

This is the one that reads as a driver bug and is not. Waylith keeps two small text files next to the config:

```text
%LOCALAPPDATA%Low\Ludeon Studios\RimWorld by Ludeon Studios\VulkanFallbackStage.txt
%LOCALAPPDATA%Low\Ludeon Studios\RimWorld by Ludeon Studios\VulkanInit.pending
```

When Vulkan initialisation fails, or is *suspected* of failing, the engine raises `VulkanFallbackStage` (0 → 2 → 3) and stops using its bundled `vulkan-1.dll` (1.4.363) in favour of the system one (1.3.261). That much is documented behaviour. The trap is the other file: a **clean** exit also leaves `VulkanInit.pending` at `1`, and the next launch reads that as "the previous launch died inside Vulkan initialisation" and ratchets the stage again. Once it reaches 3 it does not come back on its own.

| when | `VulkanInit.pending` | what the launch did |
| --- | --- | --- |
| 23:44 | 1 (left by an earlier clean exit) | `Vulkan fallback stage 2: the previous launch died inside Vulkan initialisation`, system loader 1.3.261 |
| 00:05 | 0 (written by hand) | no fallback line at all, bundled loader 1.4.363, `GPU [0] AMD Radeon RX 7900 XTX (Vulkan 1.3.277)` |
| 00:19 | 1 again (written by the exit) | next launch would have dropped again |

The fix is to write `0` into both files before launching — and specifically to **write**, not delete: a deleted config file is restored by Steam Cloud within seconds, an edited one is not. With that in place both acceptance runs stayed at stage 0 with the bundled loader.

None of this is a GPU fault, which is why reinstalling or upgrading a driver changes nothing here.

## Load-time errors are not crashes

Run 2 produced 244 `ERROR` lines. All of them landed inside the two seconds of loading (`00:12:02`–`00:12:03`); the following seven minutes of play produced exactly one. Counting errors is therefore not a health metric — an attributable error that repeats after the load is.

| signature | count | what it is |
| --- | --- | --- |
| `Tried to register the same list of load IDs twice. pathRelToParent=/animations_drivenPawns` | ~90 | several race/animal mods each register the same animation folder for every body type; harmless, costs memory and load time |
| `MatFrom with null sourceTex` | 8 | a material built from a texture path that does not exist |
| `Could not find class MoveSteamGeyser.Building_SteamGeyserPlus` | 7 | a def points at a class the mod no longer ships |
| `Could not load reference to NivarianMotherShipRequestCurrencyDef named PowerCoin/VolatileReactive` | a few | renamed defs survive in a save or in another mod's XML |
| GameComponent type missing (Playlist, WASD, both since uninstalled) | 2 | stale components in the save; the data is dropped, nothing else breaks |
| `Could not resolve` cross-references | 3 | missing Defs referenced by XML; the def loads without the field |

Two things follow. First, "the log is full of red" and "the game is broken" are separate questions, and the split is temporal: before the load finishes versus after. Second, a duplicate-registration storm is worth reporting to the mod author for load time and memory, not for stability.

The same distinction applies to patch failures. A 1.6 `Transpiler` with hard-coded IL offsets does not fail politely on 1.7 — it produces illegal IL and takes down the whole method with `InvalidProgramException`. That shows up as a single terrifying error, not as two hundred warnings.

## The patch target that silently does not work

Only methods inside `Assembly-CSharp` are configured as patchable and non-inlineable on this build. A Harmony patch aimed at a **mod's** DLL method still reports success — Harmony finds the method, the patch is installed, no exception is logged — and then the JIT inlines the original body and the patch never runs. The symptom is a feature that "did nothing" with a clean log.

Two workable routes, in order of preference: change the data the mod reads (XML, defs, settings), or edit that mod's own source and rebuild it. Patching it from outside is not one of them.

## A bug class worth recognising: a def-backed giver built without a def

`JobGiver_GetJoy` and friends take their behaviour from a `JoyGiverDef`. Constructing one with `new` gives you an instance whose `def` is null, and the first line of `TryGiveJob` that dereferences `def` throws:

```text
Exception in Verse.AI.ThinkNode_PrioritySorter TryIssueJobPackage: System.NullReferenceException
  at RimWorld.JobGiver_GetJoy.TryGiveJob
  at RimWorld.JoyGiverFeed.GetJoyJob
  at ...MoodWorkUtility.MakeJoyJob
  at ...JobGiverWork_Patch.Postfix
```

Read from the bottom up, this looks like a vanilla problem, because the top frames are vanilla. It is not: a postfix threw and the exception escaped into the think tree, so every pawn that looked for a job paid for it — a hot path, once per pawn per search.

The repair is to build the giver from its `JoyGiverDef` (`Activator.CreateInstance`, then assign `giver.def`) instead of `new`, and to wrap the postfix body in `try/catch` so a failure on a hot path costs one skipped insertion rather than the pawn's whole job search.

## A static constructor that fails once fails forever

WorkTab's work table and Numbers' overview table both came up as an empty window — only the small header buttons and a scrollbar. The log said:

```text
Exception filling window for WorkTab.MainTabWindow_WorkTab:
  System.TypeInitializationException: The type initializer for 'WorkTab.LabelUtilities' threw an exception.
  ---> System.ArgumentNullException: Value cannot be null. (Parameter 'method')
   at HarmonyLib.AccessTools.MethodDelegate[DelegateType](...)
   at WorkTab.LabelUtilities..cctor()
   at WorkTab.LabelUtilities.VerticalLabel(...)
   at WorkTab.PawnColumnWorker_WorkType.DrawVerticalHeader(...)
```

`LabelUtilities`'s static constructor reflects into Unity's internal `GUIClip` to get a delegate for the clip rect. On this build `UnityEngine.GUIClip` (from `UnityStubs.dll`) has `Unclip(Vector2)`, `topmostRect` and `GetTopRect()` — but **no `visibleRect` property**. `PropertyGetter` returns null, `MethodDelegate` throws, and the type is poisoned for the rest of the session: every later touch throws `TypeInitializationException` instead of returning anything. One bad reflection call at class-init time took out two entire tables, 4046 log lines from one root.

The repair kept the mod's binary and swapped the string literal in the cctor from `"visibleRect"` to `"topmostRect"` (the same outermost clip rect in Unity's own semantics, and present in the stubs). Editing one string in the shipped DLL is smaller than rebuilding a third-party mod, and a Harmony patch cannot fix this one: the type already failed to initialise, so there is nothing left to patch.

Verified afterwards on the same save: the work table draws 23 colonists with every vertical work header, the Numbers presets switch and render, the operations table draws. `TypeInitializationException` in that session: 0.

The general lesson is the one worth keeping: a `TypeInitializationException` is a one-way door. Compared with counting the errors it produces, read the innermost exception once and fix that.

## What is deliberately not fixed here

- The duplicate animation load IDs: author-side, cosmetic plus load time.
- The stale GameComponents: the save is from a loadout that had those mods; the game discards the data correctly.
- The `RimKeeperAnimals` × `FiveSecondRule` null-map error during a haul: it needs a null check on the mod side and costs one job.

A ledger with entries marked "not fixing, and here is why" is more useful than a ledger that only counts what went away. For the same reason, a drop in the error count is not treated as evidence that a fix worked — the evidence is that the same scenario now behaves, which is what the two runs above were for.
