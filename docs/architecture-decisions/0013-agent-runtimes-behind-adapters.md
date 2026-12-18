# ADR 0013: Several agent runtimes behind adapters, each with a stated support level

Status: accepted (2026-12-16; the user chose approach A, the runtimes in scope, Codex and Junie,
and part A before part B, in the design
`docs/superpowers/specs/2026-12-16-runtimes-and-task-fitted-usage-design.md`, section 9; merged in
#61, amended by its section 11 the same day). Proposed 2026-12-16. The designer's calls this record
contains are AI (design), the user to confirm (design section 9): the levels, with Codex and Junie
`guarded`; `writes-only` dropped; providers listed per runtime; Codex's ask sent as a deny;
unattended jobs only on `full`; the route `/hook/{runtime}/{event}`; shadow in the lab first;
skills made neutral in I4; not waiting for the SPEC.md wording; the R2 exception opens raises
only. Bullets below that carry one are marked "(designer's call, to confirm)".

Amends, without editing it: the decision of ADR 0001 (one agent runtime, Claude Code). ADR 0001's
reasoning stands: agents still run inside a runtime, and the system does not call a model API
itself (design, section 2, non-goals). The runtime-edge rule of 2026-11-30 (decision log: one
adapter for everything specific to Claude Code, a neutral tool call in the core) is the base this
record builds on.

**Requirement.** The design's intent, part A (section 1): the guard, and the operator later, must
work with Claude Code, OpenAI's Codex and JetBrains' Junie, and adding another runtime must cost
one adapter, not a change to the rules, because each Client's AI policy may approve a different
tool and the work must outlive the choice of vendor. I01 of the first Project (one provider,
through one client, is the only approved AI there) and K01 of each Client (its AI policy): a
runtime and the model provider behind it are each a new route on a Client's work and need that
Client's answer (section 3). The SPEC.md requirement the design proposes (section 8) goes in on the
user's word; this record does not wait for it (designer's call, to confirm).

**Decision.**
- **One adapter per runtime, on the neutral call** (sections 4.1 and 4.4). Runtime ids
  `claude-code`, `codex`, `junie`. Each adapter maps its runtime's hook payload to the neutral call,
  writes the verdict in the runtime's answer format, registers its hooks and reads its transcripts
  for the comparison and the replay. The route is `/hook/{runtime}/{event}` (designer's call, to
  confirm); today's `/hook/{event}` stays an alias of Claude Code's. The shim stays the one hook
  binary (`apdlc hook` today), told its runtime.
- **The neutral call grows only for real needs** (section 4.4): `apply_patch` (Codex and Junie)
  edits several files in one call, so the neutral edit carries a list of targets, each judged, the
  strictest verdict winning. A patch the adapter cannot parse is refused. A tool name an adapter
  does not know is refused.
