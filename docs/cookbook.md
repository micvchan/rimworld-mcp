---
layout: default
title: Cookbook
---

**English** | [中文](cookbook-zh.md)

# Cookbook

Real tasks, the exact call, and how to read what comes back. Nothing here is hypothetical — each one is a situation that made someone build this.

Call `config` on `rimworld-build` once before any of it. It prints every resolved path, so a wrong install root shows up as a line of output instead of as a mysterious failure four calls later.

---

## "The log has 40,000 lines and I cannot tell what is broken"

```
log_summary  { "version": "1.7" }
```

Groups by signature, not by line. You get one row per distinct error with a count, the first and last position, a sample stack, and an attribution to a mod.

Read it top-down: the highest count is usually one mod failing in a loop, not forty separate problems. On a 281-line session log this collapsed 220 entries into 220 signatures and traced 124 of them to a single race mod.

If two signatures look identical but appear separately, they differ in something the signature kept — a parameter type, a frame. That difference is usually the whole diagnosis.

```
log_attribute  { "text": "Could not load type 'Verse.PawnRenderer'" }
```

When you have one error rather than a log, this answers "whose is it" directly: a mod, or vanilla.

---

## "I added a mod and the game will not start"

```
check_load_order  { "version": "1.7" }
```

Dependencies before dependents, cycles, duplicate package IDs — plus an `environment` block. That block matters more than it looks: if RimArcho manages this `ModsConfig.xml`, its next save overwrites any ordering written here, and the report says so before you spend an hour fixing an order that will not survive.

```
sort_plan  { "version": "1.7" }
```

Runs the sort script against a temp copy and diffs the result. The real config is untouched, so this is safe to run while you are still deciding.

`sort_apply` writes, backs up first, and refuses while RimWorld is running. The refusal is deliberate: the game holds the config in memory and writes it back on exit, so an edit made mid-session is silently lost.

**It does not add new mods to `activeMods`.** Sorting reorders what is already enabled. A mod sitting in `Mods/` and not in the list stays inactive — that is a separate step, and doing it implicitly would be a surprise.

---

## "The save says it needs mods I obviously have installed"

Usually a `packageId` mismatch, not a missing mod. The save records IDs; the mod declares one ID; if they differ by even a namespace prefix, the save reports it as missing.

```
check_save  { "version": "1.7" }
```

Lists what the save wants, what is installed, and which are missing. When a mod got renamed, the two entries look unrelated — `Solaris.RatkinRaceMod` against `fxz.Solaris.RatkinRaceMod.odyssey` — and the tool marks them as a likely same-mod match rather than leaving you to guess.

---

## "This mod stops at 1.6 and I want it on 1.7"

```
compat_plan  { "version": "1.7", "source": "workshop", "grade": "xml_only" }
```

Grades every enabled mod for the target version: `ready`, `dll_clean`, `xml_only`, `needs_testing`, `broken`. Start from `xml_only` — a mod with no DLL, or a DLL that passes the metadata check, is the cheapest kind to carry forward.

```
compat_pack  { "version": "1.7", "packages": "Author.SomeMod", "confirm": true }
```

Copies the mod to `_Compat/1.7/MICVCHAN_UP_<id>/`, rewrites **only the copy's** `About.xml`, and generates a `LoadFolders.xml` pointing 1.7 at whichever content directory the mod actually has. The original is never touched.

**`packageId` is deliberately preserved.** That is the whole trick: old saves match on `packageId`, so keeping it means the save still recognises the mod after it moved to 1.7.

Two things to know before you enable the copy:

- `dll_clean` means the metadata check passed, not that it runs. A DLL can reference only types that still exist and still misbehave at runtime.
- Do not enable the copy while the original is still enabled. They share a `packageId` on purpose, and the load-order check will (correctly) report `duplicate_package_id`.

---

## "I want my old save to keep working on 1.7"

```
save_upgrade  { "path": "latest", "version": "1.6", "gameVersion": "1.7.5021 rev1365" }
```

Dry run by default — it tells you what it would change. With `confirm: true` it:

1. backs up the file to `.bak-before-upgrade`
2. rewrites `<gameVersion>`
3. rebinds legacy `packageId`s inside `<modIds>`: exact match first, then normalized same-mod detection, then an explicit `map` you supply
4. re-reads the file to prove the old IDs are actually gone

IDs with no local counterpart come back under `unresolved`. They are listed rather than dropped, because silently deleting a mod reference from a save is how a colony loses its furniture.

**What it does not do:** it does not synthesise placeholder Defs for content the new version dropped. A save that references a Def that no longer exists anywhere still needs that step, and that is a judgement call about what the thing should become.

---

## "My mod compiles on 1.6 and fails on 1.7"

```
api_check  { "version": "1.7", "dll": "<path to your built DLL>" }
```

Not name matching. It compares arity, full parameter types and base-class chains — `SetQuality(QualityCategory, ArtGenerationContext)` gaining a nullable parameter is reported, not ignored — and reads Harmony attribute targets from the attribute blob rather than guessing at strings.

```
type_info  { "version": "1.7", "type": "Verse.PawnRenderer" }
```

When a check says something is missing, this shows what actually exists: members, arity, parameter types. The usual finding is that the method survived but its signature did not.

