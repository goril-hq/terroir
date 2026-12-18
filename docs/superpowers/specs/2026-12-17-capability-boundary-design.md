# Two layers: the intent guard and the capability boundary (design)

Status: draft for the user's approval, 2026-12-17. The direction was decided by the user the same day
("stop P0 after 4c and write the reframe"). Changes to SPEC.md are proposed in section 9 and made only on
the user's word.

## 1. Why

The audit of 2026-12-16 found bypasses of the guard's shell reading, and P0 set out to close them. After
nine added tasks and four tasks at the five-round cap, every review still found new spellings in a real
shell (aliases, line continuations, `trap`, wrappers and runners, PowerShell definitions and reflection,
`cmd /c` carets, word splitting, `kubectl exec`, WMI). Each fix raised the number of false blocks. And
P0 never touched the largest class: interpreters (`python -c`, `node -e`), build tools (`npm run`,
`make`, `dotnet run`), scripts written and then run, and git hooks. A guard that reads command text
cannot see inside those.

This is not a new finding. The decision of 2026-11-29 already set the threat model: the guard must hold
against a session trying to bypass it, through "a wall outside the agent's reach, the parser as early
warning", with what the parser leaves unread (scripts, `npm run`, `subprocess`) "left to the wall". The
audit and P0 drifted towards treating the parser as the boundary. This design states the two layers
plainly, keeps each to its job, and extends the wall where its accepted risks leave it short.

## 2. The two layers

