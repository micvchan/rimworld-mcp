# Security

## The short version

These tools read your RimWorld install and write into it. They do not talk to the network. The attack surface is the files you point them at.

## What the tools can touch

| server | reads | writes |
| --- | --- | --- |
| `rimworld-log` | log files under `_State`, the version folder, `*-SaveData` | nothing |
| `rimworld-loadout` | `ModsConfig.xml`, mod `About.xml`, `LoadFolders.xml`, save files | `ModsConfig.xml` (backed up first), `_Compat/` copies, save files (backed up first) |
| `rimworld-build` | mod source, DLLs, XML, the target version's assemblies | build output, the mod's `Assemblies/` folder, `_State` caches |

Anything that overwrites a file backs it up first, and `sort_apply` refuses to run while RimWorld is open. If a tool tells you it backed something up, the backup is next to the original with a timestamp suffix.

## Reports worth filing privately

- A path that escapes the expected root — a crafted `packageId` or `LoadFolders.xml` causing a write outside the mod directory
- A save file being rewritten in a way that loses data, including when it reports success
- A backup that is created but not actually a copy of the original

File these through **GitHub Security Advisories** on this repository (Security → Report a vulnerability) rather than a public issue. If the advisory form is unavailable to you, open a normal issue with no details and ask for a private channel.

## Not a vulnerability

- Your mod list, save names or paths appearing in tool output. The output is meant to be pasted into issue reports; redact before you do.
- A tool refusing to run because RimWorld is open. That is the safety check working.
- The static check missing a problem. That is a false negative — a normal bug, see `CONTRIBUTING.md`.

## Scope

Only the code in this repository. RimWorld itself, Harmony, and any mod you audit are out of scope, and so is anything that depends on running against a modified or pirated game install.
