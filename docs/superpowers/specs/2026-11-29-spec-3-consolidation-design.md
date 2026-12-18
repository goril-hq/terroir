# Consolidating SPEC.md into version 3.0: design

Date: 2026-11-29. Status: approved by the user on 2026-11-29, implemented in SPEC.md 3.0. The
rewrite was approved in two stages on 2026-11-29, the core and then Annex A.

## Intent

The user needs one system that carries their delivery work across several clients, each with its
own repositories, board, AI policy, language rules and approval habits, reliably, while asking
them for as little as possible. SPEC.md 2.2 does not describe that system. It is written as a brief
to an "implementing AI" for an autonomous product organisation (telemetry, market intelligence,
value scoring, causal analysis), its P0 to P2 phases are behind the project, and on the first
Project several of its Must requirements are NOT_APPLICABLE (FR-005, FR-014) or open (A04, A05).
Meanwhile the decisions that shape the real system live outside it: the guard's principle (decision
log 2026-11-28, "rules answer by who must act"), the guard-wall design, client isolation and each
client's AI policy (decision log, "constraints carried into P2"), container-first (UR-09), the
user's requirements UR-01 to UR-09.

Version 3.0 rewrites the specification as the spec of a **delivery operator**, so the normative
text matches what is built and what comes next, and every rule has one home.

## Goals

1. SPEC.md 3.0 describes the delivery operator: what it does, within which constraints, and what
   it asks of the user.
2. Every decision already taken (decision log, ADRs, UR-01 to UR-09, the guard-wall design) that is
   normative in nature has a home in the spec, or is explicitly left in the ADRs as design.
3. Every 2.2 ID has a recorded fate: kept, changed, moved to the annex, merged, or retired.
4. The text is a specification of the system, not instructions to an implementing AI.
5. Roughly a third of today's 1,175 lines (an estimate, not a target to hit by cutting rules).

## Non-goals

- Changing any code, vector, ADR or Project configuration. Those follow the approval, as separate
  work (see "Follow-on work").
- Redoing P0 to P2 for the first Project. Its answers stay valid; only their IDs may be remapped.
- Designing product discovery (telemetry, market watch, value scoring). It is kept as an annex,
  not developed further.
- Designing background mode in detail. The spec states its preconditions and leaves the design to
  a later ADR.

## Anti-goals (a failure even if the document reads well)

- Weakening any protection in force: fail closed, materiality and escalation (§1.3, §6.4),
  FORBIDDEN rows (R13), the verification gate floor (§7.6), independent verification, the kill
  switch, silence never approving, approval text in ingested content never valid.
- A rule dropped silently: anything removed from the normative text appears in the ID mapping.
- A client, customer, host or person name, a machine path, or an em dash in the new text.
- A spec that the first Project's running configuration contradicts on the day it is accepted,
  without the contradiction being listed as follow-on work.

## Constraints

- `SPEC.md` is the user's normative text: it is edited only on the user's word (repository
  `CLAUDE.md`). This design is that word for the direction; the final text is approved again.
- §0.2: IDs are stable, a retired ID is never reused, it is marked *Merged into X*, *Retired* or,
  new in 3.0, *Moved to annex*.
- §1.6: a material change is approved by the user, the version number is incremented, the change
  history records it, and a review note goes in `docs/spec-history/` (as for 2.0 and 2.2).
- Generic content only; English; absolute dates; no em dash (repository rules).
- The client constraints of the first Project stay in force: every remote write on the user's word,
  one provider through one client, no new connector or route, no unattended run before J01.

## Approaches considered

| Approach | Trade-off | Decision |
|---|---|---|
| 1. Rewrite as 3.0 around the delivery operator, discovery as an annex in the same file, an ID mapping in `docs/spec-history/` | one large review for the user; a material change; the result matches the system and is about a third of the length | **chosen by the user** |
| 2. Amend 2.2 in place: add Client, plan approval and session mode, mark discovery optional | less churn, smaller review; the document keeps its framing as a brief for a product organisation, and the new sections contradict old ones (§1.4, R5, R7, §13), so the reader keeps reading around it | rejected |
| 3. A short core spec plus a separate file for discovery | the same as 1 with the annex elsewhere; two files to keep consistent | dropped |

