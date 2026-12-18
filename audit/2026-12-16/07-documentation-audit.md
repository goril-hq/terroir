# Documentation Audit

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the documentation reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).

## 1. Documentation inventory and hierarchy

### 1.1 Inventory, by class

| Class | Documents | Declared status (fact) |
|---|---|---|
| Normative specification | `SPEC.md` (v3.0) | "Baseline, accepted 2026-11-29. Supersedes 2.2" (SPEC.md:8). Editable only on the user's word (CLAUDE.md). |
| Specification history | `docs/spec-history/2026-10-14-v1-to-v2-review.md`, `2026-11-28-v2.1-to-v2.2.md`, `2026-11-29-v2.2-to-v3.0.md` | historical; referenced by SPEC.md §0.4 |
| Decision records | `docs/decision-log.md` (96 rows, 2026-11-28 to 2026-12-16); `docs/architecture-decisions/0001` to `0012` plus `README.md` | ADRs "accepted"; 0008 and 0011 partly superseded by 0012 (ADR README:17-19); accepted ADRs are never edited, changes go to the decision log (ADR README:29-30, CLAUDE.md) |
| System documents required by SPEC §15.1 | `docs/requirements.md` (v2, 2026-11-29), `architecture.md` (v1.2, 2026-11-29, "approved", "the target design"), `data-model.md` (v2, 2026-11-29), `agent-contracts.md` (v1.1, 2026-11-29), `workflows.md` (v2, 2026-11-29), `security-and-autonomy.md` (v2, 2026-11-29, edited since without a version bump), `economic-controls.md` (v2, 2026-11-29), `implementation-roadmap.md` (v2, 2026-11-29; Progress section updated to 2026-12-16), `acceptance-tests.md` (v2, 2026-11-29, rows edited since) | each carries a version line; none carries a "last verified against code" date |
| Approved designs | `docs/superpowers/specs/2026-11-28-guard-wall-design.md`, `2026-11-29-native-service-install-design.md`, `2026-11-29-spec-3-consolidation-design.md`, `2026-11-30-runtime-edge-design.md`, `2026-12-09-guard-hardening-design.md`, `2026-12-09-wall-design.md` | each "approved by the user on <date>" in its line 3 |
| Notes (not a design) | `docs/superpowers/specs/2026-11-30-work-order-notes.md` | "notes from a design conversation, not a design" (line 3) |
| Implementation plans | `docs/superpowers/plans/2026-11-28-guard-layer.md`, `2026-11-29-native-service-install.md`, `2026-11-29-spec-3-rewrite.md`, `2026-11-30-runtime-edge.md`, `2026-12-09-guard-hardening.md` | no status line; 270 checkboxes, none ticked (DOC-09) |
| Spikes and evidence | `docs/spikes/2026-11-28-i0-container.md`, `2026-11-29-native-service.md`, `docs/phase-0-inventory.md` | evidence, dated; phase-0 cites spec 2.x numbering (historical, acceptable) |
| Guides | `README.md`, `docs/installation.md`, `docs/usage.md`, `docs/development.md`, `tests/vectors/README.md`, `tools/replay/README.md` | no version line; README states v0.3.0 |
| Release record | `CHANGELOG.md` | newest first; release notes source (development.md:158-160) |
| Configuration templates | `templates/.agentic/` (`project.json`, `autonomy-policy.json`, `economic-policy.json`, `client.json`, `objectives.md`, `questionnaire-answers.md`) | required by SPEC §15.1 and §15.2 |
| Working rules for AI sessions | `CLAUDE.md`, `.claude/skills/pr-flow`, `.claude/skills/rule-slice`, `.claude/agents/mutation-tester.md`, `.claude/agents/design-conformance-reviewer.md` | process documents |

Fact: a second copy of the whole tree exists in `.claude/worktrees/<name>/` (a git worktree,
detached at 5cf217d, git-ignored by `.gitignore:31`). It is not part of the repository but doubles
every search hit in the working folder (DOC-12).

### 1.2 Precedence, as the project itself states it

Derived only from explicit statements (fact), then completed where the documents are silent
(opinion, marked).

1. **`SPEC.md`**: normative (SPEC §0.1, §1.3; README "normative"). Changes need the user's approval
   and a version bump.
