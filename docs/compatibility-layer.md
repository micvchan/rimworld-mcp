---
layout: default
title: Compatibility layer
---

**English** | [中文](compatibility-layer-zh.md)

# How 1.6 mods run on 1.7, and why old saves keep loading

Most of this page exists because the obvious explanation ("RimWorld 1.7 changed the API") is not the one that actually breaks things. The failures below are the ones that cost real hours on a 627-mod install.

---

## `.rimunity` is a DLL

RimWorld 1.7 renamed mod assemblies from `SomeMod.dll` to `SomeMod.rimunity`, sitting next to a small `SomeMod.rimunity.json` describing a protocol version:

```json
{ "protocol": 1, "minimumVersion": "0.1.11" }
```

The file itself still starts with the `MZ` header. It is a standard PE container — ordinary .NET metadata, readable by `System.Reflection.Metadata`, loadable as an assembly, disassemblable with any IL tool. The rename is cosmetic as far as analysis is concerned, but it breaks every tool that globs `*.dll`.

That one-line assumption is why a whole class of 1.7 mods used to be invisible to static analysis: not "unsupported", just never opened. Everything here now reads both extensions.

**Practical consequence:** if you are writing your own checker, accept `.rimunity` or you are silently skipping the newest and most likely-to-be-broken mods.

---

## `packageId` is the save's only handle on a mod

A save does not store mod names or folder paths. It stores a list of `packageId` strings. Match those, the save loads; miss one, it reports "missing mod" — even when the mod is right there, enabled, working.

This is why `compat_pack` **preserves** `packageId` when it builds a 1.7 copy. It rewrites `supportedVersions`, it prefixes the display name, it generates a `LoadFolders.xml` — but the ID stays. Change the ID and every save that used the mod breaks, for no benefit.

It is also why enabling both the original and the copy produces `duplicate_package_id`. That is not a bug in the check; it is the check noticing that two mods claim the same identity.

### When an ID legitimately changed

Mod authors do rename packages — usually adding a namespace prefix when they take over maintenance. The save then holds an ID nothing answers to.

`save_upgrade` resolves this in three passes:

1. **exact match** — the ID still exists
2. **normalized same-mod detection** — `Solaris.RatkinRaceMod` and `fxz.Solaris.RatkinRaceMod.odyssey` normalize to the same core, so they are treated as the same mod
3. **an explicit `map`** you supply, for the cases where normalisation is not enough

Anything left over is returned as `unresolved`. Listed, not deleted — removing a mod reference from a save without saying so is how a colony quietly loses its furniture.

---

## Writing the save back without corrupting it

RimWorld saves are zstd-compressed XML. Two details matter if you rewrite one:

**Frame content size must be written.** A zstd frame without it decompresses fine in most tools but RimWorld is stricter. Frames written by `save_upgrade` include it, matching what the game itself produces, so the file reads back byte-identical apart from the intended edits.

**Verify by re-reading, not by trusting the writer.** After writing, the tool opens the file again, decompresses it, and checks that the old IDs are gone. A write that reports success and a file that actually changed are different things.

---

## The DefOf trap: when binding happens

This is the failure that looks like a broken mod and is not.

RimWorld's `[DefOf]` classes hold static fields pointing at Defs by name, resolved at startup. If resolution happens before the Def database is loaded, every field stays `null` — and it does not retry later.

A `[StaticConstructorOnStartup]` class is supposed to run after Defs load. But touching that class from a mod constructor pulls its static constructor forward into `CreateModClasses`, which runs **before** Defs exist. Every `GetDef` returns `null`, every field is set to `null`, and nothing ever repairs it.

The symptom is not "DefOf is broken". It is:

```
NullReferenceException
  at SomeMod.GoodwillSituationWorker.GetNaturalGoodwillOffset(Faction other)
  at RimWorld.GoodwillSituationManager.Recalculate(...)
  at RimWorld.ITab_Pawn_Visitor.DoSlaveTab(...)
```

A slave tab that will not open, blamed on a method that looks fine. The method is fine — it dereferences a field that was never bound.

**Diagnosis:** find a log line that reports how many fields were repaired, and check whether the answer is zero. `0 filled` on a large scan means binding ran too early, not that the Defs are missing.

**Repair, without touching the original mod:** a separate `[StaticConstructorOnStartup]` assembly that scans every loaded assembly for `[DefOf]` classes, and for each field that is still `null` but whose Def exists in the database, sets it. Plus a Harmony finalizer on the affected method so the symptom is survivable while the real fix is pending.

1.7 added an `earlyTry` two-phase pass to `DefOfHelper.RebindAllDefOfs`, which is the vanilla-side acknowledgment of this ordering problem. It does not help a mod that read its fields during `CreateModClasses`.

---

## Harmony patches that fail as a batch

When a Harmony patch throws during binding, the exception can take the whole `PatchAll` with it — so one wrong patch method means the mod's *entire* patch set silently does not apply. The mod appears to load, appears in the list, and does nothing.

The commonest cause is a signature that does not match the target:

```csharp
[HarmonyPatch(typeof(MentalStateHandler), "TryStartMentalState")]
public static bool Prefix(Pawn __instance, ref bool __result)   // wrong type
```

`__instance` must be the declaring type. `MentalStateHandler` is not a `Pawn`, so Harmony refuses with *"Unrelated classes cannot describe the same non-null object"* — and everything else in that `PatchAll` goes with it.

Two things follow:

**Diagnose by ownership.** Group patch methods by the mod that declares them; one failure means the whole group is suspect, not just the failing method.

**Private fields are reachable.** `MentalStateHandler.pawn` is private in 1.7. A compat patch reads it with Harmony's `___pawn` argument rather than by changing anything in the original assembly:

```csharp
public static bool Prefix(MentalStateHandler __instance, Pawn ___pawn, ref bool __result)
```

---

## What "fixed" means here

The compatibility approach throughout is: **do not modify other people's mods.**

A 1.6 mod carried to 1.7 by `compat_pack` is a copy, with a rewritten `About.xml` and a generated `LoadFolders.xml` — nothing in the original directory changes. A broken patch is repaired by re-declaring it correctly in a separate assembly, guarded so it steps aside if the author ever fixes it. A broken DefOf binding is repaired by binding late, not by editing the mod that bound early.

The cost is that a user ends up with an extra folder in `Mods/`. The benefit is that disabling that folder restores the exact previous state, and no upstream update has to be merged by hand.
