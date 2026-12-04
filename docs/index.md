---
layout: default
title: RimWorld MCP Toolkit
---

**English** | [中文](index-zh.md)

Three standalone [MCP](https://modelcontextprotocol.io) servers that turn the slowest parts of RimWorld mod troubleshooting into tool calls.

Built for a concrete situation: several hundred mods, RimWorld 1.6 and 1.7 installed side by side, one broken type flooding the log with thousands of lines, and every config change costing a game launch to verify.

**Unofficial.** Not affiliated with Ludeon Studios. You need your own legitimate copy of RimWorld.

## Start here

| | |
| --- | --- |
| **[Install and connect](getting-started.md)** | build, wire into your MCP client, verify paths with `config` |
| **[Beginner guide](beginner-guide.md)** | non-developer walkthrough: prerequisites, let the AI set it up, what to run first |
| **[Troubleshooting](troubleshooting.md)** | it cannot find my install, nothing is attributed, the save broke |
| **[Cookbook](cookbook.md)** | real tasks, the exact calls, what the output means |
| **[Compatibility layer](compatibility-layer.md)** | how 1.6 mods run on 1.7 and old saves keep loading |
| **[1.6 → 1.7 upgrade runbook](upgrade-runbook.md)** | the actual order: dual installs, risk grading, port copies, save upgrade, smoke acceptance, author review |
| **[Compatible mods](compat-mods.md)** | by category: save encoding, patch frameworks, preloaders — and which tool handles each |
| **[External tools](external-tools.md)** | RimArcho, the workshop, decompilers — who overwrites whose files, in what order |
| **[Pairing with RimworldDataServer](rimworlddataserver.md)** | what the data side owns, what this side owns, and the handoff between them |
| **[Automated test loop](testing.md)** | starting the game, reading the log delta, `pass` / `warn` / `fail_fast` — and which part is still manual |
| **[Runtime errata](runtime-errata.md)** | 628 mods on 1.7 measured twice: the Vulkan fallback ratchet, 244 load-time errors that are not crashes, and the patch target that silently does nothing |
| **[Mod safety](mod-safety.md)** | packageId collisions that hide a stolen mod, and a fingerprint ledger that notices when a DLL changes |
| **[Workshop enrichment](workshop-enrichment.md)** | optional online layer: Steam API votes/subscribers plus a local per-id cache; author level and update history still uncovered — off by default |
| **[Security model](security.md)** | what these tools execute, what they never execute, and how to check a mod before you run it |
| **[FAQ](faq.md)** | what it does not do, and why |

## The three servers

| server | tools | what it is for |
| --- | --- | --- |
| `rimworld-log` | 5 | a 100k-line log collapsed into attributable error signatures, each naming the mod behind it |
| `rimworld-loadout` | 25 | mod list, load-order health, packageId collision and content-change checks, dry-run sorting, save-vs-config matching, porting 1.6 mods to 1.7, save encoding |
| `rimworld-build` | 16 | building mods, static API verification, batch audit, cross-tool attribution, suspicious-file and script scanning, game launch / smoke test, mod scaffolding |

They are independent. Install only what you need — they share path conventions and the same `_State` cache directory.

## The idea in one example

A log reports `Could not load type 'Verse.PawnRenderer' from assembly 'Assembly-CSharp'`. On a 627-mod install, reading the log tells you nothing about which mod to turn off.

`diagnose` takes that signature, checks the vanilla index for 1.7, walks every mod assembly's metadata to find who *references* the type, and hands back a verdict: vanilla but overridden here, defined by a mod that is not enabled, or nothing defines it and here are the eleven mods that reference it. That is a decision you can act on, instead of a file you have to read.

## Everything runs locally

No network calls at runtime, nothing uploaded, no telemetry. Caches live under `<RIMWORLD_ROOT>\_State\` and can be deleted at any time; they rebuild on the next run.

## Source and releases

- Code, full README (English and 中文): [github.com/micvchan/rimworld-mcp](https://github.com/micvchan/rimworld-mcp)
- Prebuilt binaries: none published yet — build from source as described in [CONTRIBUTING](https://github.com/micvchan/rimworld-mcp/blob/master/CONTRIBUTING.md#releasing). The [releases](https://github.com/micvchan/rimworld-mcp/releases) page fills up one version at a time, and only when a version is worth downloading.
- Questions and half-working setups: [discussions](https://github.com/micvchan/rimworld-mcp/discussions)
- Bugs: [issues](https://github.com/micvchan/rimworld-mcp/issues)

MIT licensed. Author: micvchan.
