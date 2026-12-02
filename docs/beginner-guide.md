---
layout: default
title: Beginner guide
---

**English** | [中文](beginner-guide-zh.md)

# Beginner guide: install and use the toolkit

This page assumes you are not a developer. It explains what the tools do, the easiest way to get them running, and what to do first. The technical build details are in [Getting started](getting-started.md).

## What you are installing

Three small programs ("MCP servers") that an AI assistant can call to help with RimWorld mod problems:

- **rimworld-log** — read the game log and say which mod causes an error.
- **rimworld-loadout** — check your mod list for duplicates, broken load order, and changed files.
- **rimworld-build** — scan a mod for suspicious files, verify references, and build mods.

Nothing runs inside RimWorld itself; these tools only read files on your disk.

## Before you start

- Windows, with RimWorld 1.6 and/or 1.7 installed legitimately.
- The .NET 10 SDK installed (the build step needs the SDK; a runtime alone is not enough).
- Your RimWorld folders sit under one root, for example `E:\RimWorld`, with `1.6` / `1.7` inside it.
- An AI client that supports MCP — the assistant you talk to can connect to these servers.

## Easiest route: let the AI do it

If your AI client supports MCP, you can hand it the setup instead of typing commands yourself:

1. Clone this repository where you want it to live.
2. Ask the assistant to:
   - build the three servers from `src/`,
   - copy `config/mcp.example.json` into the client config and fix the paths,
   - call the `config` tool on `rimworld-build` and read back the result.
3. Check the self-check: every `exists` should be `true`. If a path is wrong, tell the assistant the correct Steam or RimWorld folder and let it update the config.

You can paste the example config and this sentence:

> Build the three RimWorld MCP servers, wire them into my client config, and run the `config` self-check. Report any path that does not exist.

## Manual route (short version)

1. Clone the repository:

   ```powershell
   git clone https://github.com/micvchan/rimworld-mcp
   ```

2. In the repo folder, build the three servers:

   ```powershell
   dotnet build -c Release src/RimworldLogMCP
   dotnet build -c Release src/RimworldLoadoutMCP
   dotnet build -c Release src/RimworldBuildMCP
   ```

3. Copy `config/mcp.example.json` into your MCP client config. Replace `<仓库路径>` with the actual repo path, and set `RIMWORLD_ROOT` (and `RIMWORLD_STEAM` if Steam is not in the default place).
4. Restart the client, then call `config` on `rimworld-build`.

## What to do first

- **Before enabling an unknown mod:** do not tick it yet. Run `check_shadow` (loadout) to look for collisions or repackaged copies, then `scan_mod` (build) for suspicious files. Only enable after that looks clean.
- **After a verified save:** run `save_baseline` so later updates can be compared against a state you know loaded.
- **After every mod update:** run `check_fingerprint` to see whether files changed since the baseline.
- **When the game floods with errors:** `list_logs` → `log_summary` → read `byMod` to see who is responsible.

## If something does not work

- Paths not found: the `config` tool lists every resolved path; fix `RIMWORLD_ROOT` / `RIMWORLD_STEAM` there.
- A mod looks suspicious: [Mod safety](mod-safety.md) explains what the checks can and cannot see.
- More commands and examples: [Cookbook](cookbook.md), [Troubleshooting](troubleshooting.md).

## Privacy note

Everything runs locally. No network calls, nothing uploaded. Caches live under `<RIMWORLD_ROOT>\_State\` and can be deleted any time.
