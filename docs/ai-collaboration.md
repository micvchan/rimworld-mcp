---
layout: default
title: Built with AI
---

[English](ai-collaboration.md) | [中文](ai-collaboration-zh.md)

# Built with AI

This project is developed jointly by one human maintainer and an AI assistant. That is not a disclaimer buried in a footer — it changes what you should expect from the code, the docs, and the replies you get on an issue.

## Who does what

| | Human (micvchan) | AI assistant |
| --- | --- | --- |
| Decides what gets built | **yes** — scope, priorities, what counts as done | proposes, never decides |
| Writes code | reviews, corrects, rejects | **most of it** |
| Writes documentation | sets tone and language, edits | **most of it**, both English and Chinese |
| Runs the verification | **owns it** — game launches, real saves, real logs | prepares the test, reads the output |
| Answers issues | approves the reply, handles anything sensitive | drafts the analysis and the reply |
| Cuts releases | **yes** — tagging and publishing is manual | prepares the changelog |

The arrangement is deliberate and it has a visible cost: the assistant is faster at breadth (reading 600 mod DLLs, writing 18 documentation pages) and worse at knowing which of two plausible explanations is the real one. The human is the one who says "no, that's not what the log says" — that correction is the part that makes the output trustworthy.

## How you can tell

We do not fabricate authorship. The commits are authored by the human account; the assistant works through it. There is no bot account, because a bot account would only add a second identity to audit without adding information.

Where the assistant's involvement is material, it is stated:

- This page, and the badge in the README.
- Issue replies that were drafted by the assistant say so at the top.
- Documentation written in the assistant's voice (dense, example-first, opinionated about failure modes) is the majority of `docs/`.

## What this means when you open an issue

The workflow is:

1. **The assistant reads it first.** Every new issue is pulled into the maintainer's local workspace, together with its comments, and triaged there — not in the browser.
2. **It tries to reproduce the claim against the actual code and the actual install**, rather than pattern-matching the symptom to a plausible cause. If it cannot reproduce or verify something, it says so instead of guessing.
3. **A fix is prepared and verified** — built, run, measured. "Should work" is not a state this project ships in.
4. **The human reviews it**, and edits anything that overstates what was done.
5. **The reply is posted**, and the same text is what you see here.

Practical consequences for you:

- **Expect a specific answer, not a friendly one.** If your report lacks the version, the tool name, or the log line, the reply will ask for it — that question is the work, not a delay.
- **Expect the reply to name what was wrong in the report**, if something was. Both directions of that correction are useful; the human edits the assistant on exactly this point.
- **You can ask for the human.** Say so, and the assistant stops and hands over. It is not offended and it does not pretend to be the human.
- **A confident wrong answer is a bug.** If a reply asserts something the code does not do, that is worth reporting as an issue, and it will be treated as a real defect rather than a communication problem.

## What the assistant is not allowed to do

These are enforced by the project's own rules, not by good intentions:

- Claim a fix works without a build and a run behind it.
- Invent a log line, a stack frame, a file size, or a version number.
- Modify other people's mods in place. Compatibility work is always a separate assembly or a copy.
- Turn off a feature and call it a fix.
- Publish a reply that misrepresents what changed.

The last one is why replies read the way they do: short, specific, and willing to say "not fixed yet".

## Why bother telling you

Because a project that hides this is asking you to calibrate your trust on a false model. Two things follow from knowing it:

- **The docs are more reliable than the prose suggests.** Every number in them was measured on a real install, and the failure modes described are ones that actually happened.
- **The code is less reliable than a normal maintainer's diff.** Read it before you rely on it in a way that matters. It is MIT and it is small; that is the intended usage.

## Contributing

Contributions are welcome, from humans and from other people's assistants. The bar is the same either way: reproduce the problem, show the measurement, keep the change small. See [CONTRIBUTING.md](https://github.com/micvchan/rimworld-mcp/blob/master/CONTRIBUTING.md).