## What the user decided (normative content of 3.0)

These are the user's decisions from the conversation of 2026-11-28 and 2026-11-29. The rewrite
states them as requirements.

1. **Mission: a delivery operator.** The system takes a card from a client's board, implements it
   in an isolated checkout, verifies it independently, and delivers it as far as that client
   allows (branch, pull request, board state, check-in), inside that client's constraints,
   bringing the user only the decisions that are theirs. Product discovery (telemetry, market and
   technology intelligence, value scoring, outcome measurement after delivery, causal analysis)
   becomes an optional annex, enabled per Project, not a Must.
2. **One approval per card, at delivery, covering an exact write plan.** Before delivering, the
   operator shows one delivery screen: the diff summary, each acceptance criterion with its
   evidence, the independent verifiers' verdicts, and the **delivery plan**, the exact list of
   remote writes it will make (push of branch X to remote Y, a pull request with this title and
   target, card Z moved to state S, a check-in of these paths). One yes covers exactly that list.
   A write not on the list, or that differs from it, goes back to the user.
3. **Approval granularity is a per-client setting**: `plan` or `per-write`. A client stays on
   `per-write` until the user has confirmed that a plan approval meets that client's policy. The
   first Project's client starts on `per-write`.
4. **The card's flow.** The user picks the card. Spec writing, implementation, independent
   verification and the gate run without stopping. The operator stops mid-flow only on an
   escalation trigger (§6.4.1: a decision only the user can take, a destructive local act, another
   session's claim, an ambiguous requirement) or when recovery is exhausted (§7.7, two attempts by
   default). A failed gate does not reach the user until recovery is exhausted, and then comes
   with its evidence and the attempts made. Picking the card stays with the user while priorities
   are provisional; later the operator may propose an ordered list to pick from.
5. **Session mode now, background mode designed for.** The flow runs in the interactive session
   the user started, on their PC, one card per session. Background mode (headless runs started by
   the system, several cards and clients in parallel, back to the user only at delivery) is
   specified as a mode that is switched on **per client** only when three preconditions hold: J01
   confirmed for that client, admission in force (I3), and an answer for work that must build or
   run on the host (Windows-only builds, which the container cannot run, and the rule that the
   user's IDE owns the runtime).
6. **The specification is rewritten as 3.0**, as approach 1 above.

## Proposals the user has seen and not contested (state them, the user checks on reading)

- **Client becomes a first-class concept above Project**: the owner of one or more Projects, and
  the isolation boundary. A client carries its AI policy (allowed providers, connectors, web
  routes), its language rules for client-facing text, its approvers, and its approval granularity.
- **The guard's principle becomes normative** (decision log 2026-11-28): deny what the model can
  fix itself and what is irreversible and remote; ask the user, in a prompt a session cannot
  answer, what only the user can judge; pass what can be undone locally and every read.
- **A delivery plan is a record with an ID**, checked write by write by the policy enforcement
  point, so an approval cannot be stretched by the model. It is ADR 0006's action ID applied to a
  list.
- **A delivery plan expires** when the diff changes after approval, or after a configurable time.
- **§13 shrinks to what a subscription seat needs** (usage windows, no overage, admission for runs
  the system starts, local compute), with the full ledger model kept only as far as a metered API
  would need it.
- **P0 to P2 become the procedure for onboarding a new client**, not phases of building the system.

## The builder's calls (marked as mine; the user may overturn them on reading)

- **Where client constraints live.** In the user's layout one working root per client is one
  Project, so today Client and Project coincide. 3.0 defines Client as its own level so a client
  with several Projects shares one set of constraints, and puts those constraints in a
  `client.json` in each Project's `.agentic/` (a Project names its client; two Projects of one
  client must declare identical constraints, which the doctor command checks). A separate
  client-level folder is the alternative if a client ever has several roots.
- **Pushes under a delivery plan.** The guard-wall design asks the user in Claude Code's prompt for
  every agent `git push`. Under a `plan` client, a push that matches a plan item exactly (remote,
  branch, no force) passes without that prompt; any other push asks as before. Under a
  `per-write` client nothing changes.
