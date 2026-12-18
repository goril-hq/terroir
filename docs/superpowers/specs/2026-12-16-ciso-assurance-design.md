# CISO assurance: design

Status: draft for the user's approval, 2026-12-16. Track beside the audit remediation
(`docs/superpowers/plans/2026-12-16-audit-remediation.md`). Adds requirements to SPEC.md only on the
user's word (section 9).

## 1. Intent

A Client's CISO decides, per Project and per action, how much autonomy agents get on that Client's
work: the level of each row of the autonomy matrix (R1 to R13, with the Project's restricted list G07).
They raise a row when the agents have a track record of that action with no incident. apdlc must give
them what that decision needs: evidence they can rely on **without trusting the operator**, checked
with tools they already have, in the vocabulary they assess suppliers with (ISO 27001, NIS2).

**Who the CISO is, and how they meet the tool.** The Client's CISO, outside the operator's company.
They never run apdlc. They only receive what the operator sends: a policy sheet to approve, periodic
reports, raise requests, an onboarding pack.

## 2. Goals, non-goals, anti-goals

**Goals**
1. A tamper-evident record per Project: an edit or deletion of past audit lines is detectable by the
   CISO from what they already hold.
2. A per-row track record: for each row, actions, outcomes and incidents per period.
3. Incidents: guard signals recorded automatically; the operator declares the others; none can be
   removed.
4. A CISO-approved policy per Project: the guard runs a looser policy only once the CISO's approval of
   its exact text (its hash) is recorded.
5. A signed monthly report (and one per raise request), English by default, language per Client,
   mapped to ISO 27001:2022 Annex A and NIS2 Article 21(2).
6. An onboarding pack: threat model with residual risks, control mapping, how to verify a report.

**Non-goals**
- Anything the CISO must install, run or host.
- A SIEM or GRC integration (approach C, ruled out).
- Proving the operator never ran an agent outside the guard: the record shows nothing was rewritten and
  shows when the guard was down, not what happened outside it (stated in every report, section 4.8).
- Reports across Clients: a report covers one Project of one Client (SEC-15).

**Anti-goals** (a failure even if it works)
- A report that looks reassuring but that the guard's real enforcement does not back: a row's report
  must state that row's known limits.
- Raw commands, file contents or secrets in a bundle or a report (SEC-14).
- An agent session able to write, clear or forge evidence, approvals or incidents (SEC-18).
- Loosening without the CISO: no path lowers the guard's strictness without a recorded approval.

## 3. Constraints

- SPEC.md 3.0 (SEC-14 audit content, SEC-15 Client isolation, SEC-16 presence, SEC-17 fail closed,
  SEC-18 guard protection, POL-04 policy changes), ADR 0004 to 0006, and the decisions of 2026-12-09:
  managed hooks, the service pins each Project's policy (looser only with the user's presence, door
  operation `policy.pin`), SQLite from I2's records in `project.db`.
- The guard stays native AOT, small, and free of presentation code (the reason for approach B).
- Evidence leaves the PC only when the operator sends it (the operator's rule: nothing leaves without
  their word).
- Generic content in the repository: Client names, CISO names and keys live in each Project's
  `.agentic/` and the data root, never in the repository.
- The audit remediation's P0 must be merged before the first report claims enforcement: a report
  cannot vouch for a guard with known bypasses.

## 4. Design

### 4.1 Approaches (decided)

| | Approach | Trade-off | Outcome |
|---|---|---|---|
| A | Everything in apdlc, `apdlc report` writes PDF, JSON and signature | One command; but a PDF library inside the AOT guard and a guard release for every wording change | Not chosen |
| **B** | **apdlc is the evidence engine; a Typst renderer in `tools/report/` turns its JSON bundle into the PDF; the operator signs both** | Guard stays small and owns the facts; wording, layout and mapping change freely; two parts to keep in step (bundle schema, templates) | **Chosen by the user, 2026-12-16** |
| C | Export to a SIEM or GRC platform and report from there | The operator runs and pays for a platform; the CISO, who only receives, gains nothing | Ruled out |

