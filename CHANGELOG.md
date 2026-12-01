# Changelog

All notable changes to this project. Dates are ISO. Versions follow [SemVer](https://semver.org/): the tool *names* and *argument names* are the public API, and breaking either one bumps the major.

## [Unreleased]

Nothing yet.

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

[Unreleased]: https://github.com/micvchan/rimworld-mcp/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/micvchan/rimworld-mcp/releases/tag/v0.1.0
