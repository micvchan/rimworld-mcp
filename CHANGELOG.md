# Changelog

All notable changes to this project. Dates are ISO. Versions follow [SemVer](https://semver.org/): the tool *names* and *argument names* are the public API, and breaking either one bumps the major.

**A published release page is immutable; this file is not.** Once a version is out, its body and its asset stay as they were — re-uploading an asset is exactly how v0.3.0 ended up shipping a build that never came from its tag. So a mistake found after publication is fixed *here*: appended to that version's entry, marked `Archive note`. Versions older than the two most recent are folded into the collapsible block near the end, which keeps the current ones readable without deleting history.

A version line can still be **withdrawn** — every page from the first day was deleted on 2026-12-01, tags kept, because four versions cut in six hours describe an evening of packaging rather than four things worth downloading. Withdrawal decides whether a page exists at all; it is not a licence to rewrite one that stays.

### Changed — the day-one release pages were withdrawn

0.1.0 through 0.4.0 were published on 2026-12-01 between 06:34 and 13:05. All four release pages were deleted the same day; the tags remain, so `compare` links and `git log` still resolve, and the four archives are kept offline with the digests recorded here:

- `0.1.0` — 2,283,218 B, `sha256:6bee1668…`
- `0.2.0` — 2,300,360 B, `sha256:7443119d…`
- `0.3.0` — 2,305,635 B, `sha256:f2409f9d…` (the master-built one; see its entry below)
- `0.4.0` — 2,355,887 B, `sha256:f5a7bb02…`

Nothing is published until there is a build worth someone's download, and the decision to publish is the maintainer's, not a side effect of merging. The next version number is picked when that build exists — not inherited from a schedule.


## [Unreleased]

### Fixed — `dev_cycle` understands the project too, and a build that misses it is now refused

0.7.0 fixed `build_mod` and left `dev_cycle` behind: it had no `projectFile` argument and never descended into `Source\` looking for a csproj, so a mod root went straight to the directory build and the result was installed without a word — 123,392 B, `asmName=MicvChanLoadout`, 92 types, `Program` and `SelfTest` inside, where the right artifact was 101,888 B and 85 types. That is the worst shape a failure takes: the compile is clean, the health check passes, and only the game is wrong.

- **`dev_cycle` passes `projectFile` through** (a `.csproj` as `projectPath` works the same way), so one command builds, installs and checks. The `build` node now carries `projectFile` / `assemblyName` / `sourceCount` / `buildWarnings` / `note`, which tells you whether the project definition or the directory scan produced the DLL before anything is installed.
- **Several projects and none named means refusal, not a guess**: `build_mod` and `dev_cycle` return `exitCode -4` / `method refused` / a `refused-multiple-projects` warning, with `note` explaining why (when shared sources are `Include`d by several projects, the CLI's `Main` rides into the game assembly) and how to fix it (pass the `.csproj` you mean). `dev_cycle` stops at the build and installs nothing. Mods with a single csproj are unaffected.
- **The install now states its provenance**: `dev_cycle`'s `install` node reports `assemblyName` and `packageId`, and raises `assembly-name-mismatch` when the file name and the metadata disagree.
- `build_mod`'s `refused` gets its own hint instead of sharing the generic "fix the CS errors" line.

Measured on the loadout (1.7): `dev_cycle` without `projectFile` → `method: refused`, `refused-multiple-projects`, nothing installed; with `Loadout.csproj` → 18 sources, `assemblyName: Loadout`, 101,888 B installed, `packageId: micvchan.loadout`, no mismatch, `checkMod` clean. An `extraRefs` path that does not exist → `missing-refs` warning and the compile still succeeds. The no-csproj regression (`DevProbePatch`) still takes the directory path: one source, 241 references.

### Fixed — installs now trim their own old backups (newest 3 kept)

Every `install_dll` / `dev_cycle` run leaves a `<name>.dll.bak_yyyyMMdd_HHmmss` in `Assemblies` and nothing ever removed them: a few dozen installs later, "roll back to which one" is a guess against timestamps. The install now prunes as it goes, keeping the newest 3.

- New `Services/BackupPruner.cs`, matching only backups of **the DLL just installed** (`^<name>\.dll\.bak_\d{8}_\d{6}$`): other DLLs' backups in the same folder, hand-renamed `.bak` files and `deps.json` are untouched.
- Ordering uses the timestamp **in the file name**, not `LastWriteTime` — copying a file refreshes the write time, while the name records when the backup was taken.
- The reply reports `prunedBackups` / `keptBackups`, so what went and what stayed is stated rather than implied. A failed delete does not throw (the install already succeeded); it raises `prune-failed` / `pruneWarning`. The keep-count of 3 matches the default in `MicvChanLoadout\Tools\prune-backups.ps1`, so whether that script still runs makes no difference to correctness.

Measured on the loadout (1.7): three installs in a row took the backup count 2 → 4 → trimmed to 3, `prunedBackups` naming the removed `Loadout.dll.bak_…` each time, ending at `3 .bak_ files + the current DLL` with `Loadout.deps.json` intact; `dev_cycle` goes through the same path and prunes too.

## [0.7.0] — 2026-12-05

> **Archive note**: this version's "several csproj and none named → `multiple-projects` warning plus the old directory behaviour" was superseded by 0.7.1: it is now refused outright (`exitCode -4` / `method refused`). The directory-built artifact loads and passes the health check while carrying the CLI's `Main` into the game assembly — a silent wrong result, not something to keep.

### Fixed — `build_mod` understands `.csproj`, so a multi-project layout no longer builds the wrong artifact

It used to look only at directories: every `.cs` under `Source` became one DLL, named after the mod folder. In a four-project layout (the game assembly, a CLI, and two shared libraries that both sides `Include`), that rule packs `Program.Main` and the whole self-check suite into the game assembly — it compiles, but what lands in the game is wrong. The name came out as `MicvChanLoadout.dll` too, while `About` asks for `Loadout.dll`.

- **Build from the project definition**: a new `projectFile` argument, and a `.csproj` passed as `projectPath` is accepted directly. It reads `<Compile Include/Remove>` (relative globs like `..\Other\*.cs` included), `<AssemblyName>`, and `<Reference>/<HintPath>` (`$(GameDir)` is expanded to this run's real game directory; any other MSBuild property only raises a warning rather than being guessed). Projects with no `<Compile>` and `EnableDefaultCompileItems != false` fall back to the recursive directory scan, so old projects need no change.
- **Several csproj and none named**: a `multiple-projects` warning plus the old directory behaviour, with "the artifact is wrong this way" said in the reply instead of picking one for you.
- **The reply is checkable**: `assemblyName` / `projectFile` / `sources[]` (relative to the mod root) / `references[]` / `buildWarnings[]`, so no separate IL script is needed.
- **References are no longer a dozen hard-coded file names**: the full .NET reference set comes first (`packs\Microsoft.NETCore.App.Ref\<ver>\ref\net*`, falling back to `shared\Microsoft.NETCore.App\<ver>`, newest version), then the game's own `Assembly-CSharp` / `UnityStubs` and friends override by file name. `using System.Text.Json` used to be CS0234 and took rounds of `extraRefs` to add implementation assemblies like `System.Private.Xml.Linq`.
- **A wrong `extraRefs` path is no longer silent**: it raises `missing-refs` — a failed scan is not a clean scan.

Measured on the loadout's `Loadout.csproj` (1.7): 18 sources (6 of its own, 8 from `Loadout.Sort`, 4 from `Loadout.Publish`, and not one from `Loadout.Cli`), `assemblyName: Loadout`, 241 references, `exitCode: 0`, and the artifact references exactly `Assembly-CSharp` / `UnityStubs` / `com.rlabrecque.steamworks.net` / `0Harmony` / `System.Text.Json` / `System.Private.Xml.Linq`. The no-csproj regression (`MicvChan17Compat`) and the two-csproj directory case were both run as well.

Two self-inflicted detours are worth recording: referencing every `*.dll` in the game root fed `zlib.dll` and `steam_api64.dll` to csc, which answered `error CS0009: PE image does not contain managed metadata` for all 270 references — it now checks the PE header and takes only assemblies with metadata. And the ref pack really lives at `<ver>\ref\net10.0`; scanning `<ver>` finds only `analyzers` / `data`, falls back to the shared runtime directory, and drags `coreclr.dll` / `clrjit.dll` in as references.

### Added — `new_xml_patch` and `new_texture`: content without writing C#

`new_xml_patch` writes an XML `PatchOperation` (add / replace / insert / remove / setname), builds the xpath for you, optionally wraps it in `ifMod` as "only when that mod is present", and leaves an existing file alone. An unclosed `value` fragment (`<li>Manufactured`) used to produce `<li>Manufactured</value>` — invalid XML that fails patch loading outright; it is now parsed first, repaired by tag stack when only closings are missing, re-validated, and reported as `valueRepaired: true`. Closing tags that disagree (`<li>A</b>`) return `invalid_value_xml`.

`new_texture` writes a 128×128 placeholder PNG at `Textures/<texPath>.png` so a new Def loads. It only generates placeholders and never edits existing textures — it coexists with RimArcho's `manage_textures`, and `interop_status` states that split.

### Changed — `dev_cycle` checks the install, `install_dll` knows "this is not that mod's DLL"

- `dev_cycle` now runs the whole-package check after installing (same implementation as `check_mod`); any error sets `ok` false and gives the next step, so the check is no longer a separate call.
- `install_dll` reads the DLL's `AssemblyName` and warns `assembly-name-mismatch` when it differs from the file name. It does **not** compare against packageId: packageId and assembly name are not one-to-one (`micvchan.loadout` vs `Loadout`), so that comparison would fire every day for nothing. `About.xml`'s packageId is only shown.
- `interop_status` grew from ten capabilities to thirteen: "runtime control" now lists `game_status` / `game_launch` / `game_stop` / `smoke_test`, and three rows were added for dev scaffolding, XML patch generation and texture placeholders, so the new tools are no longer unclaimed land.
- csc error counting now matches `error CS\d{4}` itself: localised output omits the `file : ` prefix, and the old rule counted 270 `error CS0009` lines as zero — `ok: false` next to `errors: 0`, contradicting itself.

### Added — a stdio→HTTP bridge, so RimArcho can sit beside the other three

RimArcho ships one transport: `archo mcp`, stdio. A URL-only client cannot use that, and forking a second MCP server to wrap it would have meant re-declaring tools that Archo already declares. `RimworldStdioBridge` instead starts the downstream binary as a child, connects as an MCP client, and mirrors each `tools/list` entry verbatim — same name, description and `inputSchema` — forwarding arguments and results unchanged. Measured against `archo.exe mcp` (1.1.7): 30 tools listed on `:8814`, `guide` returning its 1,476-character topic index through the bridge.

A downstream failure is returned as a tool result (`isError: true`) rather than a 500, so the client sees "this tool failed, because…" instead of a broken transport. Archo's own 49-tool mode is one flag away: add `--tools all` to the `archo` entry's `Extra` in `serve-http.ps1`.

0.7.0 is the first release that ships the exe. Until now it existed only in the source tree: `publish.ps1` knew about it, `.github/workflows/release.yml` did not, so a download was missing a feature the changelog described. All three CI steps (build, merge, self-contained) now include it; `ModelContextProtocol.*` measures identical to the servers' copies, so the merge step has nothing to conflict over.

### Added — the same exe can also be an HTTP server, for clients that only take a URL

stdio asks the client to spawn a process and own its stdin/stdout. Not every client will: Doubao's custom-connector dialog is a name, a transport type, a URL and a headers box, and nothing else. All three binaries now accept `--http <port>` and serve Streamable HTTP at `http://127.0.0.1:<port>/mcp` over the same tool set. Measured over the wire: `initialize` returns `serverInfo.title`, `tools/list` returns the same 25 / 25 / 6 tools as stdio, and a `config` call comes back with `ok: true` and the same payload.

`serve-http.ps1` starts, stops and reports all three (`-Action status` asks each `/health`), blocks until the port actually answers, and picks whichever binary is newer — the self-contained `dist` build or the source `bin\Release` one — so editing code cannot silently keep an old server running.

Bound to loopback only, no token. The tools behind that socket compile code, install a DLL into `Mods\` and rewrite `ModsConfig.xml`; the boundary is the machine, not a header. stdio is unchanged and remains the default; `--http` is the only new switch.

### Added — the dev loop is one call, and Def / Comp / patch skeletons can be generated

Diagnosis had five tools; writing a mod had `scaffold_mod` and then a three-call choreography after every edit. Four tools now cover the writing half:

- **`dev_cycle`** — `build_mod` → `install_dll` → optional `smoke_test` in a single call, one verdict per stage. Without `confirm` it only returns the plan; a compile failure returns before any file is touched, so the DLL of a running instance is never half-written. On a scratch mod: 398 ms compile, `install.missing: 0`, old DLL backed up when one existed.
- **`new_def`** — ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef into that version's `Defs/`, with a `Languages/English/DefInjected/<DefType>/` entry so the label is translatable from the start. It also returns the exact texture path a ThingDef expects: a missing PNG fails at load, not at compile.
- **`new_comp`** — `CompXxx : ThingComp` plus `CompProperties_Xxx`, a `Docs/<Comp>.md` holding the `<comps>` snippet to paste into a ThingDef, and a compile + API check.
- **`new_patch`** — prefix / postfix / transpiler generated against a **string** target, so the other assembly never has to be referenced just to write the skeleton. It then builds and runs the same target resolution `api_check` uses: `Verse.Pawn.TickNope` comes back as `harmony_missing_member` in that same call instead of an "undefined method" at runtime.

All four refuse a mod directory that does not exist and skip existing files unless `overwrite` is set. The cookbook gained a matching recipe in both languages.

### Fixed — the owner no longer goes missing when a mod prints its own tag

- Mods that write `[TeamBuilders] PatchAll warning: …` with no timestamp lost that tag: `StripLogPrefix` eats one leading `[Tag]` before the Harmony parser sees the line, so the group came out with an empty owner (the 1.6 sample did exactly this). The tag is now read off the raw line first, innermost wins, and the stack-frame fallback only runs when there is no tag at all.
- `harmonySkipped` is reported on its own. `counts.harmonyFailures` no longer mixes in entries a compat fix already skips, and the `log` section keeps them out of `top` as well, so the headline and the rows agree.
- `full_check`'s `log` section now attributes what it can: install-time and type-load failures are matched to enabled mods by assembly file name, then by mod name / folder. One call answers "whose" instead of pointing at `suspect`; cost went from ~0.8 s to ~1.2 s.
### Added — `suspect` names the patch that failed while being installed, and `full_check` now reads the log

Only `Error during patching X :: Sig with: …` used to count as an install failure. Harmony's own `HarmonyException: Patching exception in method …` was invisible — its stack is all `0Harmony` and CLR frames, so "who patched this method" has nothing to bite on, even though the log line already names the patch class and the target.

- **`harmonyFailures[]`** — four shapes, four kinds: `il-invalid` (`InvalidProgramException: … stack underflow`, the method body was written wrong), `binding` (`Unrelated classes cannot describe the same non-null object`, `__instance` declared as the wrong type), `target-undefined` (`Undefined target method` / `TargetMethod()` returning null) and `patching` (the rest). Each entry carries `target`, `patch` (class.method), `owner`, `reason`, `mod` and `enabled`.
- **Attribution starts from the full name the log names**: the patch class first, then the wrapping class that threw (static constructor / mod class), then the mod's own `[tag]`. When the assembly name does not match the namespace, the patch class's short name is searched in the DLLs — but only a DLL that actually **defines** that type counts (`HasType`); mods that merely mention the name land in `mentionedBy` and are not blamed. When a line carries several prefixes (`[Verse] [TeamBuilders] …`) the innermost tag wins; when there is no tag at all, the namespace of the top frame (`at TeamBuild.Mod_TeamBuild..ctor`) stands in for it.
- **JSON-lines logs such as `ArchoMonitor.log` are flattened first**: the whole exception chain sits in `message` with escaped `\r\n`, so without flattening only the first line is visible — no `--->` cause, no patch class. Flattening applies to JSON lines only; plain-text logs take the original path.
- **"Old patch class skipped" notices copied into the log by compat-fix mods are tagged `skipped`**, and feed neither the hints nor the verdict.
- **`full_check` gains a `log` section** (`includeLog`, default true, ~0.6 s): error count, type-load failure groups, install-time failure groups, plus up to `top` entries. A log older than two days is reported as `info` only (`stale`), since it describes the previous launch rather than the current mod set.

Measured locally (`ArchoMonitor.log`, 635 errors): three install-time failures — our own `MicvChan17Compat.Patch_VelTranspilerSkip.TargetMethod()` returning null (attributed to *[MICVCHAN] 1.7 兼容修复*), *Team Builders*' `method null`, and a *RigorMortis* legacy patch class that the compat fix already skips. `Player.log.try10` went from three groups to four (Team Builders now recognised) at 3.2–3.3 s, unchanged from before; the 6,388-error 1.6 log runs in 2.1 s.

### Added — `scan_dll_behavior` reports offline DLL behavior shapes

- New build-MCP tool walks every DLL/.rimunity under a folder and matches process spawn, registry access, network download, reflection load, native network APIs and obfuscator markers against the raw bytes (Latin1 + UTF-16LE string matching). It does not load, execute or parse IL.
- Strong signals land in their own bucket; weak signals only add weight. Harmony, engine and common third-party assemblies are exempted and counted separately.
- Hits are shape leads, not a verdict: packing/obfuscation hides tokens, and a clean match does not prove a mod is safe. The tool runs offline and uploads nothing; suspect files still go to local AV or manual review.

### Added — runtime script scan, IOC extraction, and a local known-bad ledger

- New `scan_mod_scripts` applies the shared script rule set to every runtime script in a folder (`.ps1`/`.bat`/`.cmd`/`.vbs`/`.js`/`.py`/`.sh`/`.reg`…). Text-only; it never executes a script.
- New `extract_ioc` pulls URLs, bare IPv4, Telegram links/bot endpoints and Discord/Slack webhooks out of assemblies and scripts by offline regex. Webhook/Telegram/bare-IP shapes surface first; benign hosts are marked and pushed back; no reputation lookup.
- Local `_State/known-bad.json` ledger (SHA-256 / workshop id / packageId, human-curated) tags matches: `scan_dll_behavior` by file hash, `check_shadow` by packageId and workshop id. It stays on this machine — never committed or uploaded; a missing or unreadable ledger degrades to an empty list and never blocks a scan.
- All three stay offline and upload nothing; every hit remains a lead, not a verdict.

### Changed — expand offline shape coverage and tighten script/IOC false positives

- `scan_dll_behavior` adds packer/obfuscator markers (UPX / Themida / VMProtect / ASProtect / MPRESS / PECompact / Enigma, Confuser variant, Babel), native process/download/injection APIs (`CreateProcess`, `URLDownloadToFile`, `WinHttpOpen`/`WinHttpConnect`, `CreateRemoteThread`, `WriteProcessMemory`), and a verified second-MZ/PE embedded-image check; extra native memory/socket/crypto APIs (`VirtualAlloc`, `WSAStartup`, `socket`, `connect`, `CryptEncrypt`) are weak signals only.
- Embedded-image detection re-checks the second `MZ` against a `PE\0\0` signature at its `e_lfanew`, so a stray byte pair in padding or resources no longer reads as an embedded executable.
- `scan_mod_scripts` adds Python/shell execution and download tokens (`os.system`, `subprocess`, `__import__`, `urllib`, `requests`, a shell piped to `bash`/`sh`/`cmd`/PowerShell), dynamic `eval`/`exec`/`compile`, base64 decode and shell `source`; comment lines (`#`, `//`, `::`, `'`, `REM`) are skipped before matching.
- `extract_ioc` marks an IP sitting next to version metadata (`AssemblyVersion`/`FileVersion`) as `benign`; version words are matched after stripping UTF-16 null bytes, and loopback/private ranges were already marked benign. Benign host suffixes match on a dot boundary, so a lookalike that appends the benign word to its prefix is not pushed back.
- All still run offline and upload nothing; every hit remains a lead, not a verdict.

### Fixed — `suspect` clamped `top` at five rows, hiding most of the root causes

`topErrors` hard-coded `Take(Math.Min(5, top))`, so `top=20` still printed five rows, and `typeFailures` had its own `Take(6)`. A 257-error log that actually reduces to 41 groups showed five of them no matter what — the mid-list entries (static-constructor failures with two occurrences each, the `TypeLoadException`) never surfaced.

- `topErrors` and `typeFailures` now both follow `top` via `Math.Clamp(top, 1, 50)`; the default stays 10.
- New `errorGroups` and `typeFailureGroups` carry the real group counts, and when the list is truncated `next` ends with "N groups in total, showing the first M — raise top to see them all", so "five rows shown" can no longer pass for "five groups exist".
- The `top` description now states that it governs candidate targets, error groups and type-failure groups alike.

Measured on `Player.log.try10`: `top=3` yields 3 rows, `top=5` yields 5, `top=20` yields 20, with `errorGroups` fixed at 41 and `typeFailureGroups` at 11, in 2.58–2.68 s — unchanged from before. The 1.6 log (6,388 errors) still reports 6 groups with its 6,382 NREs as a single row.

### Fixed — `topErrors` counted one failure three times, and cut its words in half

RimWorld reports a single def-load failure as a chain: an outer `Exception loading def from file (unknown): …` followed by two inner messages. Grouping by the first 160 characters of each message therefore showed the same 42 occurrences as three rows of 14 — and the 160-character cut landed mid-word, so rows ended in things like `Verse.Int`.

- The grouping key is now **exception type + subject** instead of the raw text prefix. The subject is the first quoted token that looks like a type or def name (a dotted one preferred over a plain one), so all three `SpacerSpacer` phrasings collapse into one entry with `count: 42`, while `CombatExtended.ToolCE` and `CombatExtended.LoadoutPropertiesExtension` stay separate because their subjects differ.
- With no subject, the key falls back to exception type plus **the text before the type**, so unrelated null-reference errors from different mods are not flattened together: the 1.6 log still reports its 6,382 NREs as one row keyed to the bare NRE, exactly as before.
- Each entry carries `variants` (how many distinct phrasings merged) and up to two `examples`, so merging never hides what was actually written.
- Display truncation now happens at a word boundary with an ellipsis, and the parser keeps 400 characters instead of 160 so there is room to cut on a space.

Measured on `Player.log.try10` (257 errors): three TechLevel rows of 14 become one row of 42, `IndustrialIndustrial` likewise 39, and the two CombatExtended type failures remain distinct. `suspect` still runs in ~2.7 s on that log.

### Added — `suspect` names the mod behind "could not load type" and "its static constructor threw"

Neither failure ever shows up on a patch stack: the stack is engine frames plus the mod's own initializer, so everything the tool knew how to do — "who patches this method" — had nothing to bite on. The log line itself, though, names the type and often the assembly, and that is enough.

- **`typeFailures[]`** — one entry per distinct failure of three shapes: `Could not load type 'X' from assembly 'Y'`, `Error in static constructor of X: …`, and `Error in <mod>, assembly name: A, method: T:M, exception: …`. Each carries the resolved `mod` / `packageId` / `dll`, an `enabled` flag, and `typePresent` where it can be decided.
- **Resolution goes three deep**: enabled DLLs first (exact assembly-file-name match), then disabled local mods, then the workshop index — the last two filtered by a normalized package-id/folder match (`AlentuonsInterfaceDock` ↔ `Alentuon.InterfaceDock` differ by one plural, which is why plain substring matching missed it).
- **`enabled: false` is a real answer, not a failure to resolve.** Both 1.7 examples in the current log are leftovers from sessions where the mod was still on; saying so is more useful than saying "unrecognised".
- **`typePresent` separates two very different bugs**: the type really is absent from that build (compiled against another game version, or a dependency it needs is gone) versus the type is there and something it references failed. It is only computed for fully-qualified names — the `method:` field often carries a bare class name, and comparing that against a full name would manufacture a false "not in this DLL".
- Hints for these land **above** the patch-overlap guesses when there is no install failure, because a named type beats an inferred one.

Measured on this machine: the 1.7 log yields *Alentuon's Interface Dock* (`Alentuon.InterfaceDock.IDockPanel`, not enabled, type present) and *Spotted (Continued)* (`Spotted.Harmony.Patcher`, enabled, type present); the 1.6 log yields four `Error in <mod>…` entries plus Targeting Modes' static constructor. `suspect` runs 3.3–3.7 s on a 12k-line log, about the same as before this change.

### Fixed — mods that only ship an older version folder were invisible, and the second transpiler stayed unnamed

Two bugs sat behind the same symptom: `suspect` said `transpilerConflict: false` about a conflict that was really there.

**The mod was not in the scan at all.** `ActiveDlls` kept the mod root plus a folder named exactly after the running version, and dropped every other version folder as legacy. But the game falls back to the highest folder *not above* the current version, which is how a mod declaring 1.7 support while shipping only `1.5`/`1.6` assemblies runs its `1.6` DLL. `FallbackVersionDir` now returns that folder and `ActiveDlls` keeps it, so the patch index grew from 470 to 646 DLLs on the 636-mod install — 176 assemblies that had never been indexed.

**The patch was not in the patch table.** Static extraction reads `[HarmonyPatch]` attributes only; a mod that calls `harmony.Patch(..., transpiler: ...)` from its own constructor leaves no attribute to read. The install-failure line, however, does name the target method, so `alsoPatchedBy` gains a second source: which enabled mods' assemblies contain that method name as a string.

- Each `alsoPatchedBy` entry now carries `evidence: "patch-table" | "dll-strings"`, and `verdict`/`next` say which one they are relying on instead of presenting an inference as a table lookup.
- **`likelyTranspiler` had to be narrowed.** The first rule — "this DLL has a method whose name contains `Transpiler`" — flagged More Faction Interaction (Continued), which merely calls the method. It now requires a method named `*Transpiler*` declared on a type whose name contains the target's type name (`Patch_Pawn_RelationsTracker.Transpiler` on `RimWorld.Pawn_RelationsTracker`), which is exactly how AnomalyPatch registers by hand.
- **The byte search had a false-negative of its own**: identifier-boundary checks assume the name starts on a character boundary, but a .NET metadata `#US` heap prefixes each string with a length byte that can be an ASCII digit (`0x38` is `"8"`), so a real hit was rejected as "part of a longer name". The evidence path now searches raw bytes; the Def-name path keeps the boundary check.

Result on the real `Player-prev.log`: `alsoPatchedBy` names `1trickPwnyta's Anomaly Patch` (`dll-strings`, `likelyTranspiler: true`), `transpilerConflict` is `true`, and More Faction Interaction is listed separately with `likelyTranspiler: false` plus a line saying not to disable it. `suspect` runs in ~3.5 s on a 12.5k-line log.

### Added — `suspect` reads the patching stage, where a patch breaks before it ever runs

The one failure mode where the log names the culprit outright used to be invisible to `suspect`. A Harmony install that fails prints

```
Error during patching RimWorld.Pawn_RelationsTracker :: Single SecondaryLovinChanceFactor(Verse.Pawn)
  with: pre  | post: Void SecondaryLovinChanceFactorPostfix(...) | trans: IEnumerable<CodeInstruction> ...
```

and the stack under it is nothing but `HarmonyMod` / `HarmonyLib` / CLR frames, so every frame looked like infrastructure. The head also carries no "Exception" anywhere, so the signature parser skipped the line at all.

- **`patching[]`** — one entry per failed install: `target`, `signature`, `kinds` (only the kinds actually attached — Harmony prints a bare `pre` label when there is no prefix), `errorType`, `error`, and `patcher`, resolved from the stack by matching the namespace root of the first frame against an enabled mod's assembly (`AlienRace.AlienHarmony` → `AlienRace.dll` → Humanoid Alien Races). `alsoPatchedBy` lists other enabled mods patching the same target, and `transpilerConflict` is true when one of them transpiles it too.
- **Verdict and `next` lead with it**: two transpilers on the same instruction each assume they are looking at vanilla IL, so whichever installs second hands the other one's injected call the wrong argument types. The hint says to disable one and re-run rather than bisecting the whole list.
- **`IsErrorHead` now strips `timestamp + level + [Tag]` before deciding** — it used to test the raw line, which meant `Error during patching …` never matched, while `Exception in SetupToils for pawn …` matched only by accident (its timestamp contained a colon). Both are now recognised on purpose, and `StackTrace`-less Verse fallbacks are matched explicitly.

Measured on the real `Player-prev.log`: the tool now reports that Humanoid Alien Races was installing postfix+transpiler on `RimWorld.Pawn_RelationsTracker.SecondaryLovinChanceFactor` when the JIT rejected the body — the same cast that took a full ILSpy session to assemble by hand. `ArchoMonitor.log` (JSON lines, no install failures) is unchanged.

### Added — four tools that answer "so what do I do now?"

- **`full_check`** (loadout, 21 tools) — one call runs the four checks a first question actually needs: load order, packageId shadowing, content fingerprint, and the newest save. Returns `level` (`blocking` / `review` / `clean`), one section per check, and an ordered `next` list. On the maintainer's 1.7 install: 813 ms, `blocking`, 2 order errors, 1 warning, 1 waived, 218 shadow groups, no fingerprint ledger, newest save `安哈特.rws` matching at 631 mods. Each section delegates to the same code the individual tools use, so the numbers cannot drift apart.
- **`check_assets`** (loadout) — texture references against what is actually on disk. Indexes vanilla assets from `Assets.zip` (Core plus each DLC's own zip) and every enabled mod's `Textures`, then walks all `texPath` / `texturePath` in Defs. Reports missing files, case mismatches, zero-byte files and paths supplied by more than one mod, rolled up per mod (`missingByMod`). Real 1.7 run: 23,886 def files, 64,630 texture files, 36,628 references → 1,531 missing, 25 case mismatches, 448 multi-mod duplicates, ~12 s. Missing art is what shows up as a pink or white square, and the log only ever says "could not find texture".
- **`emit_client_config`** (loadout) — emits the `mcpServers` snippet for the three servers with `RIMWORLD_ROOT` filled in, locating each exe by walking up from the running server (so a source checkout finds all three `bin/Release` copies), and says where each client wants it pasted. Text only; it never writes a client config.
- **`report_bundle`** (log, 6 tools) — folds one analysis into paste-ready Markdown: totals, top signatures with mod attribution and confidence, suspect-mod table, ordered next steps. Built for the "post the log and ask for help" case. Read-only.

### Changed — `suspect` measured against two real crash logs

The first version was tuned on a log that was all load-time noise, and it showed: on a real `Player.log` its top suspect was `Verse.Log.Error`, because every crash stack starts by logging the error and several mods patch the logger. Three fixes came out of that:

- **Logger and infrastructure frames are excluded** — `Verse.Log*`, `Verse.AI.JobUtility` (the error-recovery wrapper) and `HarmonyLib.*`. A crash stack's first frames are the messenger, not the suspect.
- **Harmony annotations inside the stack are read as first-class evidence.** Some logs carry lines like `- POSTFIX RunAndGun: Verse.AI.JobDriver.SetupToils <- ...`. Those are returned as `annotated` (mod, kind, target, hit count) and outrank everything else, including RimArcho's `roles`. Annotations that target `HarmonyLib.*` or `Verse.Log*` are dropped, because a patch on the logger is in every stack and means nothing.
- **`topErrors` repeats the first error heads verbatim**, with the `2026-12-03 17:43:54.301 ERROR [Verse]` prefix stripped so duplicates collapse. When nothing overlaps, the tool now quotes the errors instead of only saying "no candidates" — which is how a `TypeLoadException` naming `AlentuonsInterfaceDock` gets read out loud.

Two real logs, both from this install:

- `Player-prev.log` (12,486 lines): verdict `Achtung` on `Verse.AI.JobDriver.TryActuallyStartNextToil` (FINALIZER/PREFIX), plus `RunAndGun` and `YokaiVillage` POSTFIX on `Verse.AI.JobDriver.SetupToils` — which is exactly the pair sitting under the `HaulAIUtility.IsInHaulableInventory` NullReference. 13 signatures, 3.0 s.
- `Player.log` (11,075 lines): no annotation, nothing overlapping; verdict is "not a patch-overlap problem", and `topErrors` reads `System.TypeLoadException: Could not load type 'Alentuon.InterfaceDock.IDockPanel'` ×2, `ReflectionTypeLoadException ... LeaveItToPros`, and a `TeamBuilders` patch skipping because parameter `c` is missing. That is the honest answer for that log.
### Added — `doctor`, and a build you can hand to someone who does not have .NET

- **`doctor`** (loadout, 25 tools) — the first-run self-check. Reports where `RIMWORLD_ROOT` resolved to, whether `<root>\<version>\Data` and `Mods` exist, how many mods were catalogued and from which source (`mods_dir` / `workshop`), how many `.rws` files there are and which is newest, which log `suspect` would read and when it was last written, whether `_State` is writable, and whether the running exe is a self-contained single file or a framework-dependent build. Returns `ok` / `warn` / `fail` plus an ordered `next`; nothing is written except a probe file that is deleted immediately. 84 ms on this install, where every check passes except the one it exists to say out loud: the source build still needs .NET 10.

  This is the answer to the two comments under the release post — *"tell people to install .NET 10 first and half of them close the tab"*, and *"where do I click, I downloaded 1.1.7 and there is no button"*. There is no button, because these are stdio MCP servers; the honest fix is to say so, ship something that needs no runtime, and give one command that says whether the paths are right.
- **`publish.ps1`** (repo root) — `dotnet publish` with `PublishSingleFile`, `SelfContained`, `IncludeNativeLibrariesForSelfExtract` and compression: three single files at ~37 MB each, plus `SHA256SUMS.txt` and a zip. Measured: 37.5 / 37.2 / 37.2 MB, 4–8 s per project, 96.5 MB zip in total. The single-file build runs `doctor` in 1.06 s cold (first-run self-extraction) and correctly identifies itself as self-contained.
- **`docs/getting-started.md`** (both languages) — new section 0: unzip, set `RIMWORLD_ROOT` to the folder that *contains* `1.7\`, wire the exe into the client (or let `emit_client_config` print the block), run `doctor`. It also states plainly that there is no window and no button.

`doctor`'s single-file detection checks for a sibling `RimworldLoadoutServer.dll` rather than reading `Assembly.Location`, which is always empty inside a single-file app — that shortcut cost one IL3000 warning before it was replaced.
### Added — `suspect` puts the error stack next to the patch table

- **`suspect`** (loadout, 24 tools) — the question every 200–400 mod list ends with: *which* mod is doing this. It resolves the log by mtime (`<root>/<version>-SaveData/Player.log`, RimArcho's `ArchoMonitor.log` and `-prev`, `RimDoctor/Logs/*.log`, LocalLow `Player.log`), reads both Unity text stacks and RimArcho's JSON-lines, and only keeps stack frames that land on a method someone patches. An exact target match carries full weight; a frame that merely shares a *type* with a patched method is down-weighted and flagged `match: sameType`, and warnings (non-`Exception` heads) count a quarter of an exception's stack. Every signature is reported with its own text, so a candidate can be argued with instead of trusted.

  The better half: when the log is RimArcho's, it already carries `context.relatedModIds` and `roles` — which mod is on the patching side, which one is only in the stack. That is returned as `attribution` plus patch→stack `pairs`, and it outranks anything derived from the patch table; `note` says which one to believe when they disagree. On the maintainer's 1.7 install: 530 lines, 524 errors, 413 non-engine frames, 9 of them patched, 2.7–3.0 s. The log itself names Loading Progress as the patching side in 167 signatures and `local.micvchan.compat17` in 176 stacks, which is exactly the pair the two halves would otherwise have to be guessed at.

  Things it explicitly does not do: intercept errors at runtime (that is a Harmony-patching mod's job), launch-and-bisect the game (rimbisect does that), or claim a patched method is *wrong* — a stack landing on a vanilla method means the patch is on the path, not that it is the bug. Where `ArchoMonitor.log` is still held open by RimArcho, the file is opened with `FileShare.ReadWrite | FileShare.Delete`; a locked log returns `{error: "log_read_failed", log}` instead of a stack trace from the reader.
### Fixed — `check_shadow` counted a junction as a second copy

- Under `Mods\`, some directories are junctions into `steamapps\workshop\content\294100\<id>`. The same physical folder was enumerated by both paths and treated as two copies, so 355 of 573 `high` groups were phantoms. `BuildShadow` now de-duplicates copies by resolved real path (`DirectoryInfo.LinkTarget` → full path → lower-case) before grouping: **573 → 218**. The remaining 218 are genuinely two physical copies of one packageId (a local `P_<id>` port next to the workshop original), which is the state the tool exists to report. `full_check` inherits the corrected count.

### Changed — `check_assets` got three passes of its own medicine

- Packed vanilla entries are named `Foo.png.dds.split` / `Foo.psd.dds.split`, and DLC zips drop the `Resources/Textures/` prefix Core uses. Both are stripped before matching, which took the reported missing count 3,486 → 3,009 → 2,114.
- `Graphic_Random` Defs point `texPath` at a **folder** and the files are `<path>/<lastSegment>A…D`; the resolver now tries that shape too (plus `_north/_south/_east/_west` for `Graphic_Multi`), and does not double-count `Mods\P_<id>` against its workshop twin by packageId. Missing: 2,114 → **1,531**.
- `duplicatePaths` no longer counts "a mod overrides a vanilla texture" — that is the normal case. It now means two or more **mods** supply the same path: 1,012 → 448.
- Spot-checked and real, not parser noise: `VanillaExpanded.VFEPropsandDecor` (484) references `Things/Wrecks/Wreck_T3*` art that only exists with the vehicles pack installed — the files are absent from disk entirely.



### Added — two more, for the two questions the first four could not answer

- **`save_defs`** (loadout, 23 tools) — the save against the config: every `<def>` in the `.rws` checked against every `defName` in Core, each DLC, and the enabled mods' Defs *and* Patches, then missing names traced back to installed-but-disabled mods. Defs the game builds in code — `Blueprint_*`, `Frame_*`, `Corpse_*`, `Meat_*`, `Aptitude*`, `Techprint_*`, `ChemicalDependency_*`, `AddictionImmune_*` — are labelled as generated rather than reported as breakage. Real 1.7 save (631 mods): 2,298 distinct refs over 108k occurrences, inventory 54,617 defNames from 29,189 files, 77 missing, 76 of them generated, 1 genuinely orphaned (`BB_BunkBedTripleGuest`). About 9 s, all of it XML.
- **`patch_overlap`** (loadout) — Harmony overlap by reading `[HarmonyPatch]` out of DLL metadata, without loading or running any assembly: 1,133 DLLs (version-folder filtered, junctions resolved to one physical copy, build output under `Source/` skipped) → 552 DLLs with patches, 2,306 targets, 6,362 patch entries. 493 methods are patched by two or more mods; 205 by three or more. Top of the pile here: `Verse.Pawn.GetGizmos` (16 mods), `Verse.Pawn.Kill` (14), `RimWorld.PlaySettings.DoPlaySettingsGlobalControls` (11). Prefix / postfix / transpiler comes from the attributes *and* from methods named `Prefix` / `Postfix` that `PatchAll` binds implicitly. First run ~3.8 s, ~3.0 s after.

### Changed — one cache index instead of 1,400 files

- The per-DLL cache wrote one small JSON per assembly and then re-opened all of them on every run: 7.6 s of `patch_overlap` was mostly directory walking and file opens, not metadata. It is now one `_State/loadout/harmony/index-<version>.json`, keyed by a signature over every `path|size|mtime`, and the mod walk skips `Textures` / `Sounds` / `Languages` / `Defs` / `Patches` / `Source` / `obj` / `.git`. 8.7 s → 3.8 s cold, 3.0 s warm; DLL count 1,403 → 1,133 because `Source/*/bin` and `obj` leftovers are never loaded by the game.

### Fixed — the two blind spots `save_defs` and `patch_overlap` used to admit

- **`save_defs` now attributes defs a mod creates in code.** When a missing `defName` is neither explained by the naming families the game uses nor found in a disabled mod, it is searched for in the bytes of every DLL the current config actually loads — as a UTF-16 literal (what the compiler puts in `#US`) and as a UTF-8 constant (what a `const string` ends up as in `#Blob`). A hit is reported as `模组代码生成（<mod>）` with the mod name and removed from `unexplained`; new fields `codeGeneratedInMods` and `codeDlls` say how many were attributed and how many DLLs were read. Word boundaries are checked, so `BB_Bunk` does not match `BB_BunkBedTripleGuest2`. On the 1.7 save: 469 DLLs read in ~1.6 s, nothing attributed — `BB_BunkBedTripleGuest` really is in no installed assembly, so the one orphan stays an orphan, which is the honest answer.
- **`patch_overlap` now sees patches written by hand.** `harmony.Patch(...)` calls carry no attribute, so the target is recovered from IL: assemblies that do not reference Harmony's `Patch` / `PatchAll` / `CreateClassProcessor` are skipped outright (that is the cheap filter that keeps the pass affordable), then only methods that actually call one of them have their `ldtoken` operands resolved to `Type.Member`. Those entries are marked `manual` and merged into the attribute-based entry for the same target when there is one. It is a byte-level scan, not a full IL decode, so the note in the output says so; new field `manualTargets` counts the overlap groups that contain at least one `manual` entry (5 here, e.g. `RimWorld.ForbidUtility.IsForbidden`, which carries both a transpiler attribute and a hand-written patch).
- Attribute entries are no longer merged with each other by target: two prefixes from one mod on one method are two entries, as before. Only `manual` folds in.

### Corrected — the DLL census counted every per-version copy

- Both tools picked up DLLs from `1.1` … `1.6` folders next to the `1.7` one (the old filter only knew `1.4`–`1.7`, and matched against absolute paths that contain the game root `E:\RimWorld\1.7`, so it could not tell a version folder from the root). Mods that ship one assembly per game version — HugsLib, Achtung, RangeFinder — were counted several times over.
- The loader is now resolved the way the game does it: if the mod has `LoadFolders.xml`, only the folders listed for the current version are read (plus the root); otherwise the root and the current version folder. Version folders are recognised with or without a `v` prefix. Result: 469 loaded DLLs instead of 1,133, of which 244 carry patches (52 %, same ratio as before — the reduction is version copies, not coverage).
- Corrected 1.7 numbers: **469 DLLs → 244 with patches → 1,946 targets → 2,836 patch entries; 372 methods patched by 2+ mods, 132 by 3+**. Top: `Verse.Pawn.GetGizmos` (13 mods), `Verse.Pawn.Kill` (12), `Verse.Game.FinalizeInit` (10). Cold run 2.7 s, 2.4 s cached.

### Added — `full_check(deep=…)` folds in the two deep checks, one at a time

`full_check` now takes `deep`, and it is a dial rather than a switch: `off` (default), `defs`, `patches`, `both`. Off by default, because it is a different order of cost: the four existing checks read XML metadata and the save header, this pair reads the save's Def references and the IL of every enabled assembly. Want the save audit but not a three-second DLL scan, or the reverse — that is what the split is for.

- `defs` section — runs `save_defs` and keeps the headline: how many save-referenced defs have no definition, how many of those are code-generated (vanilla or mod), how many point at an installed-but-disabled mod, and how many nothing explains. Only the last group sets the section to `warning` and adds a `next` line; a missing def that is explained is not an error. Top five orphans are inlined.
- `patches` section — runs `patch_overlap` and keeps the headline: DLLs scanned, targets, patches, how many methods are patched by 2+ mods, how many by 3+. Always `info` — overlapping patches are a risk signal, not a verdict, and a loadout with 372 overlaps can be perfectly stable. Top five hottest targets are inlined with their mod list.
- Both sections come from calling the existing tools, not from a copy of their logic, so a `deep` run and a separate `save_defs` call cannot report different numbers.

Each deep section reports its own `elapsedMs`, so the bill is visible per piece rather than as one number.

Measured on the maintainer's 1.7 install (631 mods): `off` 0.5 s, `defs` 10.9 s, `patches` 2.5 s, `both` 13.2 s — the defs piece is 469 DLLs of byte-level search, the patches piece is a warm cache. Result: `blocking`, 77 missing defs of which 1 is unexplained, 372 overlap targets of which 132 are 3+. An unrecognised value does not fail the call: it runs as `off` and says so in `next`.
## [0.6.0] — 2026-12-02

### Changed — retarget to net10.0, and a download that needs no runtime

- **All three projects now target `net10.0`** (was `net8.0`), and both workflows pin `dotnet-version: '10.0.x'`. The reason is install cost: `RimworldDataServer` is already `net10.0`, so a machine that had installed .NET 10 for it still could not start these three — `runtimeconfig.json` asked for `Microsoft.NETCore.App 8.0.0`, and roll-forward does not cross a major version unless `DOTNET_ROLL_FORWARD=LatestMajor` is set. One runtime line for the whole set. Verified by launching each built server and reading `tools/list`: 5 / 18 / 16 tools.
- **Releases now carry two assets.** `-win-x64.zip` stays framework-dependent (~2 MB, needs the .NET 10 runtime); `-win-x64-selfcontained.zip` holds one single-file `*Server.exe` per server with the runtime inside (~100 MB). Both come from the same tag in the same run. The immutability guard tracks both names, so a manual run against a published tag still overwrites nothing and reports each digest separately.
- **Docs say .NET 10**: README (both languages), CONTRIBUTING, getting-started, beginner-guide, the DataServer pairing page and the security note.
- **The `rimworld-loadout` tool table caught up with the server**: 13 → 18 rows; `workshop_info`, `av_check`, `av_scan_all`, `interop_status` and `set_interop` shipped but were undocumented.

**Archive note (2026-12-02).** The digest cells on the v0.6.0 download page repeat the asset name and size in front of the hash — the packaging helper returned its console line as well as the digest, and the page printed both. The hashes are correct as printed; these are the values to compare against:

- `rimworld-mcp-v0.6.0-win-x64.zip` — `6a6b205891db238a6031266d003c84ef87bdb70e72276aa37a1541a19004ee1c` (1.90 MB)
- `rimworld-mcp-v0.6.0-win-x64-selfcontained.zip` — `4bc60de1492dbd054041b9dd988a2210ac321c09bc7911926e52789267b0fc2d` (98.62 MB)

The workflow now returns only the hash. The page body was corrected on 2026-12-02 - text only: both assets were left untouched, and the digests above are the ones still published.

## [0.5.2] — 2026-12-02

### Added — workshop copies in shadow groups, and a bulk AV scan

- **`check_shadow` merges workshop copies into collision groups.** Previously only the version `Mods` folder was grouped; now the Steam workshop `content/294100` copies are included as well, so cross-directory shadowing (one copy in the workshop, one local, or two copies both in the workshop) is surfaced instead of missed. Each copy reports its `source` (`mods_dir` / `workshop`).
- **New `av_scan_all` tool.** Walks every selected mod's code and executables (DLL/.rimunity/exe/scr/com/pif/msi/cpl) and runs the same cached local-AV verdict over them, serially. Off by default (`RIMWORLD_AV_CHECK=1` enables the engine); an engine hit remains a lead only and cannot set a high verdict on its own.

## [0.5.1] — 2026-12-02

### Fixed — cache layers degrade instead of throwing

Both cache decorators — `CachedAvVerdictSource` and `CachedWorkshopSource` — now wrap ledger-path resolution and cache reads in a defensive try/catch: if the file cannot be read (isolated/locked, access denied) or the cache directory is unwritable, the layer skips the cache and calls the inner source directly, and that call's result is not cached. Previously a `File.OpenRead`, cache-directory or ledger failure would bubble up past the MCP tool call instead of returning a verdict/info carrying an unavailable reason. Builds remain 0 warnings / 0 errors.

## [0.5.0] — 2026-12-02

### Added — verified workshop fields, level/changelog page fallbacks, and an AV verdict cache

- **Workshop API fields verified live.** Anonymous `GetPublishedFileDetails` returns title, creator, subscriptions, favorites, views, timestamps and tags; it does **not** return votes up/down or score, so those stay null. The existing `commentsOpen` fallback was confirmed against a real details page.
- **Profile and changelog fallbacks.** The profile page supplies author level (`friendPlayerLevelNum`); the explicit privacy tier cannot be read anonymously, so it is recorded as `public` only when the level renders, otherwise null. The changelog page supplies entry count (update headlines) and distinct date count (per-entry unix timestamps, de-duplicated by UTC date).
- **AV verdict local cache.** `CachedAvVerdictSource` wraps the Kaspersky source and stores verdicts by file SHA-256 under `_State/av/<hash>.json` (7-day TTL); an unchanged file is not scanned again, a changed file has a new hash and is rescanned. The cache holds local verdicts only and is never uploaded. AV stays per-file on demand; there is still no bulk scan over the modlist.
- **Still out of reach.** Public cross-site warning search is not automated (no stable public search); account ownership or a hijacked author account cannot be verified from local or public metadata. A real malware sample's threat-name layout remains untested — EICAR is a non-malware test string.

### Added — mod-safety coverage matrix and offline scan signals

`docs/mod-safety.md` / `docs/mod-safety-zh.md` now map the red flags community threads list to the tools that cover them, and mark which need online workshop data. The offline `ModHealthScan.ps1` batch report gains weak naming and text signals: same name under a different packageId, near-identical names, a shared name prefix template, short or duplicated descriptions, placeholder/TODO wording, and a missing author. These add weight only and never set a high level on their own.

The `check_fingerprint` ledger now covers resource files alongside assemblies: XML, textures, audio and configs are measured and hashed the same way, so a payload dropped into a non-DLL file after the baseline is reported too. The ledger schema bumps to 2; an older schema-1 ledger is treated as absent and reseeded. Workshop-side signals — subscribers, vote ratio, comment flag, author level/privacy, update history, AI-generated covers — stay out of the offline tool by design.

### Added — design sketch for the optional online workshop layer

`docs/workshop-enrichment.md` / `docs/workshop-enrichment-zh.md` map red flags #2–#4 (author level/privacy, subscribers and vote ratio, comments closed, changelog-vs-dates) to their possible public sources, and sketch the provider abstraction, per-id cache, failure isolation and merge rules. This is documentation only: no network code is wired in, the offline default is unchanged, and any future online evidence would land in a separate bucket that can corroborate local evidence but never set a high verdict on its own.

Settled choices: the documented Web API is the primary source, HTML scraping fills only the fields it leaves out; the same enricher feeds both an on-demand MCP read tool and a batch step; an optional Steam key is self-applied per user and kept in local config only. There is deliberately no shared report server and nothing uploads. A planned offline signal compares a mod's declared purpose against the capabilities its files exercise (translation/texture packs acting outside that scope are a mismatch lead). The only open item left on the page is the cache TTL / stale-while-revalidate policy. AI-generated covers or text are not judged by the scanner; on demand any capable vision/text AI can flag them as a weak lead, with no product endorsement.

### Added — workshop source skeleton and a beginner guide

`src/RimworldLoadoutMCP/Services/WorkshopSource.cs` lands the `IWorkshopSource` abstraction and the `NoopWorkshopSource` default: the record carries title, owner, subscriptions, votes, score, views, timestamps, profile level/visibility, changelog counts, comment state, public warnings, fetch time and unavailable reason. No network call is made yet; the Noop source returns an empty info marked `noop_source`, so the offline scan path is unaffected. The three servers still build clean at 0 warnings / 0 errors.

`docs/beginner-guide.md` / `docs/beginner-guide-zh.md` are a non-developer walkthrough: prerequisites, letting the AI client build and wire the servers, the manual short route, and the first checks to run. Both are linked from the index and the wiki sidebar; `getting-started` points new readers there first.

### Added — first live workshop source behind an opt-in switch

`src/RimworldLoadoutMCP/Services/SteamWebWorkshopSource.cs` calls `ISteamRemoteStorage/GetPublishedFileDetails/v1` for the public fields: title, owner SteamID, subscriptions, votes up/down, score, views, created/updated timestamps. It only runs when `RIMWORLD_WORKSHOP_ONLINE=1` is set; the default stays the `NoopWorkshopSource`, so the offline scan path is unchanged. A read-only `workshop_info` MCP tool surfaces the result; online data is a lead only and never sets a high verdict on its own. Profile level/privacy, per-entry changelog dates and comment state are not in this endpoint and stay null; the per-id cache and page fallback are still planned. Request body sends `itemcount=1` and `publishedfileids[0]=<id>`. Builds remain 0 warnings / 0 errors.

### Added — optional local AV verdict source and exclusion guidance

`src/RimworldLoadoutMCP/Services/AvVerdictSource.cs` lands `IAvVerdictSource` and `NoopAvVerdictSource`, plus a `KasperskyAvpSource` that calls the local `avp.com SCAN` CLI with `/i0` (report only — no disinfection, no deletion). A read-only `av_check` MCP tool surfaces the verdict; it stays off behind `RIMWORLD_AV_CHECK=1`, defaulting to `noop_source`. Engine hits land in their own evidence bucket and cannot set a high verdict on their own; there is no bulk scan over the modlist and no reading of past on-access history or KSN reputation. Report parsing is defensive: when the threat name cannot be decoded, the excerpt is kept only. On this machine Kaspersky 21.26 exposes `avp.com`; the clean path was verified live (exit 0, report statistics `Total detected: 0` parses); the detection report's threat-name layout was later verified against an EICAR test sample (see the next entry). Docs: `mod-safety` bilingual gains the optional local-AV subsection and matrix row #8; `troubleshooting` bilingual gains the "blocked by security software" section — which our-own-artifact dirs to trust, and the warning not to exclude the mod folders themselves. Builds remain 0 warnings / 0 errors.

### Added — workshop cache, AV report parsing, and the offline purpose-vs-capability rule

- **Workshop cache.** A `CachedWorkshopSource` decorator wraps the Steam source and writes per-id JSON under `_State/workshop/<id>.json`: 24 h TTL, stale-while-revalidate — a revalidate failure returns the older entry marked `stale_revalidate_failed`; transient failures are not written back. The page fallback now fills only comment state (`commentsOpen`); author level/visibility and changelog entry-vs-date counts stay null until a real page sample is available.
- **AV report parsing validated on an EICAR test sample.** The detection line is `<time>\t<path>\tdetected\t<threat name>`; threat names are parsed from that column, and the verdict relies on the report's `Total detected` statistics rather than the exit code (the consumer build exits 2 on detection, the enterprise docs list `-80`). The earlier open item on detection formatting is closed.
- **Offline purpose-vs-capability rule.** `ModHealthScan.ps1` now flags a translation/texture pack that exercises out-of-scope capabilities (process launch, registry, download, runtime load, obfuscator); framework/compat mods are exempt. Purpose is classified from name/packageId only — description mentions of "translation cleanup" do not make a utility mod a translation pack. It is a weak weight signal and never sets a high verdict alone.
- **Batch entry.** The offline scanner reads the local workshop cache only (it makes no network call itself); AV verdict stays per-file on demand via `av_check`, no bulk AV scan. Acceptance on the local set: 640 mods / 628 enabled, high 3 / watch 3, matching the prior baseline; no regression in evidence counts.

### Added — runtime errata from two acceptance runs on 628 mods

`docs/runtime-errata.md` / `docs/runtime-errata-zh.md` (wiki `Runtime-Errata` / `Runtime-Errata-zh`) record a full 1.7 acceptance pass as numbers instead of impressions: launch, load a 72 MB save written by 1.6, nine in-game hours at 3×, quit to desktop, twice — clean exits, zero `Application Error` events, zero `InvalidProgramException` / `TypeLoadException`.

Two of the findings are worth more than the run itself:

- **The Vulkan fallback ratchets, and it is not the driver.** Waylith keeps `VulkanFallbackStage.txt` and `VulkanInit.pending` beside the config; a failed initialisation raises the stage 0 → 2 → 3 and swaps the bundled `vulkan-1.dll` (1.4.363) for the system one (1.3.261). A **clean** exit still leaves `pending` at `1`, the next launch reads that as "died inside Vulkan initialisation", and the stage climbs again until it stops coming back. Writing `0` into both files before launch — writing, not deleting, because Steam Cloud restores deletions within seconds and leaves edits alone — held both runs at stage 0 with the bundled loader.
- **244 ERROR lines, one after the load.** Every error landed inside the two seconds of loading; the following seven minutes produced one. About 90 of them are a single animation folder registered once per body type by several race mods — a load-time and memory cost, not a crash source. The page says which signatures deserve attribution and which do not, plus the two failure shapes that cost the most debugging time: a 1.6 transpiler with hard-coded IL offsets taking down an entire method with `InvalidProgramException`, and a Harmony patch on a mod-DLL method that installs cleanly, logs nothing, and is then inlined away.

It also writes down the "not fixing, and here is why" entries, on the principle that a falling error count is not evidence a fix worked — the same scenario behaving correctly is.

### Added — a poisoned static constructor, and why one line of reflection blanks two tables

`docs/runtime-errata.md` / `docs/runtime-errata-zh.md` gained the section that cost the most time to read: WorkTab's work table and Numbers' overview table both came up empty, and the whole of it was one reflection call inside `WorkTab.LabelUtilities`'s static constructor. `AccessTools.PropertyGetter(GUIClip, "visibleRect")` on a Waylith build where `UnityStubs.dll` only exposes `topmostRect` and `GetTopRect()` returns null, `MethodDelegate` throws `ArgumentNullException("method")`, and from that moment the type throws `TypeInitializationException` on every touch — 4046 log lines, one root, two tables, unrecoverable inside the session.

Fixed by swapping that one string literal in the shipped DLL (`visibleRect` → `topmostRect`, the same outermost clip rect in Unity's own semantics) rather than rebuilding a third-party mod, and verified on the same save: 23 colonists with every vertical work header, Numbers presets switching and rendering, the operations table drawing, `TypeInitializationException` = 0 for the session. The page states the transferable rule plainly — a `TypeInitializationException` is a one-way door, so read the innermost exception once instead of counting what it sprays.

### Added — a tool can step aside when a neighbour does it better

Forty-seven repositories match `rimworld mcp` on GitHub, and several cover ground this toolkit also covers: RimArcho sorts and saves the same `ModsConfig.xml`; RimSage (104★) and Subcore answer Def and source questions better than any XML scanner can; RimDocPlus does static order analysis with per-mod stack attribution; Rimmerge keeps a conflict ledger with persistent decisions. Overlap is not the problem — two voices answering one question is.

`<root>/_State/mcp-interop.json` now decides that, and all three servers honour it:

```json
{ "shadows": [ { "tool": "sort_plan", "by": "ToumanLin/RimArcho", "reason": "same ModsConfig, two writers" } ] }
```

A shadowed tool is dropped from `tools/list` rather than made to fail: `McpServerTool.Create` replaces `WithToolsFromAssembly`, so the tool never enters the registry. Verified on this install — the loadout server goes 13 → 11 tools with `sort_plan` / `sort_apply` registered, the log server 5 → 4 with `log_attribute`, the build server 16 → 15 with `api_check`, each also printing the handover reason to stderr. Editing the file applies at the next list request; the config is re-read on mtime change, no restart.

Two tools drive it: `interop_status` (ten capabilities, who owns each, what is shadowed) and `set_interop(confirm=true, shadow=…, by=…, reason=… / unshadow=…)`. Default is empty — a tool that silently disappears is harder to debug than one that overlaps, so nothing hides until someone says so.

The README gained a "Neighbours, and who owns what" section, and the four capabilities with no counterpart in that list are stated plainly: save compatibility, `packageId` shadowing including disabled copies, content fingerprints, and determining which `ModsConfig.xml` the last launch read.


### Fixed — `check_load_order` learns which `ModsConfig.xml` the last launch actually read

A machine can hold more than one `ModsConfig.xml`, and the obvious guess — "the game reads `%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config`" — is wrong as soon as the game is launched with `-savedatafolder`. `Logs\Player.log` says `Save data folder overridden to E:\RimWorld\1.7-SaveData`, and the frames immediately under it are `GenFilePaths.get_SaveDataFolderPath() → FolderUnderSaveData() → get_ConfigFolderPath()`: the config folder *is* `<savedatafolder>\Config`. That is also why the 1.6 install owns a separate `1.6-SaveData\Config\ModsConfig.xml` (628 entries, `ver=1.6.4871`), written by the 1.6 game itself.

So the check no longer hard-codes a path. It reads the last launch's override out of the log, falls back to the LocalLow copy only when the log carries no such line (an un-parameterised launch), and raises `config_copy_diverged` only when that file really is a *different* file with different contents. On the current install it stays silent: the log points at `E:\RimWorld\1.7-SaveData`, which is the file being checked. A `LocalLow` copy left over from an earlier un-parameterised launch is then a stale artefact, not a second source of truth — reported, never silently treated as authoritative.

### Fixed — a declaration that contradicts itself is no longer reported as a broken install

The three remaining hard errors were not three ordering mistakes. Two were real and got fixed by moving two mods. The third was a mod whose own `About.xml` says two opposite things, and the checker had been picking one of them arbitrarily and calling the other an error.

- `dependency_order_ignored` (info): A depends on B **and** declares `loadBefore B`, while B declares `loadAfter A`. Both files agree that A comes first, so the dependency now counts as "must be enabled" and stays out of ordering instead of being permanently unsatisfiable. `Layered Wall Destruction` ↔ its `Additional Patches` is that shape and had been reported as an error on every run.
- `declaration_conflict` (info): the same contradiction with no second opinion from B. The dependency wins — a patch's DLL and its `PatchOperation`s need the target loaded — so the `loadBefore` line is reported as void rather than as a violation. `Miho - Monotail Patch` is that case.
- Known exceptions: `<root>\_State\loadorder-exceptions.json`, an array of `{packageId, code, reason}`. A matching issue drops to `info`, keeps its reason, and is returned under `waived` instead of being counted. "We decided to live with this" becomes a recorded decision with a reason, not a check that quietly stops reporting.

Verified on the 627-mod install: 3 errors and 6 `load_after_violation` warnings became **0 errors, 1 warning, 1 waived, 2 info**. The two moves were `[MICVCHAN] 堕天使任务奖励修复` 344 → 432 (behind `BetterMiliraFallenAngel`, which it depends on) and `Miho - Monotail Patch` 441 → 442 (behind the base mod). The waived one is `Nivarian Race`, which asks to load after `[FSF] Complex Jobs`: Complex Jobs itself declares `loadAfter` on ~110 mods, and eleven Nivarian add-ons sit after the race mod, so either move trades one warning for several errors. The warning that remains is the Ratkin `packageId` rename — a real caveat about Defs not matching, not a sorting problem.

The four `load_after` warnings from the `[MICVCHAN]` debug fixes were the declaration being wrong, not the order. Those mods are front-loaded on purpose: a rescue patch has to be installed before the target's static constructor runs, which means before the target loads. `loadAfter` became `loadBefore` for exactly those mods, with a comment in each `About.xml` saying why. Order untouched, and no sorting rule is needed to keep them early.

### Added — RimArcho coexistence, now enforced on the write path

RimArcho runs its own MCP server over the same `ModsConfig.xml`. Until now the only defence was a note in an `environment` block: advice, not a guard — and wrong field names at that.

- `sort_apply` now detects a config RimArcho manages (a `ModsConfig.xml.rimarcho.bak` beside it) and **declines to write**, returning `error: managed_by_rimarcho` with the backup path and two explicit options. `overrideRimArcho: true` writes anyway and returns `rimArchoWorkspaceStale: true`: RimArcho's workspace copy is now behind, so its next save restores the old ordering unless the config is reloaded inside it (TUI: `L`).
- `check_load_order` returns an `authority` block — `defAndPatch` → RimArcho (it merges Defs and simulates `PatchOperation`s), `packageIdAndOrder` → here (inactive copies included). Putting the split in the result beats leaving an agent to compare two error counts that measure different things.
- `sort_plan` still previews on a managed install and attaches `rimArchoNote`: the plan is valid, only the landing needs a decision.
- Not done on purpose: `archo.exe` is not spawned and `archo.db` is not read. Wrapping a 61 MB binary would inherit behaviour that cannot be audited and lose the property that makes any of this citable as evidence.

Verified against a live install with archo present: `sort_apply{confirm:true}` returned `managed_by_rimarcho` and left `ModsConfig.xml` at 24,724 B / `21:05:03` untouched; `check_load_order` returned `active: 620, errors: 4` with `authority`; `sort_plan` returned `beforeCount: 626, afterCount: 626, moveCount: 0` with `rimArchoNote`. The `overrideRimArcho` landing path is implemented but was not exercised — writing a load order nobody asked to change is not a test.

### Fixed — version-scoped dependencies stopped leaking across versions, and `strict` stopped being a hidden switch

`check_load_order` reported Elite Bionics Framework as requiring HugsLib on 1.7. It does not: that dependency lives in `modDependenciesByVersion` under `v1.0`–`v1.5` only, and the mod's own text calls HugsLib optional. The catalog applied the union of every version section whenever the target version had none, so 1.7 inherited a v1.5-era requirement. Now only `<v1.7>` counts and a missing section means "no version-scoped declarations"; `loadAfterByVersion` / `loadBeforeByVersion` follow the same rule and are read at all for the first time. Cache schema bumped to 3, so an old catalog is rebuilt instead of quietly reused with the old parse.

The other half of the same confusion: `check_load_order` said three errors while `sort_plan` said `moveCount: 0`. That is the default mode, not a bug — About.xml constraints are advisory unless the script runs `-Strict`. The switch existed in the script and was not reachable from the MCP; `sort_plan` and `sort_apply` now take `strict`. Measured on the same 626-mod install: default 0 moves, `strict` 608 moves plus three broken dependency cycles — which is the argument for the default, now visible instead of implied.

Verified: `check_load_order` went from 4 errors to 3 with the parser fix, the vanished one being the false positive that RimArcho's `problems` had never reported either.

### Changed — dependencies are bumped only where they are exercised

`ZstdSharp.Port` 0.8.5 → 0.9.1 went in after decompressing the same 75 MB zstd save with byte-identical output. `Microsoft.Extensions.Hosting` 11.0.0 was declined three times in one month (#3, #4, #5), and the reason is worth keeping: it is the .NET 10 line, these projects are `net8.0`, and `ModelContextProtocol` 2.4 pins `Extensions` 8.x — so taking it is a retarget of all three servers at once, not a version bump. `dependabot.yml` now ignores semver-major `Microsoft.Extensions.*`; the PRs were closed with that reasoning rather than merged into an untested runtime mix.

### Fixed — `docs/external-tools` described RimArcho from memory

The page claimed `sort_apply` returns `environment.archoManagesThisConfig: true` and that `list_mods` reports `archoPresent`. Neither field has ever existed in any version. The section now carries the real keys, the refusal, the division-of-labour table and the one-way reference grammar (`pkg:` portable, `#id` / `p:` / `log:E` not).

## [0.4.0] — 2026-12-01

### Changed — a published release is no longer overwritten

`softprops/action-gh-release` re-uploads whatever it is pointed at, so re-running the release workflow against an existing tag replaced that release's zip in place. It happened to v0.3.0: published at 07:12, asset rewritten at 08:33 by a verification run. Anyone holding the first zip could no longer match it against the page — and because that run built the default branch instead of the tag, the replacement was never the tag's code either.

The workflow now inspects the release first: build, compute SHA-256, write the digest into the release body, then either publish a new release, fill one that has no asset, or stop and print both digests side by side. Overwriting takes an explicit `mode=replace`. `actions/checkout` is pinned to the tag being released, so the asset always comes from the tree the tag points at; the notes generator is fetched from the default branch because older tags predate it.

Verified: a dispatch run against v0.3.0 in the default mode left the published digest at `sha256:f2409f9d…` untouched while reporting this build as `775d5e53…`. They differ, and that is precisely the case that used to overwrite in silence.

### Added — two checks for the supply chain: packageId collisions, and a fingerprint ledger

The attack this addresses is not exotic. A mod declares someone else's `packageId`, sits in `Mods` un-enabled, and the game — which resolves ids, not "the mod you ticked" — loads whichever folder it enumerates first. In May 2026 two workshop mods were caught doing a variant of this to ship malware, and the official advice was to delete them, verify files, scan.

- `check_shadow` — groups every discovered mod by `packageId` and reports the collisions **including copies that are not enabled**, which a normal modlist view cannot show. Each group carries the enumeration index (the same order the game walks), whether the workshop `publishedFileId` matches its folder (a mismatch is what a repackaged, re-uploaded mod looks like), and whether a steam copy and a local copy coexist. It also flags packageIds that do not look like packageIds — no dot, characters outside `[a-z0-9._-]`, or long enough to truncate in the UI.
- `check_fingerprint` — remembers what each enabled mod's DLLs looked like on the day you verified a save, and reports `changed` (same folder, different bytes), `shadow` (an id that already had a copy gained another), `repackaged` (a folder that used to be mod A is now mod B) and `gone` (the folder or id vanished).
- `save_baseline` now refreshes that ledger when it records a baseline. Recording a baseline without having loaded a save is still refused, and that guard matters more here than usual: a fingerprint only means something for a state you actually validated.
- Cost is deliberately asymmetric. A clean comparison is a directory walk — file count, total bytes, newest timestamp. Only when one of those moves does it read and hash the DLLs.
- Honest scope, written into `docs/mod-safety.md` / `docs/mod-safety-zh.md`: neither tool can stop a mod from running (there is no assembly-load hook), prove a mod is clean (it compares against a state you once accepted), or see what a mod downloads at runtime. They report ambiguity; deleting one of the two colliding folders is still a human decision.

Verified against a live 629-mod install: `check_shadow` returned zero collisions in 767 ms and correctly flagged a synthetic fixture where a workshop copy declared a victim's `packageId` with a `publishedFileId` that did not match its folder (risk `high`). `check_fingerprint` seeded 621 entries / 1,283 DLLs in 5.3 s, then reported "consistent" with zero hashing on the next run, `hashed=1, changed=0` after touching a timestamp only, and `changed` / `shadow` / `repackaged` respectively when a DLL was added, a second copy of the id appeared, and the folder was renamed to a different id.

### Changed — MCP SDK 2.1 → 2.4, and the stdout leak it exposed

`ModelContextProtocol` went to 2.4.0 in all three servers. The version bump compiled clean, and that is exactly why it was worth running: **2.4 logs the stdio transport at Information level, and the console logger sends everything below the stderr threshold to stdout** — so a client would have received `info: ...` lines spliced into the JSON-RPC stream and failed to parse it.

- `RimworldLogServer` and `RimworldLoadoutServer` had `LogToStandardErrorThreshold = Warning`, which is the wrong value here: warnings went to stderr and everything else, including the new transport chatter, went to stdout. Both now use `Trace`, so every log line goes to stderr and stdout carries nothing but protocol traffic.
- Verified by driving each executable over real stdio: `initialize` → `tools/call` for `list_logs`, `list_mods`, `config` and `game_status` all returned pure JSON. The `list_mods` run parsed 629 mods (621 active).
- If you build on this SDK yourself: never leave the console provider at its default threshold. When stdout *is* the wire, `Trace` is the only safe value.

### Added — the game loop: launch, watch, verdict — and a skeleton for the next mod

The expensive part of mod work is not writing code. It is launching the game, over and over, to find out whether the change broke something. Five tools now cover that loop and the start of the next one.

- `game_status` — what is running (PID, memory, responsiveness, window title), which executable was resolved, which log the install actually writes, how many mods are enabled. Read-only.
- `game_launch` — start the executable, wait a bounded number of seconds, and report only what changed: did the process exit, how many bytes did the log gain, which exception types appeared. Refuses when an instance is already running, because two instances fight over `ModsConfig.xml` and the same log file.
- `smoke_test` — the whole trip in one call: clean-start check → launch → watch the log delta → `pass` / `warn` / `fail_fast`, with the meaning of each verdict spelled out in the response. `dryRun: true` prints the plan without starting anything.
- `game_stop` — graceful close first, kill only when `force` and `confirm` are both given, since killing throws away an unsaved colony.
- `scaffold_mod` — generate a mod that compiles on the first try: `About.xml` with a validated packageId, `LoadFolders.xml` with per-version folders when you ask for 1.6 and 1.7 together, `Defs` / `Patches` / `Languages` / `Assemblies` per version, a Harmony bootstrap, `.gitignore`, and a README that names the exact reference assemblies found on this machine. Refuses to write into a non-empty directory unless `force`.
- The boundary is now written down instead of implied: these servers get a process handle and a log file, not a screen. `docs/testing.md` / `docs/testing-zh.md` (wiki `Testing` / `Testing-zh`) state what is automated, what each verdict does and does not prove, and the four GUI traps that fail silently — window on another desktop, reused coordinates, typing without clearing the field first, hunting for a window instead of closing through the process API.

Verified against a live install: `game_status` reported the running 1.7 session (PID, 5.99 GB resident, an 830 KB log, 632 enabled mods); every refusal path returned its own error code (`confirm_required`, `already_running`) instead of a stack trace; `scaffold_mod` → `build_mod` compiled the generated skeleton with 0 errors and 0 warnings and passed `api_check`. That test also caught the template calling the obsoleted parameterless `Harmony.PatchAll()`, which now passes its own assembly explicitly. **Not** exercised end to end: an actual cold launch — a session was already running and closing someone's colony to test a tool is not a trade worth making. The launch path is `Process.Start` plus the same log-delta reader `smoke_test` already exercised.
### Added — release notes that say what changed, in both languages

The v0.3.0 download page was an empty body with a zip on it. Anyone landing there had to open the changelog in another tab to find out whether the release was worth downloading.

- `CHANGELOG.zh-CN.md` — a Chinese changelog covering every version, keeping tool and argument names untranslated because they are the public API.
- `make-release-notes.ps1 -Tag v0.4.0` — pulls that version's section out of both changelogs and writes `release-notes.md`: English, then 中文, then what is inside the zip and where the full history lives. It warns instead of failing when one side has no entry, so a release cannot be blocked by a missing paragraph.
- `.github/workflows/release.yml` runs it before attaching the asset and passes `body_path`, so a tagged release arrives with notes already written. `-AssetName` exists because v0.1.0 shipped as `rimworld-mcp-0.1.0-win-x64.zip` without the leading `v`.
- Backfilled: v0.3.0 and v0.2.0 replaced their empty bodies with the generated notes; v0.1.0 kept its hand-written English body and gained a 中文 section after it.
- Verified end to end by dispatching the workflow against v0.3.0: the compose step logged `已生成 release-notes.md（0.3.0，英文 有，中文 有）` and the release page came back bilingual without anyone editing it. That test also caught `-OutFile` ignoring an absolute path, fixed here.

### Added — a wiki sidebar and footer, generated instead of typed

Twenty-four pages with only the Home table to navigate them is a reading problem on a phone.

- `publish-wiki.ps1` now also writes `_Sidebar.md`, which GitHub renders down the left of every wiki page: English list, Chinese list, then the repo/issues/releases links. The page names come from the same `$map` that publishes the pages, so renaming a page can no longer leave a dead link behind — an unmapped source file throws instead of silently producing one.
- Sidebar is deliberately flat: eleven entries per language, no nesting, because the wiki column is about 200 px wide.
- `_Footer.md` is generated the same way: one line stating the project is AI-assisted, the licence and maintainer, a pointer to the triage standard in both languages, and the promise that assistant-drafted replies are labelled.

### Added — the data side is named, and the handoff is written down

The toolkit had never said out loud that [RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP) is the other half rather than a competitor. Verified against a local clone of `afbqwer/RimworldDataMCP` (14 tools, .NET 10, `defdb.db` cache) before writing a word of it.

- `docs/rimworlddataserver.md` / `docs/rimworlddataserver-zh.md` (wiki `RimworldDataServer` / `RimworldDataServer-zh`) — what the data side owns (Def inheritance and patches, localization, per-version assembly paths), what this side owns (logs, order health, compile and static API checks, saves, suspicious files), and the coexistence points that actually bite: `_Compat` living outside every Mods directory, `sort_apply` not forcing a `defdb.db` rebuild because the active order is part of the cache key, and no tool here rewriting mod XML in place.
- The handoff worth knowing: its queries default to active content, so a Def defined by a **disabled** mod is indistinguishable from a missing Def. `diagnose` separates them and points at `includeInactive=true`.
- Explicitly no second Def database: two caches of one truth go stale independently, and nothing in the output tells you which one is wrong.
- Cross-linked from both READMEs, `docs/index` and `docs/external-tools`; `publish-wiki.ps1` now maps 24 pages.

### Added — a reply standard, and a triage ledger

A reply that only asks for more information is now a documented failure mode, not a style choice.

- `docs/issue-triage.md` / `docs/issue-triage-zh.md` (wiki `Issue-Triage` / `Issue-Triage-zh`) — every issue has to end as **fixed**, **actionable workaround**, or **explicitly not fixing with a reason**. Replies follow a three-part shape: attribution to a concrete code path, a matching answer, and only then a specific one-shot question. If the reporter is blocked by something in this repository, the rule is to fix our side first and reply afterwards, not to make them route around it.
- `sync-issues.ps1` now maintains `_State\issues\TRIAGE.md`: created once, new rows appended, existing rows never overwritten. Columns: number, type, what it blocks, our answer, state, replied-yet.
- The ledger is created empty on a repository with no issues, so the mechanism exists before the first report does.

### Added — stated AI collaboration, and an issue loop that lives locally

The project is now explicit about how it is built, and the issue tracker is no longer a place the maintainer only visits in a browser.

- `docs/ai-collaboration.md` / `docs/ai-collaboration-zh.md` — who decides, who writes, who verifies, what the assistant is not allowed to claim, and what that means for anyone filing an issue. Linked from both READMEs and published to the wiki as `AI-Collaboration` / `AI-Collaboration-zh`.
- README badge + a short block above the fold in `README.md` and `README.zh-CN.md`.
- `sync-issues.ps1` — pulls every issue and its comments into `<RIMWORLD_ROOT>\_State\issues\` as `INDEX.md` + one markdown file per issue, so triage and fixes happen against the real code. The same script replies (`-Reply <n> -Body ...` / `-BodyFile`), closes (`-Close <n>`), and can prefix a reply with an "AI drafted, maintainer confirmed" note (`-AiDrafted`) so the promise on that page is mechanically true rather than a habit.
- Issue content deliberately lands **outside** the repository: it is other people's words, not project source.

### Added — the docs are bilingual

Every page under `docs/` now exists in English and Chinese, with a `**English** | [中文](...)` switch at the top of each. English pages keep their existing filenames, so all nine existing GitHub Pages URLs (`compat-mods.html` etc.) still resolve; the Chinese pages are `*-zh.md`.

- Chinese counterparts: `index-zh.md`, `getting-started-zh.md`, `troubleshooting-zh.md`, `cookbook-zh.md`, `compatibility-layer-zh.md`, `compat-mods-zh.md`, `external-tools-zh.md`, `security-zh.md`, `faq-zh.md`.
- `getting-started.md` and `troubleshooting.md` had only ever been written in Chinese; both now exist in English as well, and the Chinese body moved to the `-zh` file rather than being lost.
- `publish-wiki.ps1` maps all 18 files, so the wiki gets `Home-zh`, `Compatible-Mods-zh` etc. next to the English pages.
- `troubleshooting.md` gained two entries that cost real time here: the 40,000-files / 3.3 GB junction miscount, and how to allowlist a preloader without suppressing the executable category.

<details>
<summary><strong>Earlier releases — 0.3.0 and older</strong> (click to expand)</summary>

## [0.3.0] — 2026-12-01

> **Archive note (recorded 2026-12-01).** The asset on the v0.3.0 page was rebuilt at 08:33 on publish day by a verification run that checked out the default branch (`a918f88`), not the tag (`17e79bf`), so the zip never matched this entry's code; digest `sha256:f2409f9d…`. The workflow now pins `checkout` to the tag and refuses to touch a published asset — see 0.4.0 above. A footnote was appended to that page's body at the time; the page itself was then withdrawn with the rest of the day-one releases, so this entry is now the only record of it.

### Added — save-file portability

A save written with a compression mod is a zstd frame, not XML. Send it to a player who does not have that mod and their game fails to open it. Two tools now make that a solvable problem instead of an explanation.

- **`save_format`** (read-only) — reads the first four bytes of a `.rws` and reports `zstd` / `gzip` / `zip` / `xml`, plus which active mod is responsible (matched on `AmCh.SaveFileCompression`, `Revolus.Compressor`, `Mlie.SavegameCompressor`, `InsertKey.RWSCompressor`, `Keepercraft.RimKeeperSaves`) and what happens on the other side.
- **`save_plain`** — decompresses to a **new** file under `_State\plain\`, leaves the original untouched, and re-reads the output's first bytes to prove it starts with `<?xml`. Handles a UTF-8 BOM, which real saves have and a naive first-byte check rejects. Measured on a real save: 5,280,818 B zstd → 75,175,986 B XML.

### Fixed — `scan_mod` followed directory junctions

`scan_mod` used `RecurseSubdirectories = true` with `AttributesToSkip = 0`. The intent was to see hidden and system files; the effect was to **walk into junctions**, so workshop folders linked under `<version>\Mods\` were counted a second time. A 36,888-file install reported `files: 40000, truncated: true, 3.3 GB` — the real numbers are 36,888 files / 1.66 GB.

The scan now recurses itself, records a junction as `link` (level `review`), and does not descend. Hidden and system files are still reported, because `AttributesToSkip` is no longer used to control either.

### Added — allowlist for `scan_mod`

`ignore` takes comma-separated case-insensitive path substrings, and `<root>\_State\scan_allow.txt` is merged into every call (one per line, `#` comments). This is for files you built yourself or have already vouched for — the alternative is suppressing a whole category, which hides the next real finding too.

### Added — documentation by mod category

- `docs/compat-mods.md` — mods grouped by what they change on disk (save encoding, patch frameworks, preloaders, save manipulation), each with the `packageId`, the conflict set, and the tool that deals with it.
- `docs/external-tools.md` — RimArcho, the workshop, decompilers: which file each one owns and in what order they overwrite each other.

## [0.2.0] — 2026-12-01

### Security — `rimworld-build` no longer executes mod code by default

A mod project can ship a `build.ps1` in its root. `build_mod` used to run it unconditionally, which meant any downloaded mod carrying that file was arbitrary PowerShell one call away. That path is now gated.

- **`build_mod` does not run `build.ps1` unless asked.** It compiles with `csc` and returns the script's `sha256`, byte size, line count and findings under a new `script` field. `method` reads `csc (build.ps1 未执行)`. The resulting DLL is the same; only the script's post-processing is skipped, and `install_dll` covers that.
- New argument **`runProjectScript`** (default `false`) opts back into the project script.
- New argument **`allowUnsafeScript`** (default `false`). When the script grades `dangerous`, `runProjectScript: true` alone returns `method: blocked`, `exitCode: -3` and the matching lines instead of running it.
- New tool **`inspect_script`** — fingerprints a script without executing it: sha256, line count, and two tiers of findings. `dangerous`: download-and-execute, dynamic execution, `-EncodedCommand`, base64 blobs over 200 chars, process/service/registry spawning, reflection loading. `suspicious`: execution policy, writes toward system or startup paths, credential paths, obfuscation. Comment lines are skipped; files over 2 MB are fingerprinted but not line-scanned.
- New tool **`scan_mod`** — lists what does not belong in a mod directory: executables, scripts, double extensions ending in an executable, extensionless `MZ` files, symlinks and junctions (not followed), files over 32 MB, hidden or system attributes, XML with `<!DOCTYPE`/`<!ENTITY`, assemblies outside `Assemblies\`. Verdict: `clean` / `review` / `suspicious`.
- `SECURITY.md` and a new [security model](https://micvchan.github.io/rimworld-mcp/security.html) page document exactly what executes and what does not. The short version: no mod DLL is ever loaded — all assembly analysis goes through `System.Reflection.Metadata`.

### Added

- `docs/security.md` on the Pages site.
- `publish-wiki.ps1` sets a git identity inside the temporary wiki clone, so a fresh `%TEMP%` checkout can commit.

### Fixed

- `publish-wiki.ps1` treated a failed `git commit` as success and printed `Everything up-to-date`. Commit and push now check `$LASTEXITCODE`.

## [0.1.0] — 2026-12-01

First public release. Three MCP servers, 20 tools.

### `rimworld-log`

- `list_logs`, `log_summary`, `log_attribute`, `log_diff`, `log_watch`
- Collapses a six-figure-line log into attributable error signatures, naming the mod behind each one
- Reads `ArchoMonitor.log` / `ArchoMonitor-prev.log` from `*-SaveData`, so a RimArcho session can be analyzed without copying files
- `log_watch` reads by byte offset, so repeat calls on a growing log do not duplicate entries

### `rimworld-loadout`

- `list_mods`, `check_load_order`, `check_save`, `sort_plan`, `sort_apply`, `save_baseline`
- `compat_plan` — grades every enabled mod for a target version: `ready` / `dll_clean` / `xml_only` / `needs_testing` / `broken`
- `compat_pack` — builds an upgraded copy under `_Compat/<ver>/`, rewriting only the copy's `About.xml` and generating a `LoadFolders.xml`; `packageId` is preserved so old saves keep matching
- `save_upgrade` — rewrites `gameVersion`, rebinds legacy `packageId`s inside `modIds` by exact match then normalized same-mod detection, backs up, re-reads to prove the edit landed
- Writes zstd frames with a frame content size, matching what RimWorld produces
- Reports an `environment` block: whether RimArcho is installed, whether it manages this `ModsConfig.xml`, and that its next save will overwrite the ordering written here

### `rimworld-build`

- `config`, `list_projects`, `build_mod`, `api_check`, `check_mod`, `install_dll`, `type_info`, `audit_mods`, `diagnose`
- Static check compares arity, full parameter types and base-class chains, not just member names; Harmony attribute targets are read from the attribute blob
- `audit_mods` caches per DLL by SHA-256, so a second run only re-checks what changed, and writes a full CSV beside the cache
- `strictVersion=true` skips DLLs belonging to another version — the difference between 11871 mixed-version errors and 561 actionable ones
- `diagnose` closes the cross-tool loop: extract type names from a log signature, check the vanilla index, walk every mod assembly for who defines and who references each type, scan patch XML for `Class=`
- Reads `.rimunity` assemblies alongside `.dll` — RimWorld 1.7's renamed mod assembly format, same PE container
- `build_mod` accepts `extraRefs`, so a compat patch can be compiled against another mod's assembly

### Repository

- MIT license
- Bilingual README (`README.md` in English, `README.zh-CN.md`), with screenshots of real output
- CI builds all three projects on push and PR
- Everything runs locally: no network calls, caches under `<RIMWORLD_ROOT>\_State\`, deletable at any time

</details>

[Unreleased]: https://github.com/micvchan/rimworld-mcp/compare/v0.7.0...HEAD
[0.7.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/micvchan/rimworld-mcp/tree/v0.1.0