Renderer: Typst (a single offline binary, JSON to PDF with templates), chosen by the user.

### 4.2 Trust model

1. **Chain.** Every audit line of a Project carries `seq` (1, 2, ...) and `prev` (the SHA-256 of the
   previous line's exact bytes). The first line of a chain is a genesis line naming the Project and Client
   ids and the guard version.
2. **The CISO's mailbox is the anchor.** Every report and every raise request carries the chain head
   (`seq` and hash) and the head of the previous report. Once a head is in the CISO's hands, rewriting any
   line before it breaks the chain against a value the operator cannot recall.
3. **Signature.** The operator signs the bundle and the PDF with their SSH key
   (`ssh-keygen -Y sign -n apdlc-evidence`). The Client receives the public key once, in the onboarding
   pack, and verifies with `ssh-keygen -Y verify` (one documented command on any recent Windows, macOS or
   Linux). The same key signs apdlc's release sums (audit remediation decision P2-a, signing local).
4. **Guard identity.** At start the service records in each Project chain its version and the SHA-256 of
   its own binary; the report names them and the release whose signed sums contain that hash.
5. **Gaps are visible.** The service writes a heartbeat line per Project every hour `[config]`, and a line
   at start and stop. A missing heartbeat is a gap the report lists with its duration.

### 4.3 Audit chain

- One chain per Project, in the data root under the Project's Client partition
  (`clients/<client-id>/projects/<project-id>/audit/`, day files kept). Calls outside every Project go to a
  machine chain that no Client report includes.
- The service is the only writer (one lock per chain); a session cannot write the data root (SEC-18).
- Each line adds to today's fields: `seq`, `prev`, `project`, `client`, `row` (the matrix row the call
  falls under, or none), `kind` (`call`, `heartbeat`, `start`, `stop`, `approval`, `incident`,
  `level-change`, `policy-seen`). The audit remediation's P2 code Task 4 (version, Project id, latency,
  rule-error marker) is reused, not duplicated.
- `apdlc evidence verify --project <id>` recomputes the chain and reports the first break.
- When the audit moves to SQLite (I2 onward), the chain fields move with it; the JSON day files remain the
  export format.

### 4.4 Policy approval

- `apdlc evidence policy-sheet --project <id>` writes the policy as a bundle (rows, levels, G07 list, what
  the guard checks per row, the known limits per row) and its SHA-256. The renderer turns it into the policy
  sheet PDF the operator sends.
- The CISO answers quoting the hash. The operator records it: `apdlc approval record --project <id>
  --policy <sha256> --by <role> --ref <mail reference> --date <yyyy-mm-dd>`, through the user channel at
  the presence tier (it loosens), as a door operation `approval.record`. It is written to the chain.
- A Project whose **registration** in `service.json` sets `cisoApproval: required` (trusted, admin-only, section 7.1 item 1; not `.agentic/`, which a session can write): `policy.pin` refuses a
  looser policy whose hash has no recorded CISO approval. Tightening applies at once, as today.
- Lowering a row needs nobody's yes; the operator or the kill switch can do it at any time, and the chain
  records it (`level-change`).

### 4.5 Track record per row

- Each call line names its row. Outcomes per row and period:
  - at APPROVAL: **proposed** (the guard asked), **approved** (a PostToolUse follows with the same input
    hash), **refused** (no PostToolUse within the session), **changed** (a PostToolUse follows the same tool
    with a different input hash within the same turn; an approximation, stated as such until I2's wall
    records actions and approvals explicitly);
  - at AUTONOMOUS: **executed**;
  - at FORBIDDEN: **denied**.
- A **clean run** per row: actions since the last incident or level change. A raise request carries the
  run and the record since the last level change.
- From I2, the wall's action and approval records replace the PostToolUse inference.

### 4.6 Incidents

- **Two counts, decided by the user (2026-12-16).** An **incident** is harm or a control failure; only
  incidents reset a row's clean run and block a raise. A **stopped attempt** is the guard working: it is
  counted per row and period, with its trend, and shown beside the incidents, but it resets nothing.
