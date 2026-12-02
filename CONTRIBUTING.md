# Contributing

Thanks for looking. This is a personal toolkit that got published because other people have the same problem, so the bar for a PR is simple: **it fixes a real situation you actually hit.**

## Building

```powershell
git clone https://github.com/micvchan/rimworld-mcp
cd rimworld-mcp
dotnet build -c Release src/RimworldLogMCP
dotnet build -c Release src/RimworldLoadoutMCP
dotnet build -c Release src/RimworldBuildMCP
```

.NET 10 SDK. Windows, because the path resolution assumes the Steam layout and the game's install structure.

There is no test project. Verification means pointing a tool at a real install and reading the output — which is also why bug reports carrying a real log are worth more than one saying "it does not work".

## What is welcome

- A check that stays silent on a real problem. Those are the valuable bugs: a false negative means someone ships a broken mod.
- A false positive with the DLL and the call that produced it. The severity rules are deliberately conservative; if something is reported as `error` and actually runs, that is worth fixing.
- Path resolution for installs that are not the common Steam one.
- Translations of the human-readable strings. They are Chinese right now, and `message` / `verdict` are the only place that leaks into output.

## What is out of scope

- Anything that needs the game running, or that reads memory. This toolkit is static analysis plus file manipulation on purpose.
- Bundling RimWorld assemblies, mod DLLs, Harmony binaries or other people's code. Users supply their own; see "What is not in this repo" in the README.
- Network calls at runtime. Everything is local and stays local.
- "Detect everything." The known limits section exists because pretending to cover cases we cannot check is worse than saying so.

## Style

Match what is there. C# with nullable enabled, `sealed` where it is already used, tool methods returning a single result object with an `ok` flag and a human-readable `message`.

The split that matters: **keys, codes and enum values are English**, because tooling parses them. **`message` and `verdict` are prose** and may be Chinese.

When you add a tool, add its row to the README table and to `docs/`. A tool nobody can find does not exist.

## Submitting

Fork, branch, PR against `master`. Fill in the template honestly — "how you verified it" is the part reviewers actually read.

If your change touches the version-compatibility path (`compat_plan`, `compat_pack`, `save_upgrade`), explain in the PR which real mod and which real save you tested with. Those three tools rewrite other people's files, and the failure mode is a corrupted save.

## Releasing

Merging is not releasing. `[Unreleased]` in both changelogs accumulates until there is a build worth someone downloading, and the maintainer decides when that is — a tag is a promise about a zip, not a routine step after a merge.

When that build exists:

1. Move `[Unreleased]` under a new `## [x.y.z] — YYYY-MM-DD` heading in `CHANGELOG.md` and `CHANGELOG.zh-CN.md`. Both, in the same commit — `make-release-notes.ps1` reads them side by side and warns when one is missing.
2. Run `./make-release-notes.ps1 -Tag vX.Y.Z`. It writes `release-notes.md` (English then 中文); read it before trusting it.
3. `git tag vX.Y.Z && git push origin vX.Y.Z`. The `release` workflow packages the zip, composes the notes and uploads both.

Two rules the history above earned. **A published page is not edited** — a correction goes into that version's entry here as an `Archive note`, and a version line that should never have been public is withdrawn outright rather than rewritten. **A release is built from its tag**, so verification runs must not be `workflow_dispatch` against the default branch: that is how 0.3.0 shipped a zip that never matched its own code.

