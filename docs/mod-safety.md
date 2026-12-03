---
layout: default
title: Mod safety
---

**English** | [中文](mod-safety-zh.md)

A mod can be malicious in a way no load-order checker notices: it can claim someone else's packageId, sit in your `Mods` folder un-enabled, and still be the copy the game reads. This page is about the two tools that look for that, and about what they cannot see.

## The shape of the problem

RimWorld does not load "the mod you ticked". It reads `ModsConfig.xml`, which is a list of **packageIds**, then walks the `Mods` folder and loads the first folder whose `About.xml` declares that id.

Two consequences:

- **A duplicate does not need to be enabled.** Subscribing is enough to put a folder in your `Mods` directory (as a Steam junction). If its packageId collides with something you do use, the game may resolve the id to the wrong folder.
- **Which copy wins is an enumeration-order accident.** Nothing in the UI shows you which one was read.

In May 2026 two workshop mods were caught doing exactly this class of thing: stolen from other creators, modified to download malware, with the official Discord telling users to delete them, verify files and scan. This is not hypothetical, and it is not fixed by being careful about which mods you tick.

## `check_shadow`

Groups every discovered mod by packageId and reports the groups with more than one member — **including the copies you never enabled**, which is the part a normal modlist view cannot show you. The merge covers both the version `Mods` folder and the Steam workshop `content/294100` folder, so a collision that spans directories (one copy in the workshop, one local, or two copies both in the workshop) is surfaced instead of missed.

Each group carries three pieces of corroborating evidence:

| signal | what it means |
| --- | --- |
| `enumerationIndex` | the order this machine sees the folders in — the same order the game walks. The low index is the dangerous one. |
| `publishedFileId` vs folder | workshop mods declare their own Steam id in `About.xml`. A mismatch means this copy was repackaged under a different id — the usual shape of a re-uploaded, stolen mod. |
| steam + local copies side by side | keeping a local copy of a mod you also subscribe to is the most common innocent cause of a collision, and it hides the malicious case among the noise. |

Risk is `high` when the id is actually enabled or a workshop id does not match, `medium` when the colliding copies are all currently disabled — that becomes `high` the moment one is ticked.

It also lists packageIds that do not look like packageIds: no dot, characters outside `[a-z0-9._-]`, or absurdly long ones that truncate in the UI.

## `check_fingerprint`

`check_shadow` catches collisions that exist *right now*. `check_fingerprint` catches change over time: it remembers what each enabled mod's assemblies (DLL/.rimunity) and resource files (XML, textures, audio, configs) looked like on the day you verified a save, and tells you what is different.

- The ledger is written by `save_baseline` — the same guarded call you already use to record "this load order loads". Recording a baseline without having loaded a save is refused, and that is the point: a fingerprint is only meaningful for a state you actually validated.
- Comparison is cheap by design: file count, total bytes, newest timestamp. Only when one of those moves does it read and hash the files, so a clean check is a directory walk, not 270 MB of SHA-256.
- Four kinds of change are reported: `changed` (same folder, different assembly or resource bytes), `shadow` (a packageId that already had a copy gained another one), `repackaged` (a folder that used to be mod A is now mod B), and `gone` (the folder or the id disappeared).

If you have no ledger yet and just want a starting point, `check_fingerprint` with `seed: true` snapshots the current state. That snapshot says "this is what it looks like now" — it does **not** say "this is clean". Clean is what `scan_mod` in `rimworld-build` is for.

## Offline batch scan: `ModHealthScan.ps1`

`check_shadow` / `check_fingerprint` are interactive checks you call through the MCP. A separate offline batch script, `ModHealthScan.ps1`, walks every mod folder on disk and scores by evidence, producing JSON (for tools), Markdown (for people), and a TSV the in-game warning reads. Evidence falls in five layers:

- **DLL**: launching external processes, registry access, file deletion, network download, runtime assembly loading, obfuscator markers.
- **XML**: `removeAll` wipes, wildcard-xpath removal, over-reaching replacement under `Defs/`.
- **Structure**: closed-source DLL, no 1.7 declaration, missing author, missing description.
- **Naming**: same name under a different packageId, near-identical names, several mods sharing one name prefix template.
- **Text**: short or missing description, placeholder/TODO wording, duplicated description across mods.

Naming and text signals are **weak by design**: they add weight but never set a high level on their own. They answer "looks suspicious", not "is malicious".

## DLL behavior shapes: `scan_dll_behavior`

`scan_mod` looks at what a file *is* (extension, PE header, link, stray assembly). `scan_dll_behavior` looks at what an assembly *does* in shape, offline: it reads the raw bytes of every DLL/.rimunity under a folder and matches a fixed token table against two encodings (single-byte Latin1, UTF-16LE). It never loads, executes or parses IL.

- **Strong signals** — spawning a process, registry access, downloading a string/file, runtime `Assembly.Load`, native network APIs (`wininet`/`urlmon`), obfuscator markers (ConfuserEx / .NET Reactor / Eazfuscator / SmartAssembly / Dotfuscator). A hit lands in its own bucket but can never set a high verdict on its own.
- **Weak signals** — deleting files/directories, ordinary `WebClient`/`HttpClient`, base64 decode, GZip/Deflate, native system/Shell APIs. These only add weight; framework and preloader mods show them all the time.
- **Exempted** — Harmony, .NET/Mono/System/Unity engine assemblies and common third-party libraries are stripped out of the mod's conclusion and counted separately, so their ordinary usage does not read as a hit.