- **Stopped attempts** (written by the service, with the row): a denied attempt to get around a rule (a
  refusal whose reason is an unreadable or indirect program, a self-protection or R13 denial) and a
  secret caught before it left. A stopped attempt the operator finds was a false block is marked
  `false-block` (through the door) and listed as a guard error, not as the agents' behaviour.
- **Kill switch (user decision 2026-12-16).** A kill-switch use is an incident on every row (row `*`): it resets every clean run. A use declared as a drill (`apdlc kill --drill`) is listed in the report and resets nothing.
- **Automatic incidents** (written by the service, with the row): a kill-switch activation (not a drill), a policy file
  changed without approval (`policy-seen` with an unapproved hash), a registered id changed in
  `.agentic/` (section 7.1 item 1).
- **Declared** by the operator: `apdlc incident add --project <id> --row <R> --what <text> --effect <text> [--severity minor|significant-for-client] [--client-notified-at <time>]
  [--line <seq>] [--commit <sha>]`, a door operation `incident.add` (tier 1: declaring needs no presence; a
  session declaring one does no harm).
- **Closed**, never deleted: `apdlc incident close --id <id> --cause <text> --correction <text>`, door
  operation `incident.close` at the presence tier (closing re-enables a raise).
- An incident resets its row's clean run; a row with an open incident cannot be put in a raise request.
  Stopped attempts never do; the report shows their count and trend per row so the CISO can weigh them.

### 4.7 Evidence bundle and report

- `apdlc evidence bundle --project <id> --period <yyyy-mm>` (or `--raise <row>` for a raise request) writes
  `evidence-<project>-<period>.json`, schema `apdlc-evidence/1`: Project and Client ids, period, language,
  guard version and binary hash, the approved policy (hash, levels, approval references) and its history in
  the period, per-row counts and clean runs, stopped attempts per row (with false blocks apart), incidents (opened, closed, open), level changes, gaps, mode
  time (shadow or enforce), the chain's first and last line of the period, the head of the previous report,
  and the known limits per row.
- `tools/report/render.sh <bundle> [--lang en]` runs a pinned Typst (version and checksum recorded in
  `tools/report/typst.version`) on `tools/report/report.typ`, with `tools/report/lang/<lang>.json` for the
  words and `tools/report/mapping.json` for the control mapping. It writes the PDF beside the bundle.
- `tools/report/sign.sh <bundle>` signs the bundle and the PDF (`.sig` files) with the operator's key.
- Report sections: summary (levels, incidents, stopped attempts, gaps, verdict of the chain check); per row (level, counts, stopped attempts,
  clean run, incidents, limits); level changes and approvals; incidents in full; guard identity; how to
  verify (the two commands); the controls each section evidences; the chain heads.

### 4.8 Control mapping (checked 2026-12-16)

Checked on 2026-12-16: NIS2 against Directive (EU) 2022/2555 on EUR-Lex (Articles 20, 21 and 23, read in
full); ISO/IEC 27001:2022 Annex A numbers and titles against a public list of the 93 controls (a
vendor page: the standard itself is not public; the titles agree with the published standard's
control names). The builder re-checks against the standard if the operator or a Client holds a copy.

**Wording.** These controls and Article 21's measures are **the Client's** obligations (NIS2 binds the
Client as an essential or important entity; the operator is its supplier). A report section never says
it "evidences" or "meets" a control: it **supports the Client's evidence for** it, as an input to their
assessment of the operator as a supplier. This keeps anti-goal 1 (no reassurance the guard does not
back).

