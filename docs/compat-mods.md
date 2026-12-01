---
layout: default
title: Compatible mods by category
---

**English** | [中文](compat-mods-zh.md)

# Compatible mods, by category

A mod is only "compatible" in relation to something. What matters for these tools is **what a mod changes on disk** — that is the thing a static check can see, describe, and work around.

This page groups the mods that actually change the shape of your install or your save files, and names the tool that deals with each group. If a mod is not here, it does not mean it is unsafe; it means it does not change anything these tools need to reason about.

## Save-file encoding

The most common way a save becomes unreadable to someone else. These mods rewrite how `.rws` is stored on disk, so a save written with one of them cannot be opened by a player who does not have it.

| mod | packageId | what it does | conflicts with |
| --- | --- | --- | --- |
| Save File Compression | `AmCh.SaveFileCompression` | writes `.rws` as a zstd frame instead of plain XML | `Revolus.Compressor`, `Mlie.SavegameCompressor`, `InsertKey.RWSCompressor`, `Keepercraft.RimKeeperSaves` |
| Compressor (Revolus) | `Revolus.Compressor` | same idea, different implementation | mutually exclusive with the above |
| Savegame Compressor (Mlie) | `Mlie.SavegameCompressor` | older compressor, gzip-era | mutually exclusive |
| RWS Compressor | `InsertKey.RWSCompressor` | same idea | mutually exclusive |
| RimKeeper Saves | `Keepercraft.RimKeeperSaves` | same idea | mutually exclusive |

**Only one of these can be active.** They each declare the others as incompatible, and they each claim the save file format. Enabling two is a load-order error the game reports before it ever reaches a save.

### What the tools do about it

- `save_format` reads the first four bytes of a `.rws` and tells you `zstd` / `gzip` / `zip` / `xml`, then names the active mod that is responsible and states the consequence: the other player's game will **fail to open** the file, it will not show garbage.
- `save_plain` decompresses **to a new file** under `_State\plain\`, leaving the original untouched, and re-reads the first bytes to prove the output really starts with `<?xml`. That plain copy is what you send when the other side has no compression mod.

A real example, from a 5.3 MB save on this machine:

```
encoding        zstd (28 B5 2F FD)
compressedBy    AmCh.SaveFileCompression  (position 567)
save_plain      5,280,818 B  ->  75,175,986 B plain XML
verify          通过：明文 XML（带 UTF-8 BOM）
```

The 14× size difference is why the mod exists. It is also why nobody can read it without the mod.

## Patch frameworks

| mod | packageId | role |
| --- | --- | --- |
| Harmony | `brrainz.harmony` | every code-patching mod depends on it; load it first |

Harmony is not optional infrastructure you can audit away — it is the mechanism. What the tools check instead is whether a mod's patches **match the target version's method signatures**: `check_mod` reads `[HarmonyPatch]` targets statically, `api_check` verifies the referenced members still exist. A signature mismatch does not fail loudly; it silently drops that patch, and usually the whole batch behind it.

Note that 1.7 needs Harmony 3.x. A 2.x `0Harmony.dll` shipped inside an old mod will be shadowed by the newest one, but a mod that pins its own copy in `Assemblies\` will fail at startup instead.

## Performance and preloader mods

| mod | packageId | what it changes |
| --- | --- | --- |
| QWQ 性能辅助 | `QWQ.PerformanceEX` | ships a preloader (`Preloader\FastStartPreloader.dll`), a `Native\` redirection, fallback assemblies, and helper executables |

These are the mods that put things in unusual places on purpose. A preloader has to run before the game's own assembly loads, so it cannot live in `Assemblies\`. `Native\` is a deliberate redirection, not a mistake.

This is exactly the case where `scan_mod` output must be read rather than obeyed: it will list the `.exe` files and the `Native\` assembly as `suspicious`, which is correct as a fact and wrong as a verdict. Fix it with an allowlist instead of suppressing the category:

```
# <root>\_State\scan_allow.txt
Preloader\FastStartPreloader
```

Entries are case-insensitive path substrings, one per line, merged into every `scan_mod` call. What stays visible afterwards is what you have not vouched for.

## Save-manipulation mods

| mod | packageId | what it touches |
| --- | --- | --- |
| Character Editor | `Mlie.CharacterEditor` | rewrites pawn records inside the save |

Mods in this group do not change the container, only the contents. The risk is narrower but sharper: they can write a save that references `Def`s from mods you have since removed. `check_save` catches that class of problem by diffing the save's `modIds` against the active list.

## Adding to this page

Each entry needs three things to be useful: the `packageId` (what the tools match on), the on-disk effect (what changes), and the conflict set (what else claims the same thing). If you have a mod that changes load order, save encoding, or assembly loading, it belongs in one of these tables — open a PR or a discussion.