- **A support level per runtime, with its gaps stated** (section 4.2), held in a table in the
  service beside the tool tables:
  - `full`: every tool call is judged before it runs, a session cannot remove the guard, a failed
    hook refuses, ask is supported or never needed;
  - `guarded`: every call the hook sees is judged and fails closed, with each gap listed (tool paths
    not hooked, a registration a session could remove, or no ask);
  - `refused`: not allowed on a Project's work, the default for any runtime not yet assessed.

  Levels after the design, to be confirmed by the spikes (section 7): Claude Code `full` (with the
  machine-managed hooks of 2026-12-09), Codex `guarded`, Junie (CLI and Air) `guarded`, any other
  runtime `refused` (designer's call, to confirm).
- **Each Project approves its runtimes and their model providers** (section 4.3): `runtimes` in
  `.agentic/project.json`, each entry naming a runtime, the lowest level the Project accepts
  (`min_level`) and the providers allowed behind it. Default: Claude Code only, as today. A call
  from a runtime not listed, below its `min_level`, or naming a provider not listed is refused with
  the reason and the fix: this is how a Client's K01 answer becomes a rule. Providers must fall
  within the operator's approved list (I01, narrowed by K01), or the file fails to load. A Project
  accepts `guarded` explicitly. `runtimes` is pinned like the matrix rows: adding a runtime or a
  provider, or lowering `min_level`, is a loosening (section 11; decision log 2026-12-16). Providers
  listed per runtime: designer's call, to confirm.
- **Ask** (section 4.4): Junie supports it, so the verdict passes through. Codex does not (it marks
  the hook failed and runs the tool, section 3.1), so its adapter answers an ask with a deny whose
  reason says what the user must do (designer's call, to confirm).
- **Fail closed per runtime** (section 4.4): Codex's shim exits 2 on any failure of its own; every
  Junie hook entry of the guard carries `blockOnError: true` and `strictJsonOutput: true`.
- **Registration** (section 4.4): machine-managed where the runtime allows it (Claude Code's managed
  settings; Codex's managed `requirements.toml` with `allow_managed_hooks_only` and
  `[features].hooks = true`), written by the elevated service script, never by a session. Junie has
  no machine-managed layer: its user file is written by the same script and covered by the
  self-protection rule.
- **Unattended jobs run only on a `full` runtime** (sections 4.2 and 4.6): a job has no user
  watching for a gap (designer's call, to confirm). A CISO-approved raise applies to `full`
  runtimes only, unless the approval names a `guarded` one (section 11, decision R2). That
  exception concerns raises only: a CISO approval naming a `guarded` runtime never lets unattended
  jobs run on it (designer's call, to confirm).
- **Every verdict records its runtime**, and the model and provider where the payload gives them,
  in the audit line format the CISO chain owns (sections 4.4 and 11).
- **The same vectors prove every adapter** (section 4.5): each vector's neutral call is rendered in
  the runtime's payload, sent through its route, and must give the same verdict (for Codex, an
  expected ask becomes a deny). A vector with no meaning for a runtime is marked so, with the
  reason, never skipped silently.

**Alternatives** (design, section 4.1).
- A. One adapter per runtime on the neutral call, a level per runtime with its gaps stated: chosen
  (the user, 2026-12-16).
- B. A wrapper process around every runtime, the service owning its shell and file access like a
  sandbox: uniform guarding, but it rebuilds each runtime's tool layer and breaks the IDE surfaces.
  Rejected.
- C. Only the wall, no per-runtime hooks, every runtime guarded by write tokens held in the service:
  rejected, because a runtime that runs as the user can still reach the push paths that only guard
  rules close (SSH key, Git Credential Manager, the account broker, `tf.exe`'s cache: wall design,
  accepted risks 4, 7, 8) and every local action. For the same reason the first draft's
  `writes-only` level (a runtime without hooks, guarded by the wall alone) is dropped (designer's
  call, to confirm); both runtimes in scope have pre-call hooks, so nothing is lost.

**Trade-offs.**
- For: a Client that approves Codex or Junie, and not Claude Code, can still be served under the
  same rules; the work outlives the choice of vendor; a rule change is proved once, for all
  runtimes; each runtime's limits are stated rather than hidden (design, anti-goal 2).
- Against: one adapter slice and one spike per runtime, each waiting for an account (section 3); a
  Codex Project sees more refusals than a Claude Code one, since every ask becomes a deny (section
  4.4); Codex may let some tool paths skip its hook, does not hook hosted tools, and does not
  document that a hung hook blocks (section 3.1); Junie's hooks live in a user file, so a session of
  another runtime or the user's own terminal could start it without them (section 4.2); each
  runtime's transcripts need their own reader for the comparison and the replay (section 4.4).

**Costs** (section 3). Codex needs a ChatGPT plan or an OpenAI key: new spend. Junie Lite is free
with a JetBrains account, which a Rider licence already gives, so the Junie spike may cost nothing.
No account exists yet for either (the user, 2026-12-16); the spikes wait for one. Each runtime's
quota becomes its own resource, its usage imported in I3; where a runtime gives no usage, ECON-05's
conservative limit applies (section 4.7).

**Security and privacy.**
- Each runtime, and each model provider behind it, is a new route under a Client's AI policy
  (section 3): on a Client's work it needs that Client's K01 answer, for the runtime and for the
  provider. An adapter existing approves nothing (design, anti-goal 1); only the Project's
  `runtimes` does.
- Codex's gaps (sections 3.1 and 4.2): tool paths that may opt out of hooks, hosted tools and calls
  from MCP Apps not covered, no ask, fail closed on a hook timeout not documented (the shim exits 2
  when the service is down, so only a hung shim is open). Managed `requirements.toml` makes its
  registration one a session cannot remove, if the spike confirms it on Windows.
- Junie's hooks load only from the user file or a `--config-location` file, and no machine-managed
  layer is documented (section 3.1): the self-protection rule refuses edits of `~/.junie/` and that
  flag through a guarded session, but a session of another runtime or the user's own terminal is
  not seen. Junie's own command approval, allowlist and brave mode are its prompts, not a guard.
- The audit's hook limits (the 8 MiB body limit and the nesting pre-check) hold on every runtime's
  route (section 11).
- Each new runtime runs in shadow in this lab repository first, read with the comparison through its
  transcript reader; a Client Project that later approves the runtime starts in shadow again
  (designer's call, to confirm; section 4.5).

**Migration.** Nothing changes for Claude Code: the old route stays its alias, and an audit line
without a runtime is Claude Code's (sections 4.4 and 11). Order (sections 3 and 6; decision log
2026-12-16, R1): enforce, then the runtime-edge refactor, then the runtime layer (the level table,
`runtimes`, the route per runtime, multi-target edits), then the adapters one at a time, Junie and
Codex, each after its account and its spike (section 7). Skills and agents stay in Claude Code's
plugin format until I4, where they become runtime-neutral prompt files packaged per runtime
(section 4.6; designer's call, to confirm). Plan: `docs/superpowers/plans/2026-12-16-runtimes.md`.

**Reason.** Each Client's AI policy may approve a different tool, and the work done here must
outlive the choice of vendor (section 1); adapters with stated levels do that without rebuilding
each runtime's tools (B) or leaving local push paths open (C).

**Revisit when.** Junie gains a machine-managed configuration layer (it could then reach `full`,
spike 4 of section 7); Codex supports ask, or documents that a failed or hung hook blocks the call;
a spike contradicts a stated level or gap; a runtime with no pre-call hook is wanted (out of scope
today, it would be `refused`, section 2).
