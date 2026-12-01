---
layout: default
title: Automated test loop
---

# Running a change through the game

Four of the `rimworld-build` tools deal with the game process itself: `game_status`, `game_launch`, `game_stop` and `smoke_test`. They exist because the expensive part of mod work is not writing code — it is **launching the game to find out whether the change broke anything**, over and over.

## What the tools can and cannot do

| capable | not capable |
| --- | --- |
| start the game executable and report the PID | click, drag or type into the game window |
| report whether one or more instances are running, their memory and responsiveness | read what is drawn on screen |
| watch the log from a byte offset and count what appeared *during this run* | decide whether a colony "looks right" |
| close the process gracefully, or kill it when asked | save a game, load a save, or press keys |

The reason is structural, not a missing feature: these are stdio servers. They have no desktop, no window handle and no screen. Anything that needs a cursor is done by the caller — a human, or an agent with desktop automation — and the server's job is to make that step as small and as rare as possible, by telling you *before* you click whether the run is already doomed.

This boundary is deliberate. A server that can inject input stops being "reads your files and prints JSON"; it becomes something that can act on your session. The whole point of the static checks in this toolkit is that you can run them on someone else's mod with no trust at all. That property is worth more than saving a click.

## The loop

```text
game_status                 # is something already running? which exe, which log
build_mod                   # compile
install_dll                 # copy into <mod>\Assemblies (or <mod>\<ver>\Assemblies)
smoke_test confirm:true     # launch, watch the log delta, return a verdict
log_summary (rimworld-log)  # attribute whatever smoke_test flagged
game_stop confirm:true      # leave no process behind
```

`smoke_test` refuses to start when another instance is already running, because two instances fight over `ModsConfig.xml` and over the same log file — the result is unreadable. `dryRun: true` prints the plan (resolved exe, log offset, active mod count, whether it would be blocked) without starting anything.

## Reading the verdict

| verdict | meaning | what to do |
| --- | --- | --- |
| `fail_fast` | the process exited inside the observation window | almost always a startup crash. Take `exceptionTypes` to `log_summary`; do not keep clicking through menus |
| `warn` | the process stayed alive but the log delta contains exception lines | a mod failed to load while the game carried on. Still a failure — attribute it |
| `pass` | alive for the whole window, no exception lines in the delta | proves "it starts and nothing new crashed". Nothing more |

`pass` is deliberately narrow. It says nothing about whether the feature works, whether a UI renders correctly, or whether a save loads. Those need the game actually played.

## The part that is still manual

Visual acceptance — "does this panel appear", "is the tab on the right side", "did the price text overlap" — has to be done by looking. The reliable recipe, learned the hard way:

1. Make sure the game window is on the interactive desktop and is the foreground window. A window on another virtual desktop screenshots as empty and swallows clicks, with no error.
2. Take a fresh screenshot, then derive click positions from **that** screenshot. Never reuse coordinates from an earlier session: resolution, DPI scaling and window position all move them.
3. Clear an input field before typing into it. Appending to existing text is the classic way to get "search returned 0 results".
4. Close the game through the process API (`game_stop`) rather than hunting for the window; it works regardless of which desktop the window is on.

Each of those is a failure that produced no error message, only a wrong conclusion. That is why `smoke_test` reports what it measured and refuses to guess at the rest.

## What this page does not claim

- No claim of "fully automated testing". Startup, build and crash attribution are automated; gameplay and visual checks are not.
- No claim that a clean log means a clean run — plenty of mod bugs are silent until a specific event fires.
- `smoke_test` reads whichever log the install writes (`ArchoMonitor.log` if present, otherwise `Player.log`) and only counts lines matching known error markers. It is a tripwire, not a parser; `rimworld-log` is the parser.