- **Presence-gated writes under a delivery plan.** The guard-wall design gates board, pull request
  and check-in writes with one Windows Hello approval per write, single use and tied to its
  payload. Under a `plan` client, one presence approval releases the write key for the plan's
  writes only, each still matched against its recorded payload, and the key is dropped when the
  plan is executed or expires. Under a `per-write` client, one presence approval per write, as
  designed. This changes the guard-wall design (not yet approved) and is recorded in the decision
  log when the user accepts it.
- **The spec stays runtime-neutral.** It names "the agent runtime" and "the policy enforcement
  point"; Claude Code, C#, the container and SQLite stay in the ADRs. §15's "compare architectures
  and choose" becomes "every technology choice is an ADR", since the choices are made.
- **New questionnaire section K, Client** (new IDs, none reused): the client's AI policy, its
  approval granularity, its language rules, its approvers if they differ from H05, and whether
  background mode is allowed. The builder settles the exact list.
- **New rules get new IDs**: FR-031 onward for the operator's new functional requirements (delivery
  plan, client isolation, approval granularity, session and background modes), SEC-15 onward for
  client isolation, the guard's self-protection and fail closed, AT-32 onward for their tests.
- **Success metrics for the operator** (the 3.0 replacement for A07 at system level): interventions
  per card (target: one delivery approval plus escalations), guard questions per session (target:
  under about one, as in the guard-wall design), and false blocks on the replay of real traffic
  (target: zero new).

## Answers to the builder check (my calls, the user may overturn them)

- **The guard's principle does not cap the §6.2 matrix.** The matrix stays the authority on levels,
  per Project. The principle says how the policy enforcement point answers a call: FORBIDDEN is
  denied; an APPROVAL write with no valid approval or plan item is denied (the model can route it
  through a proposal itself); a write covered by a valid approval or plan item passes; what only
  the user can judge and no row covers (a destructive local act, another session's claim, a change
  to what decides the guard) is asked. The legacy marker's ask is transitional and named as such.
  This reconciles the decision log (pushes denied) with the guard-wall design (a marked push asks):
  both are the transitional state before action IDs, and a push matching a plan item passes.
- **What of the guard-wall design becomes normative:** the principle, and one runtime-neutral SEC
  rule: customer-visible writes that are hard to undo use a credential the agent cannot use without
  the user's presence. Server-side branch rules stay guidance for a client administrator, not a
  requirement of the system. The SEC rule is a Must of the target system; on acceptance day it is
  not built, which the spec-history note lists as follow-on work (as many 2.2 Musts were before
  their increment). The rewrite does not wait for the guard-wall document's approval: its approach
  was chosen by the user on 2026-11-28.
- **Three levels of answers.** *Operator* (the user, across clients): the seat and its terms (J01
  to J05, J07, J08), the default approver (H05), the user's rules for every project (UR-07); held
  in an `operator.json` in the data root. *Client*: the K questions, including the client's AI
  policy (which narrows I01, never widens it), approval granularity, language rules, approvers
  when they differ, and whether the client allows background mode (background mode needs J01 at
  operator level and this K answer). *Project*: everything else (B, C, G, H except approvers, I
  except I01). A lower level may narrow a higher one, never widen it. I01 is merged into K where it
  is client policy; the mapping records it.
- **Annex A is condensed**, not copied: each rule kept with its ID and meaning, in fewer words,
  formulas kept where a rule depends on them. The 2.2 text stays reachable by its version in git
  and is cited from the spec-history note. The "about a third" estimate counts the core only.
- **Review in two stages**: the core text first, then the annex, the ID mapping updated at each
  stage. The version becomes 3.0, and the change history is written, only when both are approved.

## Fate of each 2.2 section (guidance for the rewrite)

"Annex" means Annex A, Discovery, in the same file: normative only for a Project that enables it.