| Evidence | ISO/IEC 27001:2022 Annex A | NIS2 Art. 21 |
|---|---|---|
| Approved policy per Project, levels per row, raise by approval | 5.15 Access control, 5.18 Access rights, 8.2 Privileged access rights, 8.4 Access to source code, 5.3 Segregation of duties | 21(2)(i), 21(2)(a) |
| Audit chain, heartbeat, gaps | 8.15 Logging, 8.16 Monitoring activities, 5.33 Protection of records | 21(2)(f) |
| Incidents, automatic and declared, closure with cause and correction | 5.24 to 5.28 (incident management planning and preparation, assessment and decision, response, learning, collection of evidence), 6.8 Information security event reporting | 21(2)(b) |
| Guard identity, signed releases, SBOM, tests and vectors | 5.21 Managing information security in the ICT supply chain, 5.19 Information security in supplier relationships, 8.24 Use of cryptography, 8.25 Secure development life cycle | 21(2)(d), 21(2)(e), 21(2)(h), 21(3) |
| Level changes, policy hash history | 8.32 Change management, 5.1 Policies for information security | 21(2)(a) |
| Kill switch, revocation | 5.26 Response to information security incidents, 5.18 Access rights | 21(2)(b), 21(2)(i) |
| The signed periodic report itself | 5.22 Monitoring, review and change management of supplier services, 8.30 Outsourced development, 8.24 Use of cryptography | 21(2)(d), 21(2)(h), 21(3) |
| Approved runtimes and model providers (section 7.2) | 5.23 Information security for use of cloud services, 5.21 Managing information security in the ICT supply chain | 21(2)(d) |
| Stopped attempts and caught secrets | 8.12 Data leakage prevention, 8.16 Monitoring activities | 21(2)(f) |
| Audit with hashes only, no raw content | 8.11 Data masking, 5.34 Privacy and protection of PII | 21(2)(i) |

21(3) asks entities to take into account their suppliers' cybersecurity practices "including their
secure development procedures": the guard identity and the report are the operator's evidence of those.

**Significant incidents (Article 23).** If an incident on the operator's side is or causes a significant
incident for the Client (Art. 23(3)), the Client owes its CSIRT an early warning within 24 hours of
becoming aware, an incident notification within 72 hours and a final report within one month
(Art. 23(4)). apdlc notifies no one. A declared incident carries `severity` (`minor` or
`significant-for-client`, the operator's judgement) and `clientNotifiedAt` (when the operator told the
Client); the report shows, for each incident marked `significant-for-client`, the time from its
detection to `clientNotifiedAt`, so the Client's CISO sees how fast they were told.

Every report and the onboarding pack state the limits: the record cannot show work done with the guard
absent beyond the gaps it shows (and, per section 7.2, not at all for a runtime below `full`); the
guard's per-row limits (for example, aliases defined in a user's shell profile) are listed with their
row.

### 4.9 Onboarding pack

Rendered by the same tool from static templates plus the Project's policy bundle: what apdlc is and is
not, the threat model and residual risks, the control mapping, the operator's public key, how to verify a
report, the reporting calendar, how to raise or lower a row.

### 4.10 Releases