2. **Decision log and ADRs**: what was decided to meet the spec. An accepted ADR is not edited; a
   later decision-log row amends or supersedes it (ADR README:29-30; e.g. decision-log rows of
   2026-11-28 "refines ADR 0002", 2026-12-09 "ADR 0006 and 0009 amended", "ADR 0004 departure").
   Between two rows, the later row wins where it says "replaces", "supersedes" or "extends"
   (several rows say so explicitly).
3. **Approved designs** (`docs/superpowers/specs`): approved with a date; their decisions are
   copied into decision-log rows that cite them. Opinion: they rank below the decision log, since the
   log rows reference them and sometimes revise them (e.g. decision log 2026-11-29 "Presence releases
   a write token", "the guard-wall design's proposal, revised").
4. **System documents of §15.1**: `architecture.md` declares itself "the target design" and points to
   the roadmap Progress for what is built (architecture.md:8-9). `requirements.md` is the spec's
   designated "status of every requirement" (SPEC §15.1), but status in practice lives in the roadmap
   Progress and `acceptance-tests.md` (SPEC-10).
5. **What is built**: roadmap Progress is the declared source (CLAUDE.md "Where it stands"); the
   CHANGELOG is the user-facing record per release.
6. **Plans**: execution aids; superseded by what was merged (opinion: there is no statement).
7. **Guides**: `usage.md` and `installation.md` describe the shipped CLI; README summarizes.
8. **History and evidence**: spec-history, spikes, phase-0 inventory; never authoritative for
   current behaviour.

Conflicts in the hierarchy (fact, detailed in the findings):

- `requirements.md` is designated by SPEC §15.1 as the status of every requirement, but covers FR
  and UR only and has not been updated since 2026-11-29; the roadmap Progress and
  `acceptance-tests.md` carry the real status (SPEC-10).
- `architecture.md` and `security-and-autonomy.md` (rank 4) contradict decision-log rows of
  2026-11-30 and 2026-12-09 (rank 2) about how approved writes execute, where hooks are registered
  and how the policy is loaded (DOC-01, SPEC-02).
- `security-and-autonomy.md` contradicts itself on the slice (b) residuals (DOC-02).
- Code comments name three different increments for the move from JSON files to SQLite
  (ControlStore.cs:31 "I3", Dispatcher.cs JsonLinesAuditSink summary "I4", decision-log.md:102
  "SQLite starts with I2's records") (SPEC-05).

### 1.3 Outdated documents (summary)

| Document | Outdated where (fact) | Finding |
|---|---|---|
| `docs/architecture.md` v1.2 (2026-11-29) | approved-write flow (line 90-92), kill switch (118-120), no route tiers, nonce door, wall executor, managed hooks or runtime-edge adapter; `client.json` "checked by apdlc doctor" (126) | DOC-01, SPEC-06, SPEC-03 |
| `docs/security-and-autonomy.md` | residuals "until slice (b)" (75-77) after slice (b) merged; error handling wording (47-48); "loaded by hash and audited" (11); writer sessions limit (256); SEC table without status | DOC-02, SPEC-02 |
| `docs/requirements.md` v2 | Plan column (FR-020 "per-Project databases", FR-030 "I4" while claims ship in I1); glossary "Pack: a plugin" (78) | SPEC-10, DOC-07 |
| `docs/data-model.md` v2 | only the future SQLite schema; nothing on the stores that exist | DOC-06, SPEC-05 |
| `docs/development.md` | layout (12), Docker rationale (73), release gate wording (109), test command | DOC-08 |
| `README.md` | 2,311 vectors and 48,804 calls (54-55) vs 3,356 vectors and the 87,099-call gate | DOC-03 |
| `docs/implementation-roadmap.md` | entry order, open questions table (775 to 777, "§10.4", "Backup target ... I0"), I0 row "native fallback" | DOC-04 |
| plans in `docs/superpowers/plans` | no status; runtime-edge plan predates the hardening slices it must now apply on top of | DOC-09 |

### 1.4 Duplicates

- The same "how the guard answers" text exists in SPEC §6.4, README:44-50, usage.md:35-46,
  security-and-autonomy.md:39-45 and decision-log row 2026-11-28 "Rules answer by who must act".
  Opinion: acceptable as audience-specific summaries, but each restatement is a divergence point;
  they agree today (checked lightly).
- The app-tools profile table exists in usage.md:89-99, security-and-autonomy.md:63-79, CHANGELOG
  0.3.0 and decision-log rows of 2026-12-10, and in code (`ToolTables.cs`). The code is the only
  source of truth; the docs are consistent with each other (checked lightly, not against every
  table row).
- The roadmap Progress repeats per-slice detail that is also in the CHANGELOG and decision log
  (counts, mutations). Opinion: the Progress section (777 lines in the file, one Progress table cell
  of about 250 words for I1) has become a work journal; its "where it stands" role is hard to read.

### 1.5 Ambiguous or untestable requirements (SPEC.md 3.0)

Opinion, with the text cited. These are not defects of the implementation; they are places where a
test cannot decide compliance.

| ID | Text (short) | Why it is hard to test |
|---|---|---|
| SEC-01 | "Treat ... as untrusted input" | a posture; only AT-28 makes it testable, for approvals and policy only |
| SEC-03 | "Apply least privilege to every integration and every agent" | no measurable criterion; POL-02 is the testable part |
| SEC-12 | "Protect sensitive customer and business data according to D06 and K01" | delegates entirely to per-Client answers; no AT |
| FR-018 | "Measure the system's own quality, cost and effectiveness" | AT-26 covers reports; "effectiveness" undefined |
| FR-019, FR-028 | Should, "Verified by: none" | no acceptance test by design |
| §6.4 item 4 | "what only the user can judge and no row covers" | an open class; the implementation defines it by rule list (self-protection, egress, destructive-local, claims) |
| §6.4 / AT-38 | AT-38 "the guard asks nothing" between pick and delivery, while §6.4 item 4 asks on any change to guard files | compatible only if a card never touches `.claude/` or `.agentic/`; not stated |
| SEC-11 | "within 60 s `[config]`" | testable for system-started runs (I3); for interactive sessions the as-built switch acts on the next call, which the spec does not address |
| §0.3 | "Every configuration change MUST produce an AuditEvent" | "configuration" is not enumerated (Project files only, or service.json, Claude Code settings?) |
| §15.1 | documents "kept current whenever the implementation changes materially" | no trigger or check; the main source of the divergence found below |

### 1.6 Decisions taken without a record

Fact unless marked.

- The R11 list is hard-coded and the `restricted_actions` / G07 extension is not read (no
  `restricted_actions` in `src/`); the decision-log row of 2026-11-29 on R11 (decision-log.md:36)
  does not mention G07 (SPEC-01).
- The audit, control state and claims were JSON files from 2026-11-28; the decision log itself
  records the departure from ADR 0004 only on 2026-12-09, "with no entry until now"
  (decision-log.md:102). Recorded late, now closed.
- The kill switch blocks every non-read call of interactive sessions, not only system-started
  runs (KillSwitchRule.cs:63-67). Recorded in the roadmap Progress (I1 slice 4) and
  security-and-autonomy.md:128-148 "As built", but not as a decision-log row, while the target
  text in the same document and in architecture.md says otherwise (SPEC-06).
- The hook events reduced from seven (ADR 0005) to three (hooks.json); no row records which events
  come when (SPEC-08).
- `apdlc-core` plugin version stays 0.1.0 (plugin.json) while releases move to 0.3.0; not recorded
  (DOC-10, low).
- Two different "read-only tool" lists in code (SPEC-09).

---

## 3. Documentation against code, both directions

### 3.1 Docs describing behaviour that does not exist or differs

| Doc claim (fact) | Code (fact) | Finding |
|---|---|---|
| `templates/.agentic/client.json:2-3`, `architecture.md:126`, `security-and-autonomy.md:166`: `client.json` copies are checked identical by `apdlc doctor` | no reference to `client.json` anywhere in `src/` | SPEC-03 |
| `security-and-autonomy.md:11`: the matrix is "loaded by hash and audited" | `AutonomyPolicy.Level` parses the file on every call; no hash, no audit event | SPEC-02 |
| `security-and-autonomy.md:47-48`: "A module that errors fails closed for R13 and R11" | `Dispatcher.Evaluate`: any rule error denies any PreToolUse call that can change something | DOC-02 |
| `security-and-autonomy.md:75-77`: `.mcp.json` and `launch.json` residuals "until slice (b)" | slice (b) merged (#48); same doc lines 206-214 and decision-log.md:81 say they are asked | DOC-02 |
| `security-and-autonomy.md:256`: "at most two writer sessions per PC" | no code reads `writer_sessions_per_pc` | DOC-02 |
| `architecture.md:90-92`: "The dispatcher lets the matching command through once" | decision log 2026-12-09 (line 100): walled writes are executed by the service after presence | DOC-01 |
| `architecture.md:118-120`, `security-and-autonomy.md:118-121`: kill switch in `system.db`, "denies every tool call of system-started runs" | `control.json`; every non-read call of every session of the Project (or all) is denied | SPEC-06 |
| `requirements.md:78`, `architecture.md:24-25`: packs are plugins | decision log 2026-11-28: pack rules compiled into the service; no pack plugin exists | DOC-07 |
| `README.md:54-55`: 2,311 vectors, 48,804 calls | 3,356 vectors in 42 files (counted), v0.3.0 gate 87,099 calls (roadmap) | DOC-03 |
| `acceptance-tests.md:50-51`: results "recorded here with the commit they ran at" | no row names a commit | SPEC-11 |
| `development.md:12`: Core holds "platform layer, privacy check; later the rules" | rules, dispatcher, shell analysis are in Core | DOC-08 |
| `ADR 0005`: seven hook events registered | `plugins/apdlc-core/hooks/hooks.json`: PreToolUse, PostToolUse, SessionEnd | SPEC-08 |
| `templates/.agentic/autonomy-policy.json`: `restricted_actions`, `limits`, `escalation` given as effective policy | none of these keys is read | SPEC-01, SPEC-03 |

### 3.2 Code behaviour that is undocumented

| Behaviour (fact) | Where documented | Finding |
|---|---|---|
| `kill` and `revoke` accept `--by <name>` (Program.cs:88-89), defaulting to "user", stored as `set_by` | not in `apdlc help` (Program.cs:1010-1012) nor usage.md | DOC-10, SPEC-04 |
| The audit line holds `cwd` in clear (Dispatcher.cs `JsonLinesAuditSink.Record`) | usage.md:328 lists "time, session, tool, decision, rules, hashes of the input"; README:70 "hashes of commands, never their text" | DOC-11 |
| `dotnet` is an accepted pack with no rules (RemoteWritesRule.cs:72) | template lists it; usage.md:15 omits it | DOC-07 |
| The kill switch read-only set (`KillSwitchRule.ReadTools`) differs from the fail-closed read set (`Dispatcher.ReadTools`) | security-and-autonomy.md:138 "Read, Glob, Grep..." | SPEC-09 |
| An unreadable `control.json` with no cached state reads as "no switch" (ControlStore.cs:63-66) | nowhere | SPEC-06 |
| Interim store formats (audit JSONL fields, `control.json` shape, claim files with `in_legacy`, `transcripts.path`, nonce files) | usage.md:328-330 one line; data-model.md none | DOC-06 |

### 3.3 Guides checked against the CLI and scripts

- **usage.md against `Program.cs`** (checked deeply): every command, subcommand and option in usage.md
  exists with the same spelling: `doctor`, `health [--url]`, `control|status [--project]`, `door
  <audit.read|access.check|control.read> [--since] [--path]`, `kill|resume [--project] [--reason]`,
  `revoke|restore <integration> --project`, `compare --transcripts [--project] [--since] [--show]`,
  `backup --to`, `vectors --project <root> <dir|file>...`, `check-names --repo --project
  [--files-from]`, `service script <install|grant|revoke|read|upgrade|rollback|uninstall> [<root>]
  [--os]`, `service config --file --add-project|--remove-project`, `uninstall-hint`, `serve
  [--service]`, `version`. Only `--by` is undocumented.
- **installation.md against the scripts** (checked lightly): the option table (installation.md:107-109)
  matches the parameters of `ServiceScripts/windows.ps1` (`-Import`, `-User`, `-Transcripts`, and
  `-RemoveData`, `-Force`) and `linux.sh` (`--import`, `--user`, `--transcripts`, `--remove-data`);
  `apdlc service script read` (installation.md:217) exists. macOS script not checked.
- **development.md** (checked lightly): commands exist; test configuration differs from CLAUDE.md and
  acceptance-tests.md (DOC-08). The release flow matches `release.yml` (unverified beyond the doc).
- **README** install steps (checked lightly): consistent with usage.md and installation.md.
- **`send.sh` against ADR 0012 and architecture.md**: socket paths per OS, socket never retried over
  TCP, exit 2 on failure: consistent (checked deeply).

### 3.4 data-model.md and ADRs against stores and code

- **ADR 0004 (SQLite per Project)**: no SQLite in `src/` (fact). The departure is recorded
  (decision-log.md:102). data-model.md describes only the target (DOC-06). The current audit is one
  file per day for every Project (fact), which ADR 0004 and SPEC §15.2 ("partitioned by Client and
  Project") do not allow as a target; acceptable as interim only if recorded with an exit date
  (SPEC-05).
- **ADR 0005 (one dispatcher per event)**: one dispatcher, one fixed rule list for every event
  (`ServiceRules.Build`), rules filtered by `Events` (fact). Order differs from ADR step 4 (kill,
  access, self-protection, tools, remote writes, autonomy, destructive-local, egress, core hygiene,
  write-once, commit-forbidden, claims); since the combination is deny over ask over none, order
  only matters for effects and error isolation (opinion). Three of seven events registered
  (SPEC-08). Step 5 "reads approvals and reservations from the databases": NYS.
- **ADR 0011 and 0012 (transport)**: socket on a service install, loopback TCP otherwise, fail closed,
  port 27613: consistent in code (`send.sh`, `Service.cs` routes with `RouteTier`) and docs. ADR 0011
  still says port 7600 and "one container" (superseded parts are listed in the ADR README for 0011;
  ADR 0005's container wording is not listed) (DOC-13).
- **ProjectConfig against the template** (checked deeply): read keys are `project.id`, `project.root`,
  `packs`, `private_names`, `mcp_servers`, `app_tools`, `repositories` (`name`, `url`, `access`), and
  `rules.*`. Template keys `products`, `project.name`, `project.client`, `project.discovery`,
  `checks`, `board`, `environments`, `telemetry`, `data_constraints`, `repositories[].path`,
  `trunk`, `worktrees` are not read (NYS, but unmarked in the template, SPEC-03).
- **AutonomyPolicy against the template** (checked deeply): `matrix` rows by prefix; R7 parts by
  `local`/`push` prefix; R3 nested object strictest value, empty `fields` skipped. Consistent.
  `restricted_actions`, `escalation`, `limits`, `autonomous_risk_ceiling`, `human_coordination` not
  read.

---

## 4. Recommended documentation structure and maintenance

Only where the findings justify it. Opinion throughout.

1. **One status register for requirements** (SPEC-10). Extend `docs/requirements.md` to every ID of
   SPEC §5, §6.2, §6.3, §9, §10 and §13, with one column "Status" (the vocabulary of this audit:
   Compliant, Partial, Divergent, Missing, NYS + increment) and one column "Evidence" (vector file,
   test class, or rule id). Make the roadmap Progress and `acceptance-tests.md` point to it rather
   than restate status. That is what SPEC §15.1 already asks; today the status is spread over four
   documents.
2. **Mark target versus as built in every §15.1 document** (DOC-01, DOC-02, SPEC-06). Each section of
   `architecture.md`, `security-and-autonomy.md`, `workflows.md` and `data-model.md` gets a status
   tag: `[built vX.Y]`, `[designed: <design file>]`, `[planned In]`. Add a "Verified against code:
   <date>, <commit>" line in each header.
3. **An "as built" section in `data-model.md`** (DOC-06, SPEC-05): the JSON stores that exist, their
   fields and their owner, with the planned migration increment (one increment, consistent with the
   decision log and the code comments).
4. **A doc-impact checklist in `/pr-flow` and the `design-conformance-reviewer` agent**: a change that
   adds a decision-log row must name the §15.1 documents it makes stale, and update them or open a
   tracked item. The reviewer agent already exists for this; the findings here (stale architecture
   after the 2026-12-09 decisions) suggest it is not run on design-only pull requests, or its
   output is not acted on (unverified).
5. **Cheap mechanical checks in `hygiene.sh` or a unit test**, in the style of the existing
   `UsageDocTests`: (a) README's vector count equals the counted vectors; (b) every command and
   option of `Program.WriteHelp` appears in usage.md and the reverse; (c) GitHub-flavoured table rows
   in `decision-log.md` have the column count of the header (catches DOC-05); (d) every template key
   is either read by code or listed in a "not read yet" annotation (SPEC-03).
6. **Slim the roadmap Progress** (DOC-04): one row per increment with state and next step; slice
   detail (counts, mutations) moves to the CHANGELOG or a per-increment journal file; keep "newest
   last" or change the statement.
7. **Plans get a status line** (DOC-09): `Status: executed in #nn` or `not started`, set when the
   branch merges; or tick the checkboxes.
8. **Configuration templates annotate unread keys** (SPEC-03): a comment `// read from In` on each key
   no code reads, and remove claims of checks that do not exist.

---

