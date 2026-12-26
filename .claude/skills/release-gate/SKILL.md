---
name: release-gate
description: The release gate of terroir - replay every real tool call of the first Project through the released version and the new code on two scratch services, compare, and judge (zero new refusals, about one question per session at most, p99 under 100 ms). Use before every release, on every pull request that changes PowerShell or shell reading (src/Terroir.Core/Shell), and when asked to run, check or classify the release gate.
---

# The release gate

Vectors prove the cases someone thought of; the gate proves the ones nobody did. One command,
`tools/replay/gate.mjs`, does it end to end: extract (or reuse) the calls, start two scratch
services in enforce mode, replay, compare, write the summary, stop both services and delete their
state. Background: `tools/replay/README.md`, `docs/development.md` (Release gate).

## When

- **Every release**, before the tag, with a fresh extraction (the newest sessions count).
- **Every pull request that changes PowerShell or shell reading** (`src/Terroir.Core/Shell/`), before
  it merges. Advised for any other change under `src/Terroir.Core/Rules/`.

## What it never touches

The installed service (its port 27613, its socket, its `service.json`, its data root, its Windows
service registration) and the `terroir` container, or their `apdlc` forms on a machine not migrated
yet. The driver starts its own processes from the binaries it is given, with `TERROIR_LISTEN`,
`TERROIR_DATA` and `TERROIR_PACKS` of its own (`APDLC_*` for a released version below v0.4.0, which has
the old name) and every other `TERROIR_*` and `APDLC_*` variable removed, refuses a port where anything
already listens (another gate, often: then wait for it, or pass `--ports`), and stops what it started,
even on an error.

## Privacy

The calls, the replay outputs, the baselines and the summary hold the Project's own text. They live
under the scratch folder, `<os temp>/terroir-gate` by default (`--scratch` moves it), which the
driver refuses inside this repository. The transcript folder is a parameter (Claude Code's
`projects/<encoded Project path>` folder of the first Project): never write it into a file of this
repository. Nothing of a run goes into a commit, a pull request or a document except the summary's
line for the progress log, which holds counts only. A refusal worth a vector is rewritten with
synthetic names (`someone`, `example`) first.

## Steps

All commands in Git Bash, from the worktree of the change. `<scratch>` is a folder outside the
repository (for example `$TEMP/terroir-gate-bin`), apart from the driver's own scratch folder.

1. **Build the new code**:
   `dotnet build src/Terroir.Cli -c Release -o <scratch>/bin-new --disable-build-servers`.
2. **The released version** is the published binary: with `--base-version <X.Y.Z>` and no
   `--base`, the driver downloads `terroir-<X.Y.Z>-<rid>` (`apdlc-<X.Y.Z>-<rid>` below 0.4.0) with
   `gh` from `--base-repo <owner/repo>`
   (default: this clone's origin; give the archive repository for a version released there),
   checks it against the release's `SHA256SUMS`, and keeps it under `<scratch>/bins/`. A digest
   that does not match deletes the download and stops the gate. These are the bytes the installed
   service runs, so nothing is built. **Only when no binary is published** (the driver says so),
   build the released commit and give `--base`:
   `mkdir -p <scratch>/base-src && git archive <released commit> | tar -x -C <scratch>/base-src`, then
   `dotnet build <scratch>/base-src/src/Terroir.Cli -c Release -o <scratch>/bin-base --disable-build-servers`
   (the project is `src/Apdlc.Cli` in a commit from before the rename; the driver asks the binary
   which program it is).
   Then `dotnet build-server shutdown`.
3. **Run the gate.** The packs are the installed service's (`terroir doctor`, or its `service.json`).
   - A release, or the first gate after one:
     `node tools/replay/gate.mjs --transcripts <transcript folder> --base-version <X.Y.Z> [--base-repo <owner/repo>] --new <scratch>/bin-new --packs <packs> --label <branch or commit>`
   - A pull request later in the cycle, on the kept extraction and the stored baseline (no base
     build, one replay instead of two):
     `node tools/replay/gate.mjs --calls latest --base-version <X.Y.Z> --new <scratch>/bin-new --packs <packs> --label <branch or commit>`

   It prints each criterion and the summary's path (`<scratch folder>/run-<stamp>/summary.md`).
   Exit 0: the gate passes; 1: it fails; 2: a usage or setup error (nothing was judged). A full
   replay is long (tens of thousands of calls, about 5 ms each): run it in the background and wait
   for it to exit, never on a fixed sleep.
4. **Read the summary.** The pass criteria:
   - **zero new refusals**: no call the new code refuses (deny, ask or an error) that the released
     version let through;
   - **questions**: no more per session than the released version asks, or at most one per
     session, the goal the product works toward (the summary gives both rates, and the asks that
     are new or gone). The goal alone is not a gate: v0.3.0 asks about 12.6 (decision log
     2026-12-19);
   - **p99 latency under 100 ms** for the new code, measured alone (it is replayed first, the
     released version after).
5. **On a failure, classify every new refusal** in the summary's list of changed verdicts:
   - a **real catch**: keep it, and say so in the progress log;
   - a **false block**: a generic vector first (`tests/vectors/core/gate-false-blocks.json`, the
     `rule-slice` method), then the fix, in the **intent layer**: the rules read what an agent
     normally writes, and a spelling seen in real use is not a gap (`docs/known-gaps.md`, its
     introduction; decision log, 2026-12-17, the two layers). A fix that would open a spelling goes
     into `docs/known-gaps.md`; one that changes a P0 decision waits for the user's ruling.

   Not a failure of the code:
   - a **standby gap**: a deadline refusal (`core.deadline`, or a rule stopped by the deadline)
     caused by the machine sleeping during the call. The driver retries every deadline refusal once,
     alone; one the retry does not repeat is counted with the retry's verdict and its latency is
     left out. A deadline refusal that repeats is real (a command too slow to read) and counts;
   - **baseline drift**: a stored baseline is a snapshot. The Project configuration is part of its
     key, but files a command reads (a script, a git state) may have changed since. When a changed
     verdict looks like that, re-run with `--fresh-baseline` before classifying;
   - an **error** verdict on many calls: a scratch service stopped; re-run.
6. **Record** the slice in `docs/progress-log.md`: the summary's quoted line (counts only), the
   classes of what was refused in generic words, and the gate's result. A release notes it in the
   release's pull request too.
7. **Clean up.** Delete the run folder once every refusal is classified (`rm -rf <run folder>`), and
   `<scratch>` with its builds. After the release, `node tools/replay/gate.mjs --forget` deletes the
   whole scratch folder, baselines included (it refuses a folder holding anything the gate did not
   make). Check that nothing listens on the gate's ports and that no `terroir.exe` or `apdlc.exe` from a
   scratch folder runs (the installed service's own process stays). Say what you stopped and deleted.

## The baseline

The released version's verdicts do not change, so its replay is kept in
`<scratch folder>/baselines/base-<version>-<key>.jsonl`, the key a hash of the calls file, the
packs and every `.agentic/` folder the calls resolve to. A fresh extraction is kept beside it
(`calls-<hash>.jsonl`, what `--calls latest` finds). Storing a baseline deletes the baselines of
other versions and the extractions no baseline uses. `--fresh-baseline` replays the released
version again and replaces the stored one.
