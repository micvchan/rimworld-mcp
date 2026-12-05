---
layout: default
title: Getting started
---

**English** | [中文](getting-started-zh.md)

# Getting started

> New here, or not a developer? Start with the [Beginner guide](beginner-guide.md): prerequisites, letting the AI set up the servers, and what to run first.

## 0. Fast path: one exe, no .NET install

The servers are plain MCP stdio programs. There is no window, no tray icon and no button — the only way to "open" them is from an MCP client, which is why the first question after unzipping is always *where do I click*.

`publish.ps1` produces a self-contained build: four single files (three servers plus the stdio→HTTP bridge), ~37 MB each, with the runtime baked in. `doctor` then tells you whether the thing you unzipped can see your install.

1. Get the zip — a release asset, or build it yourself: `pwsh -File publish.ps1` (writes `dist/tools-<date>-win-x64/` plus a zip and `SHA256SUMS.txt`). Unzip somewhere short and space-free.
2. Set `RIMWORLD_ROOT` to the folder that *contains* `1.7\` (not `1.7\` itself).
3. Point your MCP client at the exe. If you would rather not hand-write that block, the loadout server's `emit_client_config` prints the `mcpServers` JSON with the exe paths already filled in.
4. Ask the AI to run `doctor`. It reports: where the root resolved to, whether `1.7\Data` and `Mods` exist, how many mods were recognised and from which source, saves and log found (and which log `suspect` will read), whether the cache directory is writable, and whether the exe is the self-contained build or a framework-dependent one.

`doctor` is also the first thing to run when something looks wrong: it answers "is my path right?" in under a second, before any other tool spends ten seconds scanning. Measured on this install: 84 ms from source, 1.06 s cold from the single-file build (self-extraction on first run).

The rest of this page is the from-source path, if you want to build it yourself.
## 1. Check the directory layout

The tools assume your install looks like this:

```
E:\RimWorld\
├── 1.6\
│   ├── RimWorldWin64_Data\Managed\   ← 1.6 reference assemblies live here
│   └── Mods\
├── 1.7\
│   ├── Assembly-CSharp.dll           ← 1.7 keeps assemblies at the root
│   ├── UnityStubs.dll
│   └── Mods\
└── _State\                           ← cache the tools create; delete any time
```

If yours looks different, point `RIMWORLD_ROOT` at it — it only needs a `1.6` or `1.7` folder underneath.

## 2. Build

```powershell
dotnet build -c Release src/RimworldLogMCP
dotnet build -c Release src/RimworldLoadoutMCP
dotnet build -c Release src/RimworldBuildMCP
```

All four are standalone `net10.0` console apps; output lands in each project's `bin\Release\net10.0\`.

## 3. Configure

Copy `config/mcp.example.json`, edit the paths and `RIMWORLD_ROOT`, and paste it into your MCP client config.

On Windows, prefer `dotnet xxx.dll` over the `.exe`: an exe pinned to an older runtime stops working after a .NET upgrade, a dll does not.

### HTTP mode: clients that only let you paste a URL

stdio assumes the client can spawn a process and own its stdin/stdout. Some clients don't — they show a dialog with a name, a transport type and a URL (Doubao's custom connectors work this way). The same binaries handle that too:

```powershell
pwsh -File serve-http.ps1            # starts all three, waits until /health answers
pwsh -File serve-http.ps1 -Action status
pwsh -File serve-http.ps1 -Action stop
```

| service | endpoint |
| --- | --- |
| rimworld-build | `http://127.0.0.1:8811/mcp` |
| rimworld-loadout | `http://127.0.0.1:8812/mcp` |
| rimworld-log | `http://127.0.0.1:8813/mcp` |
| rimarcho | `http://127.0.0.1:8814/mcp` |

RimArcho only speaks stdio (`archo mcp`), so that last row goes through `RimworldStdioBridge`: it starts `archo mcp` as a child, mirrors its `tools/list` verbatim (30 core tools), and forwards every call. `-ArchoDir` points the script at a different install; to get Archo's 49 tools instead of 30, add `--tools all` to that entry's `Extra` in the script. Nothing is rewritten in between — if a tool's description or schema is wrong, it is wrong in Archo, not here.

Fill in the dialog with transport **HTTP**, the URL above, and no custom headers. Points worth knowing before you do:

- It is the same tool set, not a reduced one: `tools/list` over HTTP returns the same 23 / 25 / 6 tools stdio does.
- `/health` answers `ok <server> <version>` — paste it into a browser to confirm the port is the server you think it is, without a full handshake.
- Only `127.0.0.1` is bound, and there is no token. That is the security model, not an oversight — see [Security](security.md).
- A source build is framework-dependent `net10.0`, so `serve-http.ps1` sets `DOTNET_ROOT` to the SDK that carries the ASP.NET Core 10 runtime. A `dist` build is self-contained and needs nothing.
- The platforms differ per client, not per tool: one client cannot see a tool another client added to `ModsConfig.xml` mid-session — restart the server (`-Action restart`) after changing config.
- Autostart is a Windows scheduled task named **`RimWorld MCP HTTP`** (trigger: at logon, runs the script above, hidden). `Start-ScheduledTask -TaskName 'RimWorld MCP HTTP'` starts it by hand; `Unregister-ScheduledTask -TaskName 'RimWorld MCP HTTP'` removes it. The script itself is PowerShell 5.1-compatible, so the task does not depend on a separately installed `pwsh`.

## 4. Self-check

Call the `config` tool on `rimworld-build`. Output looks like:

```json
{
  "root": "E:\\RimWorld",
  "steam": "E:\\Steam",
  "localMods": { "path": "E:\\Steam\\steamapps\\common\\RimWorld\\Mods", "exists": true },
  "versions": [
    { "version": "1.7", "hasMods": true, "hasAssembly": true }
  ]
}
```

Every `exists` true means the wiring is right.

## 5. The first run is slow

`check_mod` builds a type index over every mod DLL on first use — a few seconds to half a minute on a few hundred mods. After that it's cache hits, milliseconds. The index lives under `_State`; delete it and it rebuilds.

## 6. Typical use

**Reading logs:** `list_logs` to pick the file, then `log_summary`, then look at `byMod` to see who's flooding.

**Verifying a change:** save a `log_summary` before, restart and reproduce, then `log_diff` — only new errors come back.

**Build and check:** `list_projects` shows which source is newer than its DLL, `build_mod` compiles, `api_check` verifies, `install_dll` installs.

**Bulk upgrade risk:** run `api_check` per suspicious DLL; the distribution in `byCode` tells you immediately whether you're missing a type, a member, or a signature.