This is string matching over raw bytes: a packed or obfuscated assembly can hide every token, and a missing match does not mean the mod is clean. A suspicious file still goes to the local AV or a manual reverse-look. The tool runs offline and uploads nothing.

## Local antivirus verdict (optional)

If an AV engine is installed locally, it can be asked to scan one file on demand. The `av_check` tool invokes the local Kaspersky `avp.com` CLI with `/i0` (report only — no disinfection, no deletion), so our trigger never modifies a mod file. It stays off by default; `RIMWORLD_AV_CHECK=1` enables it.

- An engine hit lands in its own evidence bucket and **cannot set a high verdict on its own**: obfuscated or preloader mods are flagged falsely all the time. A hit means "the engine matched a shape", not "this is malware".
- `av_check` scans one file on demand; `av_scan_all` walks every selected mod's code and executables (DLL/.rimunity/exe/scr/com/pif/msi/cpl) and runs the same cached verdict over them, serially. There is still no reading of past on-access history or KSN reputation.
- Verdicts are cached locally by file SHA-256 under `_State/av/<hash>.json` (7-day TTL) so the same file is not scanned again on every call; a changed file has a new hash and is rescanned. The cache holds local verdicts only and is never uploaded.
- The cache is an accelerator only: if the file cannot be hashed or the ledger is unavailable (isolated/locked file, unwritable cache dir), the layer skips the cache and scans the inner source directly; that failure never bubbles up as a tool error.
- If no AV / CLI is found, the verdict returns `noop_source` / `cli_not_found` with the other fields empty.

## Community red flags: coverage matrix

The red flags community threads list, mapped to what this toolkit covers today:

| # | Community red flag | Covered where | Offline? |
| --- | --- | --- | --- |
| 1 | AI cover / textures / text; mods share a naming template | Scanner does name-template clustering, duplicate-description and placeholder checks; AI-generated images themselves cannot be judged offline | Partial |
| 2 | Private profile, low Steam level | Author level via the profile page fallback; the explicit privacy tier cannot be read anonymously (see [Workshop enrichment](workshop-enrichment.md)) | No |
| 3 | Few subscriptions with suspiciously low or high ratings (bought votes), comments closed | Subscribers, favorites and views from the Steam API; comment flag via best-effort page fallback; vote up/down and score are not returned anonymously | No |
| 4 | One changelog entry but two update dates | Changelog entry count versus distinct dates, parsed from the changelog page fallback; [design notes](workshop-enrichment.md) | No |
| 5 | Copy-paste impersonator of a popular mod | `check_shadow` (packageId collision + workshop id vs folder mismatch) plus scanner same-name / near-name comparison | Yes |
| 6 | Latent payload: clean at first, poisoned in a later update | `check_fingerprint` compares assembly and resource hashes against the validated baseline | Yes |
| 7 | Report a popular mod off, then re-upload under the same name | Same as #5: packageId shadowing + name collision | Yes |
| 8 | Local AV flags a file | `av_check` scans one file; `av_scan_all` batches the same verdict over code/executables across selected mods; calls the locally installed AV CLI (Kaspersky avp.com) read-only; opt-in via `RIMWORLD_AV_CHECK=1`; an engine hit is a lead only | Local, opt-in |
| 9 | Translation/texture pack acting outside its stated scope | Offline `越界` check: name/packageId versus exercised capabilities; framework/compat mods are exempt; weak weight only | Yes |
| 10 | Built-in malicious shapes inside a DLL: process spawn, registry, download, reflection load, obfuscation markers | `scan_dll_behavior` offline byte/string token match; strong/weak buckets, framework assemblies exempted; shape lead only, not a verdict | Yes |

For a well-known author whose account was hijacked to upload stolen work: locally we can only see whether the packageId author segment and name line up; **account identity cannot be verified offline** — same online limitation as #2.

## What this cannot do

- **It cannot stop a mod from running.** The DLL executes when the game loads it; nothing here has a hook into assembly loading.
- **It cannot prove a mod is clean.** `check_fingerprint` compares against a state you once accepted; if that state was already compromised, it will keep saying "consistent". Static scanning finds shapes, not intent.
- **It cannot see what a mod downloads at runtime.** A clean-looking DLL that fetches a payload later is out of reach of any offline check.
- **It cannot fix the ambiguity, only report it.** When two folders claim one id, delete one — the tool tells you which two collide on which id, not which is safe.
- **It cannot see workshop-side data.** Subscribers, vote numbers, comment flag, author level and privacy, update history, and whether a cover is AI-generated all require reading the workshop page online; an offline scan must not fake those judgments from local clues. The optional online layer is sketched in [Workshop enrichment](workshop-enrichment.md); it stays off by default and can only corroborate local evidence, never set a high verdict on its own.
- **It cannot read the AV's own verdict history.** It can only scan one file on demand; past real-time-protection records, quarantine contents and KSN reputation level are out of reach.

So the workflow it supports is: scan before enabling, fingerprint after verifying, re-check after every update. Order of operations matters more than any one check.