| 2.2 | Fate in 3.0 |
|---|---|
| §0 Conventions | kept, with *Moved to annex* added to §0.2 |
| §1 Instructions for the implementing AI | replaced. §1.1 and §1.2 become the client onboarding procedure; §1.3 materiality, §1.5 truthfulness and §1.6 change control kept; §1.4 becomes the default posture of a newly onboarded client |
| §2 Mission | rewritten as the delivery operator; items 4, 5, 7 and 12 to the annex |
| §3 Glossary | kept; adds Client, Card, Delivery plan, Session mode, Background mode, Guard, Pack, Approval granularity; Value unit to the annex |
| §4 Questionnaire | A01 to A03, A06, A07 kept; A04, A05 to the annex (they drive prioritisation); B, C, G, H, I kept; D and F to the annex; E trimmed to what knowledge retention needs; J trimmed to the seat model; new K |
| §5 Functional requirements | Musts kept where the operator needs them; FR-005, FR-008, FR-014, FR-015, FR-021, FR-022 to the annex or retired (the builder decides each, recorded in the mapping); FR-006 kept only as investigating a card's problem before implementing; new FR-031 onward |
| §6 Autonomy and governance | levels and matrix kept; APPROVAL can be satisfied by a delivery plan item under a `plan` client; R4 to the annex; the guard principle added; §6.4.3 approval validity extended to plans (ID, expiry, exact match) |
| §7 Work items | categories, lifecycle, eligibility, gate and failure kept; mandatory fields lose the value score, impact estimate and observation window (to the annex); `Monitoring` and `Outcome Verified` to the annex; dedup kept for cards the operator proposes |
| §8 Investigation protocol | to the annex, except the minimal "investigate before implementing a bug card" kept in §7 |
| §9 Prioritisation | to the annex; the user picks the card in the core |
| §10 Knowledge | trimmed: retained knowledge, staleness, epistemic status, per-client isolation; bulk ingestion no longer a core Must |
| §11 Outcome verification | to the annex; delivery verification is §7.6 |
| §12 Intelligence | to the annex |
| §13 Economics | shrunk to the seat model (see above); ECON IDs kept where the rule holds, the rest retired or to the annex |
| §14 Security | kept in full; SEC-15 onward added |
| §15 Architecture | becomes architecture constraints: the boundaries (4 and 7 to the annex), enforcement points 8 and 9 not bypassable, every technology choice an ADR, agent contracts with implementer and verifier separate |
| §16 Data model | discovery entities (Observation, Hypothesis, ExternalIntelligence, BusinessObjective, ProductMetric, OutcomeMeasurement) to the annex; Client and DeliveryPlan added |
| §17 Acceptance tests | kept where the requirement stays; discovery ones to the annex; new tests for plan approval (an off-plan write asks; a changed diff expires the plan; a `per-write` client asks per write), client isolation, session mode |
| §18 Deliverables | updated: `.agentic/` gains `client.json`; the P2 deliverables become onboarding deliverables |
| §19 Definition of Done | rewritten for the operator; the discovery items move to the annex's own done list |

## Deliverables of the rewrite

1. `SPEC.md` version 3.0, with the change history entry and Annex A.
2. `docs/spec-history/2026-11-29-v2.2-to-v3.0.md`: why, what changed, and the ID mapping table
   (every 2.2 ID with its fate and, where it moved or merged, its new home).
3. A decision-log entry for the material change, once the user approves the text.

## Follow-on work (after approval, not part of the rewrite)

- Roadmap: I2 becomes delivery plans (action IDs for lists, granularity per client); I3 slims to
  the seat model; I4 is the card flow; I8 and I9 move under the annex.
- `docs/requirements.md`, `docs/architecture.md`, `docs/workflows.md`, `docs/agent-contracts.md`,
  `docs/security-and-autonomy.md`, `docs/economic-controls.md`, `docs/acceptance-tests.md` and
  `templates/.agentic/` brought in line, with a `client.json` template.
- Decision-log entries for the change to ADR 0006 (plan approval) and to the guard-wall design
  (one presence approval per plan, pushes matching a plan).
- The first Project's `questionnaire-answers.md` remapped to the 3.0 IDs, and its `client.json`
  written with granularity `per-write`.

## Left to the builder

The exact wording and order of sections; the exact list of K questions; the fate of each
individual FR, ECON and AT ID within the guidance above, recorded in the mapping; how much of §13's
formulas survive; whether the onboarding procedure keeps the question statuses and modes verbatim.
