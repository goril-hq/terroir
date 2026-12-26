# Replay of real tool calls

The release gate for any rule change (`docs/development.md`, Release gate): every tool call a real
Project made, replayed through the released version and the new code, compared verdict by verdict.
Vectors prove the cases someone thought of; the replay proves the ones nobody did. The procedure,
when to run it and what to do on a failure: the `/release-gate` skill (`.claude/skills/release-gate/SKILL.md`).

| Script | Does |
|---|---|
| `gate.mjs` | the whole gate in one command: extracts (or reuses) the calls, starts the released version and the new code as two scratch services (enforce mode, ports 7611 and 7612, own data roots), replays, compares, writes the summary, stops both services and deletes their state; keeps the released version's replay as a baseline and reuses it (its options: the comment at the head of the file) |
| `names.mjs` | the names of the two programs a gate may run, `terroir` and, below v0.4.0, `apdlc`: release file, binary, variables. Its tests: `node --test tools/replay/names.test.mjs` |
| `extract.mjs <out.jsonl> <transcript-folder>...` | every tool call of Claude Code transcripts as a PreToolUse payload, in time order, with the old hook that refused it, if any |
| `replay.mjs <base-url> <calls.jsonl> <out.jsonl>` | posts each call to a service in enforce mode, records its verdict and latency, ends each session after its last call |
| `compare.mjs <calls.jsonl> <out-committed.jsonl> <out-new.jsonl>` | counts per rule and decision, questions per session, every changed verdict, latency; exits 1 when the new code refuses a call the committed one let through |

The usual run:

```
node tools/replay/gate.mjs --transcripts <transcript folder> --base-version <X.Y.Z> [--base-repo <owner/repo>] --new <new build> --packs <packs>
node tools/replay/gate.mjs --calls latest --base-version <X.Y.Z> --new <new build> --packs <packs>
```

A released version below v0.4.0 is `apdlc`: `--base-version` downloads it under that name, and it runs
with `APDLC_*` variables only, the new code with `TERROIR_*` only. With `--base <file or folder>` the
binary says itself which program it is (its `version` output).

The first replays both versions and stores the released one's verdicts; the second, later in the
same release cycle, replays only the new code against the stored baseline. Exit 0 when the gate
passes, 1 when it fails, 2 on a usage or setup error.

**Privacy.** The extracted calls, the replay outputs, the baselines and the summary hold the
Project's own text (commands, file contents, names). `gate.mjs` writes them under its scratch folder
(`<os temp>/terroir-gate` by default, `--scratch` to move it) and refuses one inside this repository.
Never commit them; delete each run folder after the gate, and the whole scratch folder
(`gate.mjs --forget`) after the release. The scripts themselves hold no path or name.

Node.js 20 or later; no package to install.
