# Several agent runtimes, and AI usage fitted to the task: design

Status: draft, 2026-12-16. Approach and outline approved by the user in the conversation of
2026-12-16 (runtimes named: Codex and Junie). Builds on the runtime-edge design
(`2026-11-30-runtime-edge-design.md`) and the wall design (`2026-12-09-wall-design.md`). Changes to
SPEC.md and a new ADR are proposed here and made only on the user's word (section 8).

Two parts, built at different times: part A (runtimes) before part B (usage), because part A shapes
the I2 and I4 interfaces and part B needs the data I3 and I4 produce.

## 1. Intent

**Part A.** apdlc must not be tied to one agent framework. The guard today, and the operator later,
must work with Claude Code, OpenAI's Codex and JetBrains' Junie, and adding another runtime must cost
one adapter, not a change to the rules. Why: each Client's AI policy may approve a different tool,
and the work done here must outlive the choice of vendor.

**Part B.** For each piece of work, the system chooses how much AI to spend on it (runtime, model,
effort, number of agents, depth of verification), records what that choice gave, and proposes better
choices from the record. Why: the same seat and budget should deliver more accepted cards, and a
small card should not cost what a hard one does. The target is cost per **accepted** card with
quality held, never tokens or activity (SPEC.md §2 forbids optimizing for those).

## 2. Goals, non-goals, anti-goals

**Goals**

1. A runtime adapter for Codex and one for Junie, beside the Claude Code adapter, all feeding the
   neutral call of the runtime-edge design.
2. A stated **support level** per runtime, with its known gaps, checked against each Project's
   approved runtimes and model providers.
3. The same vectors prove every adapter: a rule change is proved once, for all runtimes.
4. Execution profiles: a table the user approves, mapping a kind of work to runtime, model, effort,
   agents and verification depth, applied through each runtime's own setting.
5. Every card records the profile it used, its cost and its outcome at the gate.
6. A periodic report that measures each profile and proposes changes to the table.

**Non-goals**

