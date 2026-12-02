# AGENTS.md

Rules for AI agents (and humans) changing this repo. They exist because the failure mode we keep hitting is not a crash — it is a **silent false negative**: a scan that could not read something returns an empty result, and the tool reports "clean".

## Non-negotiable: a failed scan is never a clean scan

- If a scan cannot enumerate, read or parse an input, the result must say so. Add an issue with `Code = "scan-failed"` (severity `warning`) or a `ModResult` with the same code, then continue with the rest.
- If a checker throws, record `Code = "checker-crashed"` with the exception message. Never swallow it into `new List<ApiIssue>()`.
- A `catch` block must do exactly one of these three things:
  1. add a warning to the result (scan/verdict path — preferred),
  2. rethrow (caller can decide),
  3. be a documented best-effort helper (progress display, cache write, human-readable fallback) **with a one-line comment saying why it is safe to ignore**.
- Empty `catch { }` on the verdict path is a bug. `catch { return issues; }` where `issues` is still empty is the same bug.

## Validate at the entry, trust inside

- Validate inputs once, where a tool method starts (`S()` for version strings, the argument guard in each tool). Do not re-check the same value three call frames deeper.
- Internal helpers accept already-validated data. They may assume non-null; if that is not true, fix the caller instead of adding another `if (x is null) return;`.
- No `ArgumentNullException` walls on private methods.

## Do not write code for situations that have not happened

- No defensive branch for "what if the user passes a 3 GB DLL" unless a real case produced it.
- If you think a guard is needed but have no evidence, say so first — state the risk and the cost — and let the maintainer decide. Do not quietly ship it.
- No abstraction until there are at least three real call sites. A helper used twice is a longer way to write the same thing.

## Where the rules do not apply

- MCP tool methods. They may never throw at the protocol layer: catch, convert to `{ ok = false, message = ... }`, and keep the server alive. This is protocol survival, not defensive padding.
- Reading third-party mod files. Mod authors ship broken XML and locked DLLs; per-file `catch { continue; }` is correct there, but the count of skipped files belongs in the output.

## Review checklist before committing

- [ ] Every new `catch` matches one of the three allowed shapes above.
- [ ] Any new "could not read X" path adds a visible warning, not an empty list.
- [ ] No duplicated null/empty checks across layers.
- [ ] `dotnet build -c Release` passes for each touched project; run a real scan against the local install and read the output.
- [ ] New tool → row in `README.md`, `README.zh-CN.md` and `docs/`.

---

## 中文摘要

- 扫描失败绝不等于扫描干净：读不到、解析不了就要在结果里落一条 `scan-failed` 警告，不能返回空列表。
- `catch` 只允许三种形态：写进结果、重新抛出、有注释说明的尽力而为（缓存/进度显示这类）。判定路径上的空 `catch { }` 视为 bug。
- 校验只在入口做一次（`S()`、工具方法开头的参数检查），内部函数信任调用方，不再逐层重复判空。
- 不为没发生过的场景预写防御分支；确实要加，先说清风险和代价，由维护者拍板。
- 不足三个真实调用点不做抽象。
- 例外：MCP 工具方法不能把异常抛到协议层，必须转成 `{ ok = false, message }`；读别人的模组文件允许逐文件跳过，但跳过数量要出现在输出里。