Signed `SHA256SUMS` (the operator's key, local signing) and a CycloneDX SBOM attached to each release
(audit remediation P2 process Task 7, with this decision); the install script verifies the signature.

## 5. Phases

| Phase | Content | Depends on |
|---|---|---|
| 1 | Chain per Project (seq, prev, row, kind), Client partition, heartbeat, start and stop lines, guard identity, `apdlc evidence verify` | Audit remediation P0; P2 code Task 4 (audit content) folded in |
| 2 | Incidents (automatic, declared, closed), door operations `incident.add`, `incident.close` | Phase 1; door from the hardening design |
| 3 | Policy sheet bundle, `approval.record`, `assurance.ciso_approval` gating `policy.pin` | Phase 1; the wall's `policy.pin` (I2) |
| 4 | Evidence bundle, Typst renderer, language files, mapping, signing scripts, report | Phases 1 to 3 |
| 5 | Onboarding pack; release SBOM and signature verification in the install script | Phase 4; P2 process Task 7 |

Phases 1 and 2 have value alone (a verifiable record with incidents); phase 3 needs I2's pinning.

## 6. Left to the builder

- The heartbeat interval and gap threshold defaults (proposed 1 h and 2 h, `[config]`).
- The exact JSON schema of `apdlc-evidence/1`, versioned, with a schema test.
- The Typst template layout, as long as the sections of 4.7 are present in that order.
- The PostToolUse matching window for "approved" and "changed" (4.5), stated in the report as an
  approximation.
- Re-checking the ISO numbers of 4.8 against the standard itself if a copy is at hand (done against a public list on 2026-12-16; NIS2 checked on EUR-Lex the same day).

## 7. Calls made in this design (the user may overrule)

- One chain per Project, not per machine; calls outside Projects never reach a Client report.
- The CISO's mailbox anchors the chain; no third-party timestamping.
- The operator's SSH key signs reports and releases; no key held by the service.
- Declaring an incident needs no presence; closing one does.
- The "changed" outcome is inferred until I2 records it.
- Reports cover one Project; a Client with several Projects gets one report per Project.

### 7.1 Calls from the builder check (2026-12-16)

These settle what the first draft left open. They override any sentence above that reads otherwise.

1. **Trusted ids.** The Project id and Client id of a chain are pinned when the Project is registered in
   `service.json` (admin-only, elevated), not read from `.agentic/` on each call. A `.agentic/project.json`
   or `client.json` whose ids differ from the registration is an automatic incident (`policy-seen`) and the
   calls keep going to the registered chain. The Project of a call is found as the audit remediation's P1
   Task 2 finds it (cwd, worktree `.git` file, `git -C` and file targets), so a session cannot route its
   calls to the machine chain by changing folder while it works on a Project.
2. **Doors before I2.** `approval.record`, `incident.add` and `incident.close` are tier-3 door operations
   (the elevated nonce door that exists, run with `apdlc door`) until I2's presence tier exists; then
   `approval.record` and `incident.close` move to presence. Declaring an incident is the operator's act,
   so it also needs the door (this replaces "tier 1" in 4.6): a session can neither declare nor clear one.
   Incident text is the operator's own statement, signed by them; it must not quote raw commands or
   secrets (the bundle builder and `incident.add` check free text against the secret store; the renderer refuses a bundle without `secretScan: "clean"`).
3. **Reports before I2.** Phase 4 does not wait for `policy.pin`. Until I2, the CISO-approved policy is
   enforced by detection: the service hashes the live policy on load; a hash with no recorded approval
   is an automatic incident, and the bundle carries `policy.state: "unpinned"` with that limit stated in
   the report. From I2, `policy.pin` makes it preventive and the state becomes `"pinned"`. Phase order:
   1, 2, 4 (with 3's recording part), then 3's gating when I2 lands.
4. **Which rows.** The policy sheet lists all 13 rows. Each states whether the guard enforces it today
   (R2, R3, R7, R8, R9, R10, R13, and R11 for the list the guard reads after P1 Task 3). A row the guard does
   not enforce shows its level as the operator's commitment, with no track record, and **cannot be
   the object of a raise request**. Extending classification to R5, R6 and R12 is later rule work, not
   this track.
5. **Gaps.** A heartbeat gap is reported (start, end, whether a clean `stop` preceded it), not an incident,
   and resets nothing: with managed hooks the agent cannot act while the service is down (calls are
   refused), so a gap means no agent work, not unguarded work. Sleep and night stops are therefore
   harmless and need no detection.
6. **Rows of stopped attempts.** A denial of an unreadable or indirect program, a self-protection denial and
   any R13 denial fall under R13 (the spec's row for bypass and writing the guard's state). A secret
   caught falls under the row of the call that carried it.
7. **Shadow mode.** Verdicts in shadow mode produce no outcomes and no incidents; the report shows the
   period's shadow time and the count of "would have denied" per row as context only. The track record
   counts only from enforce mode.
8. **What the approval hash covers.** Only the enforceable content, canonicalised: Project id, Client id,
   each row's level, the G07 list, the limits of section 6.7 of the spec that the guard reads. The
   descriptive text (what the guard checks, known limits) is versioned separately in the sheet and does
   not void an approval when a release rewords it.
9. **Language.** English ships in phase 4; a French file is added when a Client asks. The report language
   is part of the Project's registration (trusted), not of `.agentic/`.
10. **Existing audit.** Each Project chain starts at a fresh genesis when the upgraded service first
    starts; the existing day files stay as unchained history, named in the first report as such.
    `apdlc compare` and the door's `audit.read` read both formats until a later release moves them. The
    upgrade is not installed while a shadow comparison is running (CLAUDE.md).

### 7.2 Several runtimes (decided 2026-12-16, after PR #61)

The runtimes design (`2026-12-16-runtimes-and-task-fitted-usage-design.md`) lets a Project approve
Claude Code, Codex and Junie, each at a support level (`full`, `guarded`, `refused`) with model
providers. A Client's AI policy (K01) is what decides them, so the CISO track covers them:

1. **The approved policy includes the Project's `runtimes`** (runtime, minimum level, providers) in its
   canonical content (section 7.1 item 8). Adding a runtime or a provider, or lowering a minimum level,
   is a loosening: it needs a new recorded CISO approval on a gated Project, and it is pinned like the
   rows (decision R3).
2. **Track record per row and per runtime.** Each chain line carries `runtime` (default
   `claude-code`), `model` and `provider` when the payload gives them. Counts, clean runs and stopped
   attempts are kept per (row, runtime); Codex's asks answered as denies are counted apart.
3. **A raise applies only to runtimes at level `full`**, unless the CISO's approval names a
   `guarded` runtime (decision R2). A raise request says which runtimes it covers.
4. **Limits per runtime.** The policy sheet, the report and the onboarding pack state each approved
   runtime's level and its gaps. In particular, a runtime whose hooks a session or the user can
   start without (Junie's user-file hooks) leaves no trace in the chain: the statement of section 4.2
   item 5 ("a gap means no agent work") holds only for runtimes at `full`, and the report says so.
5. **The chain owns the audit line format** (decision R4): the runtimes plan's Task 5 and the audit
   remediation's P2 code Task 4 add their fields to it.

### 7.3 Enforcing layer per row (2026-12-17)

From the two-layer design (`docs/superpowers/specs/2026-12-17-capability-boundary-design.md`, section 6), decided in direction by the user on 2026-12-17:

1. Each row of the policy sheet and the report states its enforcing layer: `boundary` (the agent has no
   capability to do it except through the service), `intent` (only the guard's rules stand in the way),
   or `none`.
2. A row can be raised to NOTIFY or AUTONOMOUS only when its layer is `boundary`; rows at `intent` stay at
   APPROVAL or FORBIDDEN, and their track record is still counted and reported.
3. Stopped attempts on an `intent` row are reported as early warnings, with that row's count of known gaps
   (`docs/known-gaps.md`) stated as a limit.
4. Until the boundary is built, every row is `intent` except the wall's kinds once I2 ships, and the
   report says so on its first page.

## 8. Relation to the audit remediation

- Uses P0 (guard holds), P1 Task 9 (per-Project mode), P2 code Tasks 4 to 6 (audit content, policy load
  audit, `set_by` from the transport), P2 process Task 7 (signing, now local and with SBOM).
- Changes P2 process decision P2-a: release sums are signed locally by the operator's key (not a
  repository secret), with an SBOM.
- Corrects P3's assumption on SQLite: the decision log of 2026-12-09 already starts SQLite with I2's
  records; P3's SQLite tasks follow that increment, not I3.

## 9. Spec change (on the user's word)

New requirements in SPEC.md §10, proposed IDs: SEC-19 (tamper-evident chained audit per Project, gaps
visible), SEC-20 (looser policy only with a recorded approval of its hash by the Client's approver when the
Client requires it), SEC-21 (incidents recorded automatically or declared, never deleted), SEC-22 (signed
evidence report per Project and period, mapped to the Client's frameworks); acceptance tests for each in
§13; questionnaire entries for the Client's approver, frameworks, report language and calendar in §4.4
(Client level). A spec-history note records the change.
