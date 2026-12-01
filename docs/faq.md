---
layout: default
title: FAQ
---

**English** | [中文](faq-zh.md)

# FAQ

## Does it need the game running?

No. Everything is static analysis — reading files, parsing metadata, rewriting XML. Nothing attaches to the process, reads memory, or needs the game open.

The one interaction with a running game is a refusal: `sort_apply` will not write `ModsConfig.xml` while RimWorld is open, because the game holds it in memory and overwrites it on exit.

## Does it send anything anywhere?

No. No network calls at runtime, no telemetry, no update check. Caches go under `<RIMWORLD_ROOT>\_State\` and you can delete that folder whenever you like.

## Will it work on Linux or macOS?

Not currently. Path resolution assumes the Windows Steam layout (`steamapps\workshop\content\294100\...`) and the game's install structure. The analysis itself is portable; the discovery is not.

## Does `compat_pack` guarantee the mod works?

No, and it does not claim to. Grading comes from a metadata check: `dll_clean` means every type and member the DLL references still exists in the target version. A DLL can pass that and still misbehave at runtime — behaviour is not metadata.

That is why `includeDllClean` is opt-in rather than the default.

## Why is some of the output in Chinese?

The human-readable `message` and `verdict` strings are Chinese; the author's working language. Every key, code and enum value is English, because tooling parses those. If the prose bothers you, it is a clean translation job and a PR is welcome — the split is deliberate so translating prose cannot break a parser.

## Why does the audit skip so many DLLs?

Because they belong to a different version. On a dual 1.6/1.7 install, `strictVersion: true` filters by path. Without it the two versions get mixed and the report is worthless — 11,871 errors instead of 561 real ones.

If you genuinely want everything, set `strictVersion: false` and read it as a completeness sweep, not a work list.

## Why does the save still complain after `save_upgrade`?

`save_upgrade` fixes two things: `gameVersion`, and legacy `packageId`s inside `modIds`. It does not synthesise placeholder Defs for content the new version dropped.

A save referencing a Def that no longer exists anywhere still needs a decision about what that thing should become — a different Def, a stub, or nothing. That is not a mechanical rewrite, and guessing it would silently change your colony.

## Can it tell me whether a mod is balanced, fun, or compatible in spirit?

No. It checks whether code can bind and whether references resolve. Everything past that is a person's judgement.

## Why not just bundle the DLLs it needs?

Because redistributing RimWorld's assemblies or other people's mod code is not something this project is willing to do. You supply your own legitimate copy; the toolkit reads it.

## Something is reported as an error but the mod runs fine

That is a false positive and worth reporting — open an issue with the DLL and the call. Severity is deliberately conservative: XML referencing a type from a mod you do not own is `warn`, not `error`, precisely because it needs a human call.

## Something runs fine but nothing warns me

That is a false negative, and it is the more valuable bug. A check that stays silent on a real problem is worse than one that shouts about nothing, because you stop looking.

## Can I use this on a mod I am about to publish?

Yes — `check_mod` and `api_check` are the point. Run them against the target version before you ship, and `audit_mods` after a game update to see what broke across everything you maintain.

## Is this affiliated with Ludeon?

No. Unofficial, unaffiliated, MIT licensed.