```
check_mod  { "version": "1.7", "path": "<mod folder>" }
```

Whole-package check without building: XML `Class=` attributes, reflection strings in source, Harmony targets.

---

## "Which of my 600 mods are actually at risk on 1.7"

```
audit_mods  { "version": "1.7", "strictVersion": true }
```

Walks the version's mod folders, hashes each DLL by SHA-256, caches per DLL so a second run only re-checks what changed, and writes a CSV beside the cache.

`strictVersion: true` is the difference between a report and noise. On a dual 1.6/1.7 install without it, the audit mixed both versions together and produced 11,871 errors; with it, 561 DLLs remained and the list was actionable.

---

## "Two mods fight and the error names a type from neither"

```
diagnose  { "text": "Could not resolve cross-reference: No SomeMod.DefType named Foo" }
```

The cross-tool step. It extracts type names, checks the vanilla index, walks every mod assembly's metadata for who *defines* and who *references* each type, scans patch XML for `Class=` mentions, and returns a verdict per type:

- vanilla but overridden by a patch
- defined by a mod that is not enabled
- nothing defines it, and here are the mods that reference it

That last case is the common one, and it is the one a log can never tell you: the mod that crashed is not the mod that is wrong.

---

## "Something changed and I do not know what"

```
log_diff  { "a": "<old log>", "b": "<new log>" }
```

Returns only new, gone and changed signatures. Useful for "it worked before I added this mod" — the new signature is the answer.

```
log_watch  { "version": "1.7", "offset": 0 }
```

For a log still being written. Reads by byte offset, so repeat calls return only what is new instead of the whole file again.

---

## "I want to write a mod, not only read logs"

```text
scaffold_mod { "name": "My Tweaks", "versions": "1.7" }
```

Then generate one piece at a time; each lands in the folder layout RimWorld actually loads for that version:

```text
new_def   { "projectPath": "<mod>", "defType": "ThingDef", "defName": "MyIngot" }
new_comp  { "projectPath": "<mod>", "className": "CompMyThing" }
new_patch { "projectPath": "<mod>", "targetType": "Verse.Pawn", "method": "Tick", "kind": "postfix" }
```

`new_patch` targets by **string**, so the other assembly never has to be referenced just to write the skeleton. It then compiles and runs `api_check`, which resolves the target against the version index: `Verse.Pawn.TickNope` comes back as `harmony_missing_member` in the same call, instead of surfacing as "undefined method" only once the game is running.

```text
dev_cycle { "projectPath": "<mod>", "confirm": true }
```

Compiles, installs into that version's `Assemblies` with the old DLL backed up, and reports one verdict per stage. Add `"launch": true` to finish with a smoke run. Drop `confirm` and it only prints the plan — and a compile error stops before anything is written, so a running game never gets a half-copied DLL.

The last stage is the whole-package check, so the reply tells you whether the DLL you just installed is loadable; you do not need a separate `check_mod` call afterwards.

## "My new Def loads red because the texture is missing"

```text
new_texture { "projectPath": "<mod>", "texPath": "Things/Item/MyIngot" }
```

Writes a 128×128 placeholder PNG where the Def expects it, so the thing loads while you look for real art. It only writes placeholders; existing textures are never touched.

```text
new_xml_patch { "projectPath": "<mod>", "op": "add", "targetDef": "Steel", "xpath": "statBases/StuffEffectMultiplierArmor", "value": "<li>1.2</li>" }
```

An XML patch needs neither C# nor a rebuild: the xpath is built for you, `op` covers add / replace / insert / remove / setname, and `ifMod` wraps it as "only when that mod is present". Rules that are easy to get wrong by hand are handled: a `value` fragment missing its closing tag is repaired (and reported as `valueRepaired`), a fragment whose closing tags disagree is refused with `invalid_value_xml`, and an existing file is never overwritten — `file_exists` comes back instead.

## "My project has several csproj and the build output is wrong"

```text
build_mod { "projectPath": "<mod>/Source/Loadout/Loadout.csproj", "version": "1.7" }
```

Pointing at the `.csproj` (or passing `projectFile`) makes the build follow the project definition — only the files `<Compile>` lists, named after `<AssemblyName>`, referencing each `<HintPath>`. A directory-only build packs every `.cs` into one DLL, which in a multi-project layout means the CLI's `Program.Main` ships inside the game assembly: it compiles and is still the wrong artifact.

The reply is meant to be checked rather than trusted: `sources[]` should not contain the CLI's entry point, `assemblyName` should be what `About` expects, `references[]` should include the game's own assemblies. With several csproj in one folder and none named, the build is **refused** (`exitCode -4`, `method refused`, `refused-multiple-projects` warning) instead of choosing for you — it doesn't need to pick, it just needs to not hand you a wrong artifact.

`dev_cycle` follows the same rule:

```text
dev_cycle { "projectPath": "<mod>", "projectFile": "<mod>/Source/Loadout/Loadout.csproj", "install": true, "confirm": true }
```

`projectFile` is passed through to `build_mod`, so build, install and the check happen in one command. Afterwards read `install.assemblyName` and `install.packageId`: a filename that disagrees with the assembly name raises `assembly-name-mismatch`, which usually means the installed DLL is not this project's artifact (the directory-built one carrying `Program.Main`, for instance).