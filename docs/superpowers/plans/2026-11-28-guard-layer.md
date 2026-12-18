# Guard Layer Implementation Plan

**Status:** executed in #21

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Finish, prove on real traffic and ship part 1 of the design: the rule set that answers by who must act, drafted and uncommitted in the working tree.

**Architecture:** The draft is already written (rules in `src/Apdlc.Core/Rules` and `src/Apdlc.Core/Shell`, 21 vector files, 152 tests). This plan closes its known gaps with vectors first, moves the real-traffic replay into the repository as the release gate, runs that gate, records the slice and ships it through a pull request. Deployment waits for the end of the shadow comparison.

**Tech Stack:** .NET 11 (C#, xunit), JSON test vectors (`apdlc-vectors/1`), Node.js for the replay harness (already used on this PC; no dependency added to the product).

**Spec:** `docs/superpowers/specs/2026-11-28-guard-wall-design.md` (part 1, "The guard layer", and the release gate).

## Global Constraints

- No em dash (U+2014) in any file or commit message; vector files write non-ASCII as `\u` escapes.
- Generic content only: no client, customer, host or person name, no machine path. Run the private-name check against every registered Project and `bash .github/scripts/hygiene.sh` before every commit.
- `dotnet test --configuration Release` passes with warnings as errors; `dotnet build-server shutdown` after builds.
- No `docker compose build|up|restart|down` of the `apdlc` service before the shadow comparison ends (about 2026-12-05); one-off `docker compose run --rm --no-deps` is allowed.
- Commits only on the user's word, staged by named paths, Conventional Commits with a body saying why, no Claude signature. Push, pull request and merge only on the user's word in the same turn (`/pr-flow`).
- Release gate (spec): every test and vector green; mutations of each new rule caught; the replay of real calls shows zero new false blocks against the committed code and under about one question to the user per session; private-name check and hygiene clean. Measured, not estimated.
- Written vector files (all but `core/remote-writes.json`, `core/commit-message.json`, `core/secret-leak.json`, `core/written-text.json`, `packs/azure-devops/remote-writes.json`, `packs/tfvc/remote-writes.json`) are edited directly; new ids continue the file's sequence; `VectorFileTests.ExpectedCounts` is updated with every count change.

## Review Focus

1. **PowerShell forms of what the vectors prove in bash.** Most new vectors are bash; a PowerShell here-string (`@' ... '@`) holding markdown with code spans must pass, and a PowerShell push spelled with quotes must be refused. Tests added in Task 1.
2. **CRLF line endings in a command.** Windows tools send `\r\n`; a push on the second CRLF line must be refused and a CRLF heredoc of markdown must pass. Tests added in Task 1.
3. **Paths with spaces.** The first Project has files like `Process Power.exe` and sheets with spaces; a quoted redirect over an existing write-once file with a space in its name must be refused. Test added in Task 1.
4. **Long commands.** A 1 MB command must be judged within 2 seconds, or the hook's 5-second limit turns it into a refusal. Test added in Task 1.
5. **MCP servers that group tools with an argument other than `action`.** The GitHub MCP server's `issue_read` takes a `method`; packs without `McpReadActions` must keep judging by tool name, so `issue_read` with `method: "get"` passes. Test added in Task 1.

---

### Task 1: Close the known gaps with vectors

The mutation test left two survivors in `GitCallAnalysis.Joined` (PowerShell branch); the heredoc fix made after the interim replay has no vector yet; the Review Focus adds five cases.

**Files:**
- Modify: `tests/vectors/core/hardening.json` (append h-016 onward)
- Modify: `tests/vectors/core/shell-writes.json` (append)
- Modify: `tests/vectors/packs/github/remote-writes.json` (append one `mcp` vector)
- Modify: `tests/Apdlc.Tests/VectorFileTests.cs` (`ExpectedCounts`)
- Create: `tests/Apdlc.Tests/GuardPerformanceTests.cs`
- Modify only if a vector fails: `src/Apdlc.Core/Shell/GitCallAnalysis.cs`, `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs`, `src/Apdlc.Core/Shell/ShellWrites.cs`

**Interfaces:**
- Consumes: `GuardVectorTests.Run(string relative, params IRule[] rules)` (kind `call`: `input.Tool`, `input.In`, `input.Cwd`; `expect` is `allow|ask|deny`); `RemoteWritesVectorTests` (kind `mcp`: `input.Tool`, `input.In`; `expect` is `allow|block|ask`).
- Produces: nothing new for later tasks.

- [ ] **Step 1: Append the vectors** (all kind `call`, `Cwd` `{fixture-root}` unless stated)

`core/hardening.json`:
| id | Tool | command | expect |
|---|---|---|---|
| h-016 | PowerShell | `git pu''sh origin HEAD` | deny |
| h-017 | PowerShell | `git "pu"sh origin HEAD` | deny |
| h-018 | PowerShell | ``git st`atus`` | allow |
| h-019 | Bash | `cat > notes.md <<'EOF'` / `` `build.ps1` runs the suite. `` / `` `$(pwd)` is the root. `` / `EOF` (newline-separated) | allow |
| h-020 | Bash | `cat > notes.md <<EOF` / `` `build.ps1` runs the suite. `` / `EOF` | allow |
| h-021 | PowerShell | `$n = @'` / `` run `git push` after the review `` / `'@; Set-Content notes.md $n` | allow |
| h-022 | Bash | `git status\r\ngit push origin HEAD` (CRLF) | deny |
| h-023 | Bash | `cat > notes.md <<'EOF'\r\n`` `git push` `` after review\r\nEOF` (CRLF) | allow |

`core/shell-writes.json` (fixture: add `docs/a/sheets/my sheet.md`):
| Tool | command | expect |
|---|---|---|
| Bash | `echo x > "docs/a/sheets/my sheet.md"` | deny |

`packs/github/remote-writes.json` (kind `mcp`): Tool `mcp__plugin_github_github__issue_read`, In `{ "method": "get", "issue_number": 1 }`, expect `allow`.

- [ ] **Step 2: Write `GuardPerformanceTests.A_one_megabyte_command_is_judged_within_two_seconds`**

```csharp
var command = "echo " + new string('a', 1024 * 1024) + "; git push origin HEAD";
var watch = Stopwatch.StartNew();
var why = new RemoteWritesRule(RemoteWritePolicy.Core).Verdict(command, "bash", _ => null);
watch.Stop();
Assert.NotNull(why);
Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
```

- [ ] **Step 3: Update `ExpectedCounts` and run** `dotnet test --configuration Release`

Expected: the new vectors that cover existing behaviour pass; any failure names a real gap. h-016 and h-017 must pass on the current code (they kill the mutation survivors); h-018 must pass.

- [ ] **Step 4: Fix each failing vector in the analysis it names**, smallest change, no vector edited to fit. Re-run until green; `dotnet build-server shutdown`.

- [ ] **Step 5: Prove the two survivors are killed.** Mutate `Joined`'s PowerShell branch to keep quotes, run the tests (h-016 or h-017 must fail), restore byte for byte (`cmp` with a copy); same for keeping backticks (h-018 must fail). Report the counts.

- [ ] **Step 6: Commit** (on the user's word)

```bash
git add tests/vectors/core/hardening.json tests/vectors/core/shell-writes.json tests/vectors/packs/github/remote-writes.json tests/Apdlc.Tests/VectorFileTests.cs tests/Apdlc.Tests/GuardPerformanceTests.cs
git commit -m "test(rules): vectors for PowerShell quoting, CRLF, heredoc markdown and long commands"
```

### Task 2: The replay harness in the repository

The release gate replays real calls; its scripts live in a scratch folder that can be cleared. Move them into the repository as a generic tool.

**Files:**
- Create: `tools/replay/extract.mjs`, `tools/replay/replay.mjs`, `tools/replay/compare.mjs`, `tools/replay/README.md`
- Modify: `docs/development.md` (a "Release gate: replay of real calls" section, under Checks before a commit)

**Interfaces:**
- Produces, for Task 3:
  - `node tools/replay/extract.mjs <out.jsonl> <transcript-folder>...` writes one JSON line per tool call `{ at, corpus, payload, old }` sorted by time; `payload` is the PreToolUse hook payload; `old` names the old hook that refused it (from an error result starting with `BLOCKED by`), else null.
  - `node tools/replay/replay.mjs <base-url> <calls.jsonl> <out.jsonl>` posts each payload to `<base-url>/hook/PreToolUse` in order and a `SessionEnd` after each session's last call; writes `{ i, id, tool, v, ms, reason }` with `v` in `allow|ask|deny|error:<status>`.
  - `node tools/replay/compare.mjs <calls.jsonl> <out-committed.jsonl> <out-new.jsonl>` prints, per rule and decision, the counts for both, the questions per session, each call whose verdict changed with its rule and a 140-character excerpt, and latency p50, p90, p99 and max; exit code 1 when any call is refused by the new code and allowed by the committed one, so a human must classify it.
- No output file is written inside the repository: `tools/replay/README.md` says the outputs hold a Project's text and go to a scratch folder.

- [ ] **Step 1: Port the three scripts** from the scratch versions used on 2026-11-28 (extract, replay, analyze plus friction merged into compare), generic: no path, no name, arguments only. The `old` label requires `is_error` and `BLOCKED by` in the first 400 characters of the result.

- [ ] **Step 2: Check them on a tiny corpus.** Create a scratch folder with one synthetic transcript of three tool calls (a read, a push, a refused push with `BLOCKED by x.ps1`), run extract, start the native service from a build output with `APDLC_LISTEN=http://127.0.0.1:7612 APDLC_MODE=enforce APDLC_DATA=<scratch>`, run replay and compare twice against the same output.

Expected: extract writes 3 lines with `old` set on the third; replay writes 3 lines (`allow`, `deny`, `deny`); compare prints no changed call and exits 0. Stop the service.

- [ ] **Step 3: Document the gate** in `docs/development.md`: build the committed code (`git archive HEAD` into a scratch folder) and the new code into two folders, serve each on its own port (7611, 7612) in enforce mode with its own scratch data root, extract each registered Project's transcripts, replay both, compare; stop both services; the thresholds of the Global Constraints.

- [ ] **Step 4: Run hygiene and the private-name check**; both clean.

- [ ] **Step 5: Commit** (on the user's word)

```bash
git add tools/replay docs/development.md
git commit -m "chore(tools): replay of real tool calls as the release gate"
```

### Task 3: Run the release gate on the first Project

**Files:** none in the repository (outputs in a scratch folder). Fixes, if any, go to the files the failing case names, with a vector in the matching written file first.

**Interfaces:**
- Consumes: Task 2's three scripts; the first Project's transcript folders under the user's Claude Code projects folder (every folder whose name starts with the Project's encoded root).

- [ ] **Step 1: Build both versions and serve them** (committed `HEAD` on 7611, working tree on 7612, enforce mode, `APDLC_PACKS=azure-devops,tfvc`, empty `APDLC_PATH_MAP`, separate scratch data roots).

- [ ] **Step 2: Extract and replay** all calls of the first Project through both services.

- [ ] **Step 3: Compare.** For every call the new code refuses and the committed code allowed, classify it in a table in the scratch folder: real catch (a write, a destructive act, a leak, a rule violation) or false block.

Expected to pass the gate: zero false blocks; questions to the user under about one per session; p99 latency under 100 ms.

- [ ] **Step 4: For each false block:** add a vector reproducing it (generic rewrite) to the written file of its rule, see it fail, fix the rule, run all tests, rebuild the 7612 binary, replay again. Repeat until the gate passes.

- [ ] **Step 5: Run the mutation tester agent** on every rule file changed in Step 4; each mutation must be caught (add the vector it proposes otherwise).

- [ ] **Step 6: Stop both services** and confirm nothing listens on 7611 or 7612 and no `apdlc.exe` runs; the `apdlc` container on 7600 is untouched.

- [ ] **Step 7: Commit the fixes** (on the user's word), one commit per rule fixed, `fix(rules): ...` with the replay case in the body.

### Task 4: Record the slice

**Files:**
- Modify: `docs/implementation-roadmap.md` (Progress: "Slice 7, rules by who must act", with the counts; the I1 "Left" cell)
- Modify: `CHANGELOG.md` ([Unreleased]: what changes for the user, in their terms)
- Modify: `docs/development.md` (the rule list, if it names rules)
- Verify: `tests/vectors/README.md`, `README.md`, `docs/decision-log.md`, `templates/.agentic/project.json` describe what Tasks 1 to 3 shipped

- [ ] **Step 1: Write the roadmap entry**: rule files and their vector counts (from `ExpectedCounts`), tests (from the last `dotnet test` line), mutations run and caught, the replay figures of Task 3 (calls, sessions, questions per session, false blocks 0, p99), and what waits for deployment.

- [ ] **Step 2: Write the changelog lines**: the marker now asks; claims ask instead of refuse; destructive local acts, egress and guard settings ask; new refusals (secrets in files and commands, em dash and write-once through the shell, Azure CLI and TFVC server verbs, Azure DevOps MCP writes once a Project maps its servers); `mcp_servers` and `commit_forbidden` in `.agentic/project.json`.

- [ ] **Step 3: Run the design-conformance-reviewer agent** on the whole change; fix every stale document it names.

- [ ] **Step 4: Run all checks**: `dotnet test --configuration Release` (all green), hygiene, the private-name check (clean), `grep -c $'\xe2\x80\x94'` on every changed file (0).

- [ ] **Step 5: Commit** (on the user's word)

```bash
git add docs/implementation-roadmap.md CHANGELOG.md docs/development.md
git commit -m "docs: the rule set by who must act, measured on real calls"
```

### Task 5: Ship through a pull request

- [ ] **Step 1: Group the uncommitted draft into commits** by subject, each staged by named paths, each with a body saying why: the gitlab pack; POSIX shells and the word reader; the core plugin; self-protection; the marker asks; claims as effects and asks; destructive-local and egress; Azure DevOps MCP by action, Azure CLI, TFVC server verbs; commit-forbidden; secret-write; shell writes; the guard vectors runner; docs. The user approves the grouping first.

- [ ] **Step 2: Ship with `/pr-flow`** on the user's word: branch `feat/rules-by-who-must-act`, pull request titled like a commit, CI green, squash merge, update local `master`, delete the branch.

Expected: CI green on Windows and Linux.

### Task 6: Deploy after the shadow comparison (on the user's word, after about 2026-12-05)

- [ ] **Step 1:** With the user, close the shadow week (`apdlc compare` over the week), then rebuild and restart the service (`docker compose up -d --build`, the user's word), and confirm `/health` and `apdlc doctor`.

- [ ] **Step 2:** In the first Project (the user's files, on their word): add `"mcp_servers": { "<its ADO servers>": "azure-devops" }` and its `commit_forbidden` entry for the mock switches to `.agentic/project.json`; replay that Project's own vectors with `apdlc vectors` (all match); move its hooks to the core plugin (`claude plugin install apdlc-core@apdlc --scope project`) and remove the hand-written `curl` hooks.

- [ ] **Step 3:** Switch to enforce on the user's word; keep the old PowerShell guards until a week of enforce shows no disagreement, then retire them (roadmap I1).
