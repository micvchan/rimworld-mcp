---
layout: default
title: Troubleshooting
---

**English** | [中文](troubleshooting-zh.md)

# Troubleshooting

## "Cannot find the RimWorld directory"

`RIMWORLD_ROOT` isn't set, and autodetection found nothing with a `1.6` or `1.7` folder under it.

Set the environment variable, or add it to the MCP client's `env`:

```json
"env": { "RIMWORLD_ROOT": "E:\\RimWorld" }
```

Then call `config` to confirm.

## "Cannot find the Steam directory"

Autodetection only covers the usual install locations. On another drive, be explicit:

```json
"env": { "RIMWORLD_STEAM": "F:\\SteamLibrary" }
```

## The index is slow, or mods are missing from results

The index covers two places: `<RIMWORLD_ROOT>\<version>\Mods` and your local mod folder. If your mods live elsewhere, point `RIMWORLD_MODS` at them.

The index is cached and reused while mod DLLs are unchanged. Adding or updating a mod goes incremental automatically — no manual clearing.

## False "type not found"

Check whether it says `warn` or `error`:

- `warn` with another mod's prefix in the type name — usually an optional compat patch referencing a mod you don't have. Normal.
- `error` on a vanilla type you recognise — something you have installed may have replaced it. Use `type_info` to see what actually exists in the target version.
- Right arity but wrong types — that's real signature drift; the message gives you the target-version signature.

## No reference assemblies at build time

1.7 keeps its assemblies at the game root; 1.6 has them in `RimWorldWin64_Data\Managed`. If `config` shows `hasAssembly: false`, that version folder is incomplete — verify the install in Steam.

## The call just fails with "An error occurred"

The MCP client swallows exception detail. Read the server log (stderr) in the client; the full stack is there, and the first line is usually a path problem.

## The scan reports 40,000 files / 3.3 GB

Known bug in 0.2.x, fixed in 0.3.0. The numeric-only folders under `<version>\Mods\` are usually junctions into `steamapps\workshop\content\294100\<id>`; the old scan followed them and walked the entire workshop tree a second time. Directory-level reparse points are now recorded as `link` and not entered. Same machine: 40,000 files / 3.3 GB before, 36,888 files / 1.66 GB after — identical to `Get-ChildItem -Recurse -File -Force`.

## The scan flags a preloader as suspicious

Some performance mods (e.g. `QWQ.PerformanceEX`) deliberately put DLLs and executables under `Preloader\` and `Native\` — they must load before the game's own assemblies, or must sit outside `Assemblies\`. That's design, not contamination.

Don't suppress the whole `executable` category for it. Write an allow-list:

```
# <RIMWORLD_ROOT>\_State\scan_allow.txt
Preloader\FastStartPreloader
```

One path substring per line, case-insensitive, merged into every `scan_mod` call. Whatever is still visible afterwards is what you haven't vouched for.

## Blocked by security software (server / script flagged as suspicious)

Our artifacts are locally built .NET DLLs and PowerShell scripts with no code signature, so some AV products (Kaspersky included) may block or quarantine them. To let the tool run, add the following **our-own-artifact** locations to the AV's trust / exclusion list:

- Build output: the DLL / exe under the repo `src\<server>\bin\`
- Tool scripts: the `.ps1` files under `E:\RimWorldDev\Tools\`
- State directory: `<RIMWORLD_ROOT>\_State\` (scan ledger, fingerprints, cache)

Notes:

- **Do not add the mod folders themselves (`Mods`, workshop `content`) to exclusions** — those are the objects being scanned; excluding them defeats the check.
- An exclusion only keeps our own tool from being falsely killed; it does not vouch for any mod. Mods are still judged by `scan_mod` / `check_shadow` / `check_fingerprint`.
- Kaspersky: Settings → Threats and exclusions → Manage exclusions → add the locations above. Other AVs have a similar section.
- If the AV already quarantined a server DLL, restore it from quarantine before adding the exclusion, or the next build gets blocked again.

## Start over

Delete `<RIMWORLD_ROOT>\_State\`; the next call rebuilds it. Game files, mods and saves are untouched.
