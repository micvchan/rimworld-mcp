---
layout: default
title: Security model
---

**English** | [中文](security-zh.md)

# Security model

These tools read mod files on your machine and report on them. That includes files you did not write: workshop downloads, other people's releases, zips from a forum thread. So the honest question is not "is it safe" but "what exactly does it run".

## What never runs

**No mod DLL is ever loaded or executed.** Every assembly analysis — `api_check`, `check_mod`, `audit_mods`, `diagnose`, `type_info` — goes through `System.Reflection.Metadata` and `PEReader`, which read the metadata tables as bytes. There is no `Assembly.Load`, no `LoadFrom`, no `Activator.CreateInstance`, no `AssemblyLoadContext` anywhere in the three servers. A mod's static constructors, Harmony patches and `[StaticConstructorOnStartup]` classes never fire because the process never hosts them.

**No network calls at runtime.** Nothing is uploaded, there is no telemetry, and the tools work with Steam and the game closed.

**No XML entity expansion.** Mod XML is parsed with `XDocument.Load`, which on .NET 10 defaults to `DtdProcessing.Prohibit` with a null `XmlResolver`. An XXE payload in a mod's XML cannot read local files through these tools.

## What can run, and under what conditions

There is exactly one path where code from a mod can execute: `build_mod`.

A mod project may ship a `build.ps1` in its root. Historically `build_mod` ran it whenever it existed, because that is how the project installs its own output. But a workshop mod you just downloaded also has a root, and a script in it is arbitrary PowerShell.

The behaviour now:

| call | what happens |
| --- | --- |
| `build_mod` (default) | `build.ps1` is **not** run. The tool compiles with `csc` directly and returns the script's sha256, size and line count so you can see what you skipped. `method` reads `csc (build.ps1 未执行)`. |
| `build_mod` with `runProjectScript: true` | the script runs — unless it is graded `dangerous`, in which case the call returns `method: blocked`, `exitCode: -3`, and the offending lines. |
| `build_mod` with `runProjectScript: true, allowUnsafeScript: true` | the script runs even when graded dangerous. Only use this after reading the file yourself. |

Compiling with `csc` produces the same DLL. The only thing you lose is whatever post-processing the script did (copying to a versioned folder, for example) — which you can do with `install_dll`.

The other two process launches in the codebase are not driven by mod content: `csc.dll` itself, and the load-order script in `rimworld-loadout`, which is a file this toolkit ships.

## Checking a mod before you touch it

Two tools exist for this, and neither executes anything.

`scan_mod` walks a directory and lists what does not belong in a normal mod:

- executables (`.exe`, `.scr`, `.com`, `.pif`, `.msi`, `.cpl`) and scripts (`.ps1`, `.bat`, `.cmd`, `.vbs`, `.js`, `.hta`, `.lnk`, `.jar`, `.py`, `.sh`, `.reg`)
- double extensions where the last segment is executable (`portrait.jpg.exe`)
- files with no extension whose first two bytes are `MZ`
- symlinks and junctions, with their target — the scan does not follow them
- files over 32 MB, hidden or system attributes
- XML containing `<!DOCTYPE` or `<!ENTITY`
- assemblies sitting outside `Assemblies\`, where the game would not load them

It returns `verdict: clean | review | suspicious`. `clean` means nothing matched; `review` means there are things worth a look (a build script, a stray assembly); `suspicious` means an executable or a link is present.

`inspect_script` looks at a single script and grades it. Two tiers:

- **dangerous** — download-and-execute (`Invoke-WebRequest`, `DownloadString`, `curl`, `wget`), dynamic execution (`Invoke-Expression`, `Add-Type`), `-EncodedCommand`, base64 blobs over 200 characters, process/service/registry spawning, reflection loading
- **suspicious** — `Set-ExecutionPolicy`, writes toward `C:\Windows` or startup folders, credential paths, basic obfuscation

Comment lines are skipped, so `# curl is not used here` does not trip a rule. Files over 2 MB are fingerprinted but not scanned line by line.

## HTTP mode is loopback-only

The servers speak stdio by default. `serve-http.ps1` starts the same binaries with `--http <port>`, which adds a Streamable HTTP endpoint at `http://127.0.0.1:<port>/mcp` for clients that can only take a URL. Three things keep that from turning into a hole:

- **Loopback only.** The listener is bound to `127.0.0.1`, never `0.0.0.0`. Nothing on the LAN, and nothing through a forwarded port, can reach it.
- **No authentication, deliberately.** There is no token to leak, because the boundary is the socket: only processes on this machine can connect. Changing the bind address to make it reachable from another machine would hand `install_dll`, `build_mod` and `set_interop` — a write path into `Mods\` and `ModsConfig.xml` — to anyone on that network. If you genuinely need remote access, tunnel it (`ssh -L 8811:127.0.0.1:8811 ...`) rather than rebinding.
- **Same gates as stdio.** The HTTP endpoint runs the identical tool set through the same `McpInterop.VisibleTools` filter, the same backup-before-overwrite behaviour, and the same `confirm` flags on anything that writes or launches.
- **Bridged means upstream power.** `RimworldStdioBridge` adds no checks of its own: the tools on `:8814` are RimArcho's, and they edit loadouts and launch the game. Treat that port as being as sensitive as the binary it fronts, and expect the work to be done by Archo's rules, not ours.

## What this is not

It is not an antivirus, and it does not claim to recognise malware. A `clean` grade means "no known-shape pattern matched", which is very different from "safe". What it does give you is identity: the sha256 of the script, so the next time you see it you know it is the same file; and a short list of the lines that would let a script do anything at all, so reading them is a two-minute job instead of a two-thousand-line one.

A determined attacker writing a mod for RimWorld does not need `build.ps1` — they can ship a DLL that the game itself loads. These tools defend the boundary they own: **the MCP server process does not become a second, unaudited execution path for mod code.**

## Reporting

Two channels, and the choice matters:

- **A path where mod content reaches execution without the gates above, a write that escapes the expected root, or a backup that reports success but is not a copy** — report it privately through [Security → Report a vulnerability](https://github.com/micvchan/rimworld-mcp/security/advisories/new). A public issue describing how to reach execution is a how-to guide for the next mod author who wants one.
- **Anything else** — a false negative in the static check, a wrong verdict, a tool refusing to run — is an ordinary bug. Open a normal issue with the mod structure and the call you made.

Details in [SECURITY.md](https://github.com/micvchan/rimworld-mcp/blob/master/SECURITY.md).
