---
layout: default
title: Workshop enrichment (online signals)
---

**English** | [中文](workshop-enrichment-zh.md)

## Status: partial implementation

The offline tools work with no network. The optional online layer is partly wired: the Steam Web API source, a per-id local cache and an on-demand MCP tool are in; the default still stays offline.

**Scope decision.** There is no shared report server and none is planned: nothing uploads, no community report store, no backend to maintain. Online reading only — data comes back to the local machine and stays in the local `_State` cache.

## What it would add

Community threads list red flags that live on the workshop page, not in the mod files:

| # | Red flag | What the online layer reads today |
| --- | --- | --- |
| 2 | Private profile, low Steam level | Author level from the profile page; the explicit privacy tier (public / friends-only / private) cannot be read anonymously — a visible level is recorded as `public`, otherwise the field stays null |
| 3 | Few subscriptions with suspiciously low or high ratings; comments closed | Subscriptions, favorites, views; whether comments are open. Up/down votes and vote score are **not** returned by the anonymous endpoint and stay null |
| 4 | One changelog entry but two update dates | Changelog entry count versus distinct update dates, parsed from the changelog page |
| — | Public warnings about this author or mod | Not automated: there is no stable public cross-site search. A warning stays a manual check — any source, date and link recorded are a lead to verify, not a verdict |

## Source per signal

| Signal | Source | Access | Notes |
| --- | --- | --- | --- |
| Subscriptions, favorites, views, owner SteamID, tags, created/updated | `ISteamRemoteStorage/GetPublishedFileDetails/v1` (POST) | Public read, no login | Primary source; unlisted / friends-only items return sparse or empty data — record that, do not guess. Votes up/down and score are not in this anonymous response |
| Author level | Profile page `https://steamcommunity.com/profiles/<steamid>/` | Page scrape fallback | Read from `friendPlayerLevelNum`; a hidden level must not be read as a low level |
| Profile visibility | — | Not readable anonymously | No public field exposes the friends-only / private tier; the code only records `public` when the level and profile render, otherwise null |
| Changelog / version history | The workshop item's changelog page (`filedetails/changelog/<publishedfileid>`) | Page scrape fallback | Entry count from the update headlines; distinct dates from the per-entry `<p id="<unix ts>">` timestamps |
| Comments open / closed | The item's comments section on the filedetails page | Page scrape fallback | Absence of a comment thread or a "comments disabled" state |
| Public warnings | Manual only | Read-only web lookup, not automated | Only stores source, date, quoted note and URL; does not verify the claim |

API fields are the primary source; HTML scraping fills only the fields the API leaves out, so a page redesign degrades the fallback, not the main data.

## Proposed architecture

- **Abstraction.** An `IWorkshopSource` with one method: `Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct)`.
- **Record.** `WorkshopInfo` carries `title`, `ownerSteamId`, `subscriptions`, `favorited`, `votesUp`, `votesDown`, `score`, `views`, `timeCreated`, `timeUpdated`, `profileLevel`, `profileVisibility`, `changelogEntryCount`, `changelogDateCount`, `commentsOpen`, `publicWarnings[]`, `fetchedAt`, and `unavailableReason`.
- **Sources.** `NoopWorkshopSource` returns empty and is the default when networking is disabled or unreachable. `SteamWebWorkshopSource` calls `GetPublishedFileDetails/v1` for the public fields listed below; it only runs when `RIMWORLD_WORKSHOP_ONLINE=1` is set, so the offline path is unchanged.
- **Covered today.** The API fills title, owner, subscriptions, favorites, views, timestamps. The page fallback fills comment state, changelog entry/date counts, and author level. Votes up/down and score stay null (not returned anonymously); the explicit privacy tier stays null.
- **Two entry points, one enricher.** The same source feeds both an on-demand MCP read tool (`workshop_info`) and a batch step alongside `ModHealthScan.ps1`; the user picks which to use. The batch scanner reads the local workshop cache only — it does not make network calls itself.
- **Optional key.** A Steam Web API key, if used, is self-applied per user and stored in local config only; there is no central key store. No key falls back to anonymous public reads.
- **Cache (wired).** Per-id JSON under `_State/workshop/<id>.json`, 24 h TTL, stale-while-revalidate: on a fetch failure an older cached entry is returned marked `stale_revalidate_failed`; transient failures are not written back to the cache. If the cache directory or ledger is unavailable, the layer skips the cache and calls the inner source directly; that result is not cached.
- **Isolation.** A fetch or parse error fills `unavailableReason` and leaves the other fields null. The enricher must never throw out to the caller or block an offline scan.

## How it merges with local evidence

- Online facts land in a separate `online` evidence bucket, the same way `runtime` and `命名` signals do.
- They **never set `high` on their own**: an odd vote ratio, a private profile or an online warning is a lead to check, not a verdict.
- Local static evidence (process launch, registry, download, obfuscator) stays the primary high-level trigger; online data only corroborates or contextualizes it.
- Output wording stays factual: "measured X on <version>", never "toxic" or "malicious".

## Related offline signal: declared purpose vs capabilities

The offline scanner compares what a mod claims to be (name, packageId) against the capabilities its files actually exercise (network download, process launch, file deletion, registry access, runtime assembly load). A translation or texture pack that does something outside that scope is a `越界` (out-of-scope) weak signal; framework and compatibility mods legitimately do more, so this adds weight rather than setting a verdict on its own. This is a static check of declared scope, not a look at what a payload does after it loads. Purpose is classified from the name/packageId only — description words like "translation cleanup" do not make a utility mod a translation pack.

## Rate limits and rules

- One shared `HttpClient`, ~10 s timeout, low concurrency, backoff on 429 / 5xx.
- Send a descriptive User-Agent; never send cookies or stored login state.
- Do not scrape friends-only or private content; if a profile is private, record that and stop.
- Cache and results stay local; nothing is uploaded.

## Open questions for the maintainer

1. Cache TTL and stale-while-revalidate policy — settled: 24 h TTL, stale served on revalidate failure. Author level and changelog counts are now filled from page fallbacks; the explicit privacy tier and vote/score numbers remain unavailable anonymously and are left null by design.

## What stays out of scope

- **Detecting AI-generated covers or text automatically.** This is not a metadata check and the scanner does not do it. On demand, any capable vision / text AI can look at a cover or description and flag AI or machine-translation cues as a weak lead; Doubao is one low-cost option with a free quota, and its automatic mode can lower the quota consumed, down to free within that quota — this page does not endorse any specific product. AI-generated content is not evidence of malice, and a detection is never a verdict.
- **A runtime payload fetched after load.** Offline and metadata checks both miss a payload that only runs in memory; only `check_fingerprint` catches post-baseline file changes. The purpose-vs-capability mismatch above can surface a mod that acts outside its stated scope ahead of time, but it cannot see what arrives later.
- **Proving account ownership or detecting a hijacked author account.** Local and public metadata cannot verify identity; public warnings are recorded as leads with their source, not proof the account was compromised.
