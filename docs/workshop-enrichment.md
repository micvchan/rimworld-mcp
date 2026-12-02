---
layout: default
title: Workshop enrichment (online signals)
---

**English** | [中文](workshop-enrichment-zh.md)

## Status: design only, not built

The offline tools work with no network. This page describes the **optional** online layer that would fill the signals an offline scan cannot see. Nothing here is wired into a server yet, and the default stays offline.

**Scope decision.** There is no shared report server and none is planned: nothing uploads, no community report store, no backend to maintain. Online reading only — data comes back to the local machine and stays in the local `_State` cache.

## What it would add

Community threads list red flags that live on the workshop page, not in the mod files:

| # | Red flag | What the online layer would read |
| --- | --- | --- |
| 2 | Private profile, low Steam level | Author profile level and visibility (public / friends-only / private) |
| 3 | Few subscriptions with suspiciously low or high ratings; comments closed | Subscriptions, up/down votes, vote score, views; whether comments are open |
| 4 | One changelog entry but two update dates | Changelog entries versus distinct update dates in the item history |
| — | Public warnings about this author or mod | Forum / thread / comment mentions that name the author, SteamID or mod, with source, date and link; a lead to check, not a verdict |

## Source per signal

| Signal | Source | Access | Notes |
| --- | --- | --- | --- |
| Subscriptions, votes up/down, vote score, views, owner SteamID, tags, created/updated | `ISteamRemoteStorage/GetPublishedFileDetails/v1` (POST) | Public read, no login | Primary source; unlisted / friends-only items return sparse or empty data — record that, do not guess |
| Author level, profile visibility | Profile page `https://steamcommunity.com/profiles/<steamid>/`, or an ISteamUser summary | Page scrape fallback, or Web API that may require a key | A private profile reports `unknown`; a hidden level must not be read as a low level |
| Changelog / version history | The workshop item's changelog page (`filedetails/changelog/<publishedfileid>`) | Page scrape fallback | One note per update, each with its date; count entries and distinct dates |
| Comments open / closed | The item's comments section on the filedetails page | Page scrape fallback | Absence of a comment thread or a "comments disabled" state |
| Public warnings | Public forum / thread / workshop comment search | Read-only web lookup | Only stores source, date, quoted note and URL; does not verify the claim |

API fields are the primary source; HTML scraping fills only the fields the API leaves out, so a page redesign degrades the fallback, not the main data.

## Proposed architecture

- **Abstraction.** An `IWorkshopSource` with one method: `Task<WorkshopInfo?> GetAsync(string publishedFileId, CancellationToken ct)`.
- **Record.** `WorkshopInfo` carries `title`, `ownerSteamId`, `subscriptions`, `votesUp`, `votesDown`, `score`, `views`, `timeCreated`, `timeUpdated`, `profileLevel`, `profileVisibility`, `changelogEntryCount`, `changelogDateCount`, `commentsOpen`, `publicWarnings[]`, `fetchedAt`, and `unavailableReason`.
- **Sources.** `NoopWorkshopSource` returns empty and is the default when networking is disabled or unreachable. `SteamWebWorkshopSource` calls `GetPublishedFileDetails/v1` for the public fields listed below; it only runs when `RIMWORLD_WORKSHOP_ONLINE=1` is set, so the offline path is unchanged.
- **Covered by the API today.** Title, owner SteamID, subscriptions, votes up/down, vote score, views, created/updated timestamps. Profile level/visibility, per-entry changelog dates and comment state are not in this endpoint and stay null until a page fallback is added.
- **Two entry points, one enricher.** The same source feeds both an on-demand MCP read tool (`workshop_info`) and a batch step alongside `ModHealthScan.ps1`; the user picks which to use.
- **Optional key.** A Steam Web API key, if used, is self-applied per user and stored in local config only; there is no central key store. No key falls back to anonymous public reads.
- **Cache (planned, not wired yet).** Per-id JSON under `_State/workshop/<id>.json`, with a TTL. A cache hit never re-hits the network.
- **Isolation.** A fetch or parse error fills `unavailableReason` and leaves the other fields null. The enricher must never throw out to the caller or block an offline scan.

## How it merges with local evidence

- Online facts land in a separate `online` evidence bucket, the same way `runtime` and `命名` signals do.
- They **never set `high` on their own**: an odd vote ratio, a private profile or an online warning is a lead to check, not a verdict.
- Local static evidence (process launch, registry, download, obfuscator) stays the primary high-level trigger; online data only corroborates or contextualizes it.
- Output wording stays factual: "measured X on <version>", never "toxic" or "malicious".

## Related offline signal: declared purpose vs capabilities

An offline scanner can compare what a mod claims to be (name, description, tags) against the capabilities its files actually exercise (network download, process launch, file deletion, registry access, runtime assembly load). A translation or texture pack that does something outside that scope is a mismatch signal; framework and compatibility mods legitimately do more, so this adds weight rather than setting a verdict on its own. This is a static check of declared scope, not a look at what a payload does after it loads.

## Rate limits and rules

- One shared `HttpClient`, ~10 s timeout, low concurrency, backoff on 429 / 5xx.
- Send a descriptive User-Agent; never send cookies or stored login state.
- Do not scrape friends-only or private content; if a profile is private, record that and stop.
- Cache and results stay local; nothing is uploaded.

## Open questions for the maintainer

1. Cache TTL and stale-while-revalidate policy. The other design choices above are settled.

## What stays out of scope

- **Detecting AI-generated covers or text automatically.** This is not a metadata check and the scanner does not do it. On demand, any capable vision / text AI can look at a cover or description and flag AI or machine-translation cues as a weak lead; Doubao is one low-cost option with a free quota, and its automatic mode can lower the quota consumed, down to free within that quota — this page does not endorse any specific product. AI-generated content is not evidence of malice, and a detection is never a verdict.
- **A runtime payload fetched after load.** Offline and metadata checks both miss a payload that only runs in memory; only `check_fingerprint` catches post-baseline file changes. The purpose-vs-capability mismatch above can surface a mod that acts outside its stated scope ahead of time, but it cannot see what arrives later.
- **Proving account ownership or detecting a hijacked author account.** Local and public metadata cannot verify identity; public warnings are recorded as leads with their source, not proof the account was compromised.
