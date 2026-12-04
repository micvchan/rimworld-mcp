---
layout: default
title: How we answer issues
---

**English** | [中文](issue-triage-zh.md)

# How we answer issues

This page is for us, not for you: what state every issue has to end in, and what a reply has to contain.

## Three legitimate endings

1. **Fixed** — with a commit, a version, and a way to verify it.
2. **An actionable workaround** — we are not changing this (yet), but there is a path, and the steps are written out.
3. **Explicitly not fixing** — with the reason (design trade-off, out of scope, upstream problem we cannot route around).

**"Please provide more information" is not allowed as a whole round of reply.** If something is genuinely missing, locate what can be located first, then ask the one specific question.

## The three-part reply

### 1. Attribution

Where the reported symptom lands on our side — tool, argument, module, log line, code path. If it is ambiguous, say where the fork is:

> That `Could not load type` is one of two things: the type really is gone in the target version, or it is there and something replaced it. `type_info` on `Verse.PawnRenderer` separates them in one call.

Not acceptable: "this may be a mod conflict" or "check your load order". They already know that.

### 2. The answer

Pick one, and make it concrete:

- **Fixed**: `Fixed in v0.4.0 (commit 806bf18). To verify: ...`
- **Work around it like this**: an exact command or setting they can paste
- **This is intended / won't fix**: why, and what the correct approach is instead

### 3. What we need from them — only if actually needed

Specific, answerable in one go:

- Good: paste the full output of `config`
- Good: paste the `byMod` block from `log_summary`
- Bad: provide more logs
- Bad: check your environment

## Their blocker becomes our work item

The important rule on this page.

- If they are blocked by **something we can change** — tool behaviour, an unhelpful error message, a missing doc page, a counter-intuitive argument name — **fix our side first, then reply.** Do not make them route around our defects.
- If they are blocked by **their environment** (paths, permissions, another author's bug) — give the exact check, and say what to send back if it still fails.
- If they report a bug **we cannot reproduce** — state what we tried, what we got, and where it diverged. Show the uncertainty instead of denying it.

## The triage ledger

`<RIMWORLD_ROOT>\_State\issues\TRIAGE.md` — one row per issue: number, type, what it blocks, our answer, state (`pending` → `located` → `fixed-unverified` → `fixed` / `wontfix`), and whether it has been replied to.

`sync-issues.ps1` creates it once and appends new rows; anything already filled in is never overwritten.

## Never

- "Should work" or "in theory" — if it was not verified, say it was not verified.
- "Out of scope" without an alternative path.
- A time estimate, unless it ships today.
- Quoting the reporter's private paths or usernames back at them.
- Calling a disabled feature a fix.

## Commands

```powershell
cd E:\RimWorldDev\Tools\rimworld-mcp
.\sync-issues.ps1
.\sync-issues.ps1 -Reply 12 -BodyFile .\reply.md -AiDrafted
.\sync-issues.ps1 -Close 12 -Body "Fixed in v0.4.0" -AiDrafted
```

Edit code on the `E:\RimWorldDev\Tools\<proj>` side; `sync.ps1` copies it into the repo. Editing the repo side gets overwritten.