- Runtimes other than the three named (each later one is its own slice, with this design's method).
- Calling model APIs directly (ADR 0001 stands: agents run inside a runtime).
- Moving existing skills off Claude Code's plugin format in part A (section 4.6 says how they move).
- Automatic switching without the user (R12 stays APPROVAL by default, ECON-12).
- A runtime with no pre-call hook. None is in scope; one would be `refused` (section 4.2).

**Anti-goals** (a failure even if it works)

- A runtime or model provider used on a Client's work that the Client has not approved, because an
  adapter exists.
- A support level claimed higher than what the runtime really enforces.
- A verdict that differs between runtimes for the same neutral call.
- A profile change that lowers the verification gate or the safety checks to save cost (ECON-11).
- Optimizing a number the user cannot check (estimates presented as measurements).

## 3. Constraints

- **Client AI policy.** ADR 0001 rests on I01 of the first Project: one provider, through one client,
  is the only approved AI there. Codex (OpenAI) and Junie (JetBrains AI, or the user's own key for
  OpenAI, Anthropic, Google and others, or a local model) are each a new route; on a Client's work
  they need that Client's K01 answer, for the runtime and for the model provider behind it.
- **Order already decided.** Hardening, enforce, then the runtime-edge refactor, then I2 code. Part A
  starts after the refactor; it never mixes with a shadow or enforce measurement.
- **Fail closed.** A payload an adapter cannot map is refused. Each adapter must make a failed or
  timed-out hook refuse the call, or state that gap in its level (section 4.2).
- **Native AOT**, no reflection-based dispatch; hook latency must not grow.
- **No account yet** for Codex or Junie (the user, 2026-12-16). The spikes wait for one. Junie Lite
  is free with a JetBrains account, which a Rider licence already gives, so the Junie spike may cost
  nothing; Codex needs a ChatGPT plan or an OpenAI key.

### 3.1 What the runtimes offer (official documentation, read 2026-12-16)

**Codex** (`learn.chatgpt.com/docs/hooks`, formerly `developers.openai.com/codex/hooks`):

- Hooks on by default. Events include `PreToolUse`, `PermissionRequest`, `PostToolUse`,
  `UserPromptSubmit`, `SessionStart`, `SessionEnd`, `PreModelRequest`.
- Locations: system `%ProgramData%\OpenAI\Codex\hooks.json` on Windows, user
  `%USERPROFILE%\.codex\hooks.json`, trusted project `.codex/hooks.json`, plugins. Non-managed hooks
  must be reviewed and trusted (by hash) before they run.
- **Managed hooks:** declared in `requirements.toml`; `[features].hooks = true` pins them on even if
  a user turns hooks off; `allow_managed_hooks_only = true` ignores user, project, session and plugin
  hooks. Managed hooks cannot be disabled from the user's hook browser.
- `PreToolUse` covers shell (`Bash`, `exec_command`), `apply_patch` (several files in one call, the
  patch in `tool_input.command`), MCP calls and other local function tools (`spawn_agent` matches
  `Agent`). Not covered: hosted tools (web search) and direct calls from MCP Apps. The docs add that
  "some specialized tool paths can opt out" and call hooks a guardrail, not a complete boundary.
- Deny by `permissionDecision: "deny"`, the older `decision: "block"`, or exit code 2.
  **`ask` is not supported yet:** Codex marks the hook as failed and **runs the tool**.
- Input carries `session_id`, `transcript_path` (format not stable), `cwd`, `model`,
  `permission_mode`. Default timeout 600 s; the docs do not say a local command hook that fails or
  times out blocks the call.

**Junie** (`junie.jetbrains.com/docs`, pages `junie-cli-hooks`, `junie-cli-configuration`,
`junie-in-air`, all last modified 2026-12-15):

- One agent, several surfaces: the Junie CLI, and JetBrains Air (inside Rider and the other
  JetBrains IDEs, or a desktop app), which runs Junie over the Agent Client Protocol and shares
  `~/.junie` configuration with the CLI. The older "Junie in the IDE AI Chat" surface is listed
  separately.
- Hooks, documented as a stable feature: `SessionStart`, `ModelResolve`, `UserPromptSubmit`,
  `PreToolUse`, `PostToolUse`, `Stop`, `StopFailure`, `SessionEnd`, `PermissionRequest`.
- `PreToolUse` fires before each tool call; it can allow, **ask**, block or deny, rewrite the input,
  add context. Exit code 2 blocks. **`blockOnError: true` fails closed**: a non-zero exit, timeout,
  launch error or configuration error blocks the call. Default timeout 10 s. `apply_patch` (several
  files) is its own tool name. On Windows a hook runs through `cmd /c`.
- **`ModelResolve`** selects a model and effort per workflow phase (plan, implement, review, goal,
  explore), per subagent, and per provider, either in process or from a command's JSON answer.
- Hooks load only from the user file `~/.junie/config.json` or a file passed with
  `--config-location` (or `JUNIE_CONFIG_LOCATION`); project hooks are ignored. **No machine-managed
  layer is documented**, and `--config-default-locations false` skips the user file.
- Providers: JetBrains AI, the user's own keys (BYOK), custom endpoints, local models; `provider` is
  set in configuration and visible to hooks (`when.provider`).
- Command approval, an action allowlist (`~/.junie/allowlist.json`) and brave mode (off, auto, on)
  are Junie's own prompts, not a guard. Sandbox mode is Early Access and not on Windows.

## 4. Part A: several runtimes

### 4.1 Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| A. One adapter per runtime on the runtime-edge neutral call, a support level per runtime with its gaps stated | one adapter slice per runtime; honest about each runtime's limits | **chosen (user, 2026-12-16)** |
| B. A wrapper process around every runtime (apdlc owns its shell and file access, like a sandbox) | uniform guarding, but rebuilds each runtime's tool layer and breaks IDE surfaces | rejected |
| C. Only the wall: no per-runtime hooks, every runtime guarded by tokens held in the service | the wall alone leaves the push paths that only guard rules close (SSH key, Git Credential Manager, the account broker, `tf.exe`'s cache: wall design, accepted risks 4, 7, 8) and every local action open | rejected |

The draft's `writes-only` level (a runtime without hooks, guarded by the wall alone) is dropped for
the reason in approach C, found in review: a runtime that runs as the user can reach those push
paths. Both runtimes in scope have pre-call hooks, so nothing is lost.

### 4.2 Support levels

Each runtime gets one level, recorded in a table in the service (`RuntimeTable`, beside
`ToolTables`) with its known gaps, which the changelog and `docs/security-and-autonomy.md` repeat:

| Level | Meaning | Requires |
|---|---|---|
| `full` | every tool call is judged before it runs, and a session cannot remove the guard | a pre-call hook on every tool path; registration a session cannot remove; a failed hook refuses; ask supported or never needed; the vectors green through the adapter |
| `guarded` | every call the hook sees is judged and fails closed, with gaps stated: some tool paths not hooked, or a registration a session could remove, or no ask | the vectors green through the adapter; each gap listed; the self-protection rule covering the runtime's configuration files |
| `refused` | not allowed on a Project's work | the default for any runtime not yet assessed |

Levels after this design, to confirm by the spikes (section 7):

| Runtime | Level | Gaps that keep it from `full` |
|---|---|---|
| Claude Code | `full` (today, with the machine-managed hooks of 2026-12-09) | |
| Codex | `guarded` | some tool paths may opt out of hooks; no ask; fail closed on timeout not documented (the shim exits 2 when the service is down, so only a hung shim is open). Managed `requirements.toml` makes the registration one a session cannot remove, if the spike confirms it on Windows. |
| Junie (CLI and Air) | `guarded` | hooks only in the user file or a `--config-location` file, so a session could start Junie without them; the self-protection rule refuses edits of `~/.junie/` and that flag through a guarded session, but a session of another runtime or the user's own terminal is not seen |

A Project accepts `guarded` explicitly (4.3). Unattended I4 jobs run only on a `full` runtime
(the designer's call): a job has no user watching for a gap.

### 4.3 Approved runtimes and providers per Project

`project.json` gains `runtimes`: the runtimes this Project approves, the lowest level it accepts, and
the model providers allowed behind each. Default: Claude Code only, as today.

```json
"runtimes": [
  { "runtime": "claude-code", "min_level": "full",    "providers": ["anthropic"] },
  { "runtime": "junie",       "min_level": "guarded", "providers": ["jetbrains-ai"] }
]
```

- A call from a runtime not listed, below its `min_level`, or whose payload names a provider not
  listed (Junie's `provider`, Codex's model provider) is refused, with the reason and the fix. This
  is how a Client's K01 answer becomes a rule.
- The providers must fall within the operator's approved list (I01, narrowed by K01); a `runtimes`
  entry outside it makes the file fail to load (refused, as any bad `project.json`).
- `apdlc doctor` warns when a runtime's configuration (`.codex/`, `.junie/`) is found in a Project
  that does not list it.
- Editing `runtimes` is a guard-file change (asked, as any `.agentic/` change).

### 4.4 Adapters

Each adapter does for its runtime what the Claude Code adapter does (runtime-edge design): maps the
hook payload to the neutral call, writes the verdict in the runtime's answer format, registers its
hooks, and reads its transcripts for `apdlc compare` and the replay.

- **Route.** `/hook/{runtime}/{event}`; today's `/hook/{event}` stays an alias of Claude Code's. The
  shim is the same `apdlc hook` binary with `--runtime`.
- **Neutral call, extended for real needs only.** `apply_patch` (both runtimes) edits several files in
  one call: the neutral edit carries a list of targets, each with its path and new text, each judged,
  the strictest verdict winning (as the batch merge does today). A patch the adapter cannot parse is
  refused. Shell calls name their shell, as today; each adapter finds which shell its runtime used on
  Windows (spike).
- **Unmapped is refused.** Each adapter has its own tool table; a tool name it does not know is
  refused, as `core.tools` refuses an unknown Claude Code tool.
- **Ask.** Junie supports ask: the verdict passes through. Codex does not: the Codex adapter answers
  an `ask` verdict with a deny whose reason says what the user must do (approve in the tower once I2
  exists; until then, do the step by hand). A Codex Project therefore sees more refusals than a
  Claude Code one, and the report counts them.
- **Fail closed.** Codex: the shim exits 2 on any failure of its own. Junie: every apdlc hook entry
  carries `blockOnError: true` and `strictJsonOutput: true`.
- **Registration.** Machine-managed where the runtime allows it (Claude Code's managed settings;
  Codex's `requirements.toml` with `allow_managed_hooks_only` and `[features].hooks = true`), written
  by the elevated service script, never by a session. Junie: the user file, written by the same
  script, and protected by the self-protection rule.
- **Audit.** Every verdict records its runtime and, where the payload gives it, the model and provider.

### 4.5 Proof per adapter

- Every existing vector runs through each adapter: the vector's neutral call is rendered in the
  runtime's payload format, sent through its route, and must give the same verdict (for Codex, an
  `ask` expected becomes a deny, by the rule above). A vector with no meaning for a runtime (a tool
  it does not have) is marked so, with the reason, never skipped silently.
- Adapter vectors of its own: payload shapes, unknown tools, multi-file patches, malformed input,
  a provider not approved.
- Mutations of each adapter (a tool left unmapped, a patch target dropped, the shell misread, ask
  passed through on Codex), each caught.
- The fail-closed path tested with the service stopped and with the shim hung, per runtime.
- A shadow period per runtime in this lab repository first, read with `apdlc compare` through its
  transcript reader. A Client Project that later approves the runtime starts in shadow again, as the
  first Project did (the designer's call).

### 4.6 Skills and the operator (I4)

- The service owns state and decisions; skills only drive (runtime-edge design). I4's jobs start a
  runtime through one interface: `apdlc run --runtime <name> --profile <id>`, one launcher per
  runtime (`claude -p`, `codex exec`, `junie` headless), each admitted by I3; only `full` runtimes
  run unattended (4.2).
- Skills and agents are written once, as runtime-neutral prompt files with a small front matter, in
  a new `skills/` source folder; a build step packages them per runtime (Claude Code plugin; Codex
  plugin and `AGENTS.md`; Junie skills and guidelines). Junie can import Claude Code and Codex
  skills itself, which may make its packaging trivial (spike). The move happens in I4, not before.

### 4.7 Usage accounting per runtime (feeds I3 and part B)

I3 imports usage per runtime: Claude Code through ccusage, Codex from its session logs, Junie from
its `/stats` data or what JetBrains AI reports. Each runtime's quota is its own resource in
`system.db`. Where a runtime gives no usage, its runs count as `unknown` and ECON-05 applies (a
conservative configured limit).

## 5. Part B: AI usage fitted to the task

### 5.1 Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| A. A profile table the user approves, measured per card, with proposals from the record | simple, auditable, slow to adapt; the user stays in the loop (R12) | **chosen (user, 2026-12-16)** |
| B. An automatic router that picks a model per call from a learned score | adapts fast, but switches silently (forbidden by ECON-12) and is hard to check | rejected |
| C. Fixed rules only (cheap model when Constrained, as SPEC §9.4 today) | already specified; never learns, no per-task fit in Normal state | kept as the budget-pressure layer under A |

### 5.2 Execution profiles

A profile names: runtime, model, effort level, maximum parallel agents, verification depth (which
verifiers run at the gate; never fewer than the Project's minimum gate), and its neighbours
`cheaper` and `stronger`, set by hand. Profiles live in the Project's
`.agentic/execution-profiles.json`; the table maps a **work class** to a profile:

- card type (from the board mapping), and
- size class `S`, `M` or `L`, estimated when the spec is written (I4) and labelled an estimate.

```json
{
  "profiles": {
    "light":    { "runtime": "claude-code", "model": "sonnet", "effort": "low",  "agents": 1, "verify": "standard", "stronger": "standard" },
    "standard": { "runtime": "claude-code", "model": "opus",   "effort": "high", "agents": 2, "verify": "standard", "cheaper": "light", "stronger": "deep" },
    "deep":     { "runtime": "claude-code", "model": "opus",   "effort": "max",  "agents": 3, "verify": "extended", "cheaper": "standard" }
  },
  "table": { "defect/S": "light", "defect/M": "standard", "feature/L": "deep", "*": "standard" }
}
```

- At load, a profile naming a runtime or provider the Project does not approve (4.3), or a model
  outside the approved list, makes the file fail to load (fail closed).
- The file is a guard file: changing it is asked, and a change of profile for a work class is an R12
  action.
- **Applied through each runtime's own setting:** Claude Code by the launcher's model and effort
  options; Codex by its configuration profile; Junie by apdlc answering its `ModelResolve` hook
  (which also lets a profile set a different model per phase: plan, implement, review).
- In an interactive session, the profile is a suggestion shown at session start for the card in hand
  (a `SessionStart` hook's context on all three runtimes); the model actually used, read from the
  hook payloads, is recorded as the profile used.
- The budget states still apply on top (SPEC §9.4): under `Constrained`, the `cheaper` neighbour is
  proposed, never taken silently.

### 5.3 What each card records

The I4 job record gains: work class, profile proposed, profile used, usage per resource (from I3's
`release`), estimated versus actual, gate result at first submission, number of fix rounds,
escalations, and the delivery outcome. Interactive work done in a card's worktree is attributed to
it (economic-controls §6).

### 5.4 The report and the proposals

Each period (default monthly, config), the tower's Reports page shows, per work class and profile:
accepted cards, cost per accepted card per resource, first-pass rate at the gate, fix rounds per
card, escalations per card.

From it, the system proposes changes, never applies them:

- **cheaper:** a work class whose first-pass rate stays above its threshold gets a proposal to try
  the profile's `cheaper` neighbour;
- **stronger:** a work class with fix rounds or escalations above threshold gets a proposal for the
  `stronger` neighbour;
- **trial:** the user may approve a trial (a challenger profile on the next N cards of that class),
  recorded as such and reported against the incumbent.

A proposal compares costs only within one resource (one runtime's quota). Across resources the report
shows API-rate equivalents, labelled as estimates, and makes no proposal from them (anti-goal 5). No
proposal is made from fewer than 5 accepted cards in a cell (config). Thresholds are config with
defaults stated in the economic-controls document.

### 5.5 Success measure

Per period, per Project: cost per accepted card goes down while the first-pass rate does not drop
by more than 5 points from its baseline (config), and escalations per card do not rise. A cost drop
with more fix rounds is reported as a regression, not a saving.

## 6. Where it lands in the roadmap

| Piece | Increment |
|---|---|
| Runtime-edge refactor (already planned) | after enforce, before I2 code |
| ADR 0013 and the decision-log entries (section 8) | first slice of part A, documents only |
| `RuntimeTable`, `runtimes` in `project.json`, route per runtime, multi-file edits in the neutral call | with the refactor, or right after it |
| Junie adapter: spike, adapter, shadow in the lab | after the refactor, once a JetBrains account is set up for it |
| Codex adapter: spike, adapter, shadow in the lab | after the refactor, once an OpenAI account exists |
| Usage import per runtime | I3 |
| Profiles, card records, `apdlc run --runtime --profile`, neutral skills | I4 |
| Report and proposals | I5 |

## 7. Spikes (before each adapter's code, in this lab repository)

**Codex**

1. The tool paths that skip `PreToolUse` on Windows, listed from a captured session.
2. A captured payload per tool kind, against the documented schema.
3. `requirements.toml` on Windows: where it lives, that `allow_managed_hooks_only` and the pinned
   feature hold, and whether a session or a repository file can undo them.
4. What Codex does when the hook hangs past its timeout, or crashes.
5. Which shell Codex runs on Windows, and how the payload says so.
6. Its session log format, for `apdlc compare`, the replay and I3's usage import.

**Junie**

1. A captured payload per tool kind (CLI and Air), including `apply_patch` and MCP calls.
2. That hooks in `~/.junie/config.json` run in Air sessions inside Rider, not only in the CLI.
3. `blockOnError` with the service stopped and with the shim hung.
4. Whether any configuration can be made machine-wide (JetBrains Air Gateway or another
   organization setting), which would make Junie `full`.
5. The `ModelResolve` answer from a command, for part B.
6. Its session logs and `/stats`, for `apdlc compare` and usage import.

## 8. Changes proposed to the record (on the user's word)

- **SPEC.md** (the user's text):
  - a functional requirement: "The system MUST work with more than one agent runtime through
    adapters; each runtime has a stated support level and its known gaps; a runtime and its model
    provider are used on a Project's work only if the Project approves them at that level", with an
    acceptance test (same vectors, same verdicts, through each adapter; a call from an unapproved
    runtime or provider refused);
  - §2 success metrics: add "cost per accepted card, by work class, with the first-pass rate held";
  - §9: an ECON requirement for execution profiles (approved table, proposals only, never below the
    gate, recorded per card).
- **ADR 0013, agent runtimes behind adapters**, amending ADR 0001's decision (one runtime) and keeping
  its reasoning; ADR 0001 stays accepted with a pointer.
- **Decision log**: the approach of each part (2026-12-16), the support levels, `writes-only`
  dropped, the profile table.
- **Roadmap**: the rows of section 6 in the increments' content; when built, a dated entry in `docs/progress-log.md` and the increment's row in the roadmap table.
- **economic-controls.md**: one resource per runtime's quota; the profile thresholds and defaults.

Code does not wait for the SPEC.md text: the first slice records ADR 0013 and the decision-log
entries, and the SPEC.md wording goes in when the user gives it (the designer's call).

## 9. Decided in the conversation

- Runtimes in scope: Codex and Junie, beside Claude Code (user, 2026-12-16).
- Part A before part B (user accepted the order, 2026-12-16).
- Part A: adapters on the neutral call, support levels with stated gaps (approach A).
- Part B: a profile table the user approves, measured per card, proposals only; measured by cost per
  accepted card with the first-pass rate held (approach A).
- No account yet for either runtime (user, 2026-12-16).

**The designer's calls** (to check):

- `writes-only` dropped; levels `full`, `guarded`, `refused`; Codex and Junie `guarded` until the
  spikes say otherwise.
- Codex's `ask` mapped to deny.
- Unattended jobs only on `full` runtimes.
- Providers listed per runtime in `runtimes`, within the approved list.
- Lab shadow first, and a Client Project starts in shadow again.
- `cheaper` and `stronger` set by hand; proposals within one resource only.
- `runtimes` and `execution-profiles.json` as the configuration places; the route
  `/hook/{runtime}/{event}`.
- The 5-card minimum, the 5-point threshold, monthly reports.
- Neutral skills moved in I4; code not waiting for the SPEC.md wording.

## 10. Left to the builder

Type names; how `RuntimeTable` is laid out; how a vector is rendered into each runtime's payload;
whether the size class is a field on the card or derived from the spec; the report's layout in the
tower.

## 11. Amendment after the audit remediation and the CISO assurance designs (2026-12-16)

Decided by the user on 2026-12-16 (master plan `docs/superpowers/plans/2026-12-16-audit-remediation.md`,
decisions R1 to R4):

- **`runtimes` is pinned like the matrix rows** (section 4.3): adding a runtime or a provider, or
  lowering `min_level`, is a loosening, applied only after the user's presence approval
  (`policy.pin`, decision log 2026-12-09) and, on a Project whose Client's CISO approves its policy,
  after a recorded CISO approval of the new policy hash. Until I2, such a change is detected and
  reported as an unapproved policy. This replaces "Editing `runtimes` is a guard-file change (asked)".
- **The audit line format is owned by the CISO chain** (`2026-12-16-ciso-assurance-design.md`): the
  `runtime`, `model` and `provider` fields of section 4.4 are part of it from its phase 1.
- **A CISO-approved raise applies to `full` runtimes only**, unless the approval names a `guarded`
  one; the track record is per runtime.
- **The audit's hook limits hold on every route:** the 8 MiB body limit and the nesting pre-check of
  the audit remediation's P0 apply to `/hook/{runtime}/{event}`.
- **Order:** the audit remediation's P0 and P1 come before enforce and the refactor; its P2 code is
  re-planned on `ToolCall` after this design's phase B.