| | Intent layer (the guard's rules) | Capability boundary |
|---|---|---|
| What it is | The hook rules reading each tool call: shell text, file writes, MCP calls | What the agent's process can reach: credentials, network, the service's executor |
| Holds against | An agent doing what agents normally do, including mistakes | A session trying to get around the rules |
| Measured by | False-block rate, the quality of its reasons, coverage of normal agent behaviour | Whether any write is possible without the service, tested adversarially |
| Failure is | A false block (cost: one retry or a question) or a missed early warning | A write that bypasses approval |
| A CISO relies on it for | Nothing alone; it shapes the record and the user's questions | The approval of a row (section 6) |

## 3. Goals, non-goals, anti-goals

**Goals**

1. Every remote or irreversible write a Project cares about (git push, pull requests, board writes,
   check-ins, deploys, cloud and database writes) is possible only through the service, whatever the
   agent types or runs.
2. The intent layer catches the agent's normal behaviour with a false-block rate low enough for enforce,
   and every refusal tells the agent what to do instead.
3. Each row of the autonomy matrix states which layer enforces it, and the CISO report says so.

**Non-goals**

- Making the intent layer complete against a bypassing session. Its known gaps are listed in
  `docs/known-gaps.md` and left to the boundary.
- Protecting against an administrator of the machine, or code running as the service (the wall's
  accepted risk 1 stands).

**Anti-goals**

- A row reported as enforced when only the intent layer covers it.
- A change to how the user works from Rider or their own terminal, beyond what a separate agent identity
  needs.
- A machine-wide change made by a session: the boundary is set up by scripts the user runs, elevated.

## 4. The intent layer

- **P0 stops after Task 4c** (user, 2026-12-17). Bypasses still open after 4c, and Tasks 4d and 4e, go
  to `docs/known-gaps.md` (probe text, shell, what runs, date, the boundary part that closes it) instead
  of new tasks. P0 still does Tasks 5, 5b, 6 and 7: the parser crash and body limit, the slow command,
  the kill switch failing closed, and the records. Those are robustness, not spelling.
- **Enforce** is judged by false blocks and by whether the agent recovers from a refusal on its own, per
  Project (decision D5), not by the number of known gaps.
- **The shared command reader** (audit P2 code ARCH-01, P3 fuzzing) stays planned, after the runtime-edge
  refactor, with a changed goal: fewer false blocks and one reading per call, not completeness.
- **New spellings** found later are added to `docs/known-gaps.md`; a spelling an agent actually used in a
  real session (seen in the audit or a transcript) is fixed in the intent layer, because it is normal
  behaviour, not an attack.

## 5. The capability boundary

### 5.1 What exists or is designed

- **The wall** (`2026-12-09-wall-design.md`): write tokens for board writes, pull requests and check-ins
  live only in the service; a write runs after a presence approval. Machine-managed hooks; the pinned
  policy.
- **Its accepted risks** that this design targets: 4 (the user's live sign-ins: browser, account broker,
  Git Credential Manager), 7 (the SSH key in the user's profile pushes a branch), 8 (`tf.exe`'s cached
  credential). All three exist because sessions run as the user (the wall's constraint "one machine,
  one Windows user").
- **Not covered by the wall at all**: deploys and cloud writes (`kubectl`, `az`, `terraform`, `helm`),
  database writes, and any other credential in the user's profile (kube config, cloud CLI profiles,
  `.npmrc` tokens).

### 5.2 What this design adds

1. **A separate identity for agent sessions.** Agents run as an identity that has no access to the
   user's credential stores: no SSH agent or keys, no Git Credential Manager, no browser profile, no
   account broker token, no kube config, no cloud CLI profiles. Reads it needs (fetch, package restore,
   documentation) use read-only credentials enrolled for that identity, per Client (SEC-15). This closes
   accepted risks 4, 7 and 8 and the uncovered deploy and cloud writes, because the agent has nothing to
   write with.
2. **Egress control for that identity.** Outbound network only to an allowlist per Project: the model
   provider the Client approved (K01, the runtime's `providers`), package registries, read-only git
   hosts, documentation. Writes to git hosts, boards, clouds and databases are not reachable directly.
   Unknown destinations are refused and logged.
3. **The executor grows by kinds.** Writes the agent may propose go through the service as action kinds
   (the wall's sections 2 and 3): the existing git host and board kinds first; deploy, cloud and
   database kinds later, each when a Project needs it, with its own presence rule. A write no kind
   covers stays the user's to do.

### 5.3 Approaches for the agent identity

| | Approach | Trade-off |
|---|---|---|
| A | A second local OS account for agent sessions on the same machine (Windows local user; Linux and macOS user), the runtime started under it | Native tools and the IDE keep working; credential isolation by OS ACLs; egress needs a per-account filter (Windows Filtering Platform rules by user SID, a proxy the account is forced through). Starting Claude Code, Codex or Junie under another account from the user's desktop is the open question |
| B | A container or VM per session (dev container, WSL2 distribution, Windows Sandbox), the worktree mounted in | Strong isolation and simple egress (one network namespace and proxy); Windows-native tools (PowerShell scripts, `tf.exe`, MSBuild) and IDE integration are harder; Docker Desktop is already in use (ADR 0011) |
| C | Keep sessions as the user; rely on the wall and the intent layer (today's plan) | No new work; accepted risks 4, 7, 8 and every deploy and cloud credential stay open to a bypassing session |

**Recommendation:** decide between A and B by a spike (section 8), not now. C is the status quo this
design replaces; it remains what holds until the boundary is built, and the CISO report says so.

## 6. Effect on the CISO track

- Each row of the policy sheet and the report states its **enforcing layer**: `boundary` (the agent has
  no capability to do it except through the service), `intent` (only the guard's rules stand in the way),
  or `none`.
- **A row can be raised to NOTIFY or AUTONOMOUS only when its layer is `boundary`.** Rows at `intent` can
  be at APPROVAL or FORBIDDEN; their track record still counts and is reported.
- Stopped attempts on an `intent` row are reported as early warnings, with the known-gaps count for that
  row stated as a limit.
- This extends the CISO design's section 7.2 (per-runtime levels): with the boundary in place, a
  `guarded` runtime's missing hooks weaken only the intent layer, so the per-runtime raise restriction
  (decision R2) is reviewed when the boundary is built.

## 7. Effect on the order

Proposed (the user's decision R1 and R5 otherwise stand):

1. P0, stopped after 4c, then Tasks 5, 5b, 6, 7; ship.
2. P1 with the rename's Task 1; enforce, per Project, judged by false blocks.
3. **The agent identity spike** (section 8), research only, in parallel with the rename window if it
   touches no branch of this repository (it runs in a throwaway folder).
4. The rename (v0.4.0), the runtime-edge refactor.
5. **I2, extended:** the wall as designed, plus the agent identity and egress control from the chosen
   approach; the CISO track phases after 1 follow, with the enforcing layer per row.
6. Runtimes phase B, P2 code (with the shared reader aimed at false blocks), P3.

Amended by the user on 2026-12-18 (decision log): v0.3.1 ships P0, P1 and the rename's Task 1, then
the rename (v0.4.0) comes before enforce; steps 2 and 4 above read in that order.

## 8. The spike (before any design detail of 5.2)

Questions, each answered on this lab repository with a throwaway account or container, and recorded in
`docs/spikes/`:

1. Can Claude Code (desktop app and CLI), and later Codex and Junie, run a session under approach A's
   second account, with the user's worktree reachable and the user's profile not? What breaks (IDE
   integration, the app's browser pane, MCP servers)?
2. Same under approach B with a dev container and with WSL2: build and test of this repository
   (.NET 11, native AOT), PowerShell, Docker.
3. Egress: can a per-account rule (A) or a container network (B) force all traffic through an allowlist
   proxy, and does the runtime's own model API traffic pass?
4. Which reads need credentials (private package feeds, git fetch over SSH or HTTPS), and how a
   read-only credential is enrolled for the agent identity per Client.
5. The cost in daily use: start-up time, file sharing speed, what the user must do per session.

Every machine-wide step of the spike (creating an account, firewall rules, WSL distributions) is a
script the user reads and runs; a session never does it (the user's rule on machine-wide settings).

## 9. Spec change (on the user's word)

- SEC-16 and SEC-18 gain a sentence: the guard's rules are an early warning; what holds against a
  bypassing session is the capability boundary (the wall, the agent identity, egress control).
- A new requirement, proposed SEC-23: agent sessions on a Client's work run under an identity with no
  write credential for that Client's systems and with egress limited to an allowlist; writes go through
  the service.
- An acceptance test: from a session that bypasses every hook, a push, a board write and a deploy all
  fail for lack of credentials or route.

## 10. Decided and left open

**Decided by the user (2026-12-17):** P0 stops after 4c; the reframe into two layers.

**The designer's calls, for the user to check:** known gaps go to `docs/known-gaps.md` instead of new
tasks; a spelling seen in real agent use is still fixed; enforce judged by false blocks; rows above
APPROVAL only on `boundary`; the spike before choosing A or B; the spike in parallel with the rename;
SEC-23 as worded.

**Left to the spike and the builder:** approach A or B; the egress mechanism; how read credentials are
enrolled; which deploy and database kinds come first.
