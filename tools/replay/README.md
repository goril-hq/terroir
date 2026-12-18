# Replay of real tool calls

The release gate for any rule change (`docs/development.md`, Release gate): every tool call a real
Project made, replayed through the committed code and the new code, compared verdict by verdict.
Vectors prove the cases someone thought of; the replay proves the ones nobody did.

| Script | Does |
|---|---|
| `extract.mjs <out.jsonl> <transcript-folder>...` | every tool call of Claude Code transcripts as a PreToolUse payload, in time order, with the old hook that refused it, if any |
| `replay.mjs <base-url> <calls.jsonl> <out.jsonl>` | posts each call to a service in enforce mode, records its verdict and latency, ends each session after its last call |
| `compare.mjs <calls.jsonl> <out-committed.jsonl> <out-new.jsonl>` | counts per rule and decision, questions per session, every changed verdict, latency; exits 1 when the new code refuses a call the committed one let through |

**Privacy.** The extracted calls and the replay outputs hold the Project's own text (commands, file
contents, names). Write them to a scratch folder outside this repository, never commit them, and
delete them after the gate. The scripts themselves hold no path or name.

Node.js 20 or later; no package to install.
