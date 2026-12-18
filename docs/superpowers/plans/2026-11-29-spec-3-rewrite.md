# SPEC.md 3.0 Rewrite Implementation Plan

**Status:** executed in #19, #20

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Rewrite SPEC.md 2.2 as version 3.0, the specification of a delivery operator, with discovery condensed into Annex A and every 2.2 ID given a recorded fate.

**Architecture:** The new text replaces SPEC.md on its own branch, section group by section group; each task also fills the rows of an ID mapping table for the IDs it touches. A small script proves the mapping is complete against the 2.2 text read from `master`. Review happens in two stages (core, then annex); the version becomes 3.0 only after both.

**Tech Stack:** Markdown; Git Bash for the checks (`grep`, `git show`); the repository's `hygiene.sh` and `apdlc check-names`.

**Spec:** `docs/superpowers/specs/2026-11-29-spec-3-consolidation-design.md` (approved by the user on 2026-11-29). The text being rewritten: `git show master:SPEC.md` (version 2.2).

## Global Constraints

- Work on a branch `docs/spec-3` cut from `master`, in its own worktree: the current checkout holds uncommitted guard-layer work that must not mix with this change.
- `SPEC.md` is the user's normative text: the user approved this rewrite's direction (the design); the final text is approved again in two stages (Task 9, Task 11).
- No em dash (U+2014) anywhere in the new SPEC.md, the spec-history note, or a commit message. Check: `grep -c $'\xe2\x80\x94' <file>` prints 0.
- Generic content only: no client, customer, host or person name, no machine path. Examples use the synthetic user `someone`.
- English; absolute dates (`2026-11-29`).
- §0.2: a 2.2 ID is never reused for a different meaning. Fates: `Kept`, `Changed`, `Moved to annex`, `Merged into <ID>`, `Retired`. New IDs: questionnaire section `K01` onward, `FR-031` onward, `SEC-15` onward, `AT-32` onward.
- Runtime-neutral text: "the agent runtime", "the policy enforcement point", "the datastore". Claude Code, C#, the container, SQLite and Windows Hello stay in the ADRs and are never named in SPEC.md.
- Commits only on the user's word, staged by named paths, Conventional Commits (`docs(spec): ...`) with a body saying why, no Claude signature. Push and pull request only on the user's word in the same turn (`/pr-flow`).
- Before each commit: the private-name check against every registered Project, then `bash .github/scripts/hygiene.sh` (repository `CLAUDE.md`).
- No code, vector, ADR, template or Project configuration changes in this plan (design, Non-goals), except `hygiene.sh` in Task 11.

## Review Focus

1. **A protection weakened while condensing.** Fail closed, materiality (§1.3), escalation triggers (§6.4.1), R13 FORBIDDEN, the gate floor (§7.6), independent verification, the kill switch, silence never approving, approval text in ingested content never valid: each must still be stated in 3.0. Check in Task 9, step 2.
2. **A 2.2 ID reused or lost.** An ID dropped from the mapping, or a new rule given an old number. Checked by the mapping script in every task from Task 2 on.
3. **The guard principle and the matrix contradicting each other.** R7 or R8 allows AUTONOMOUS while the principle text reads as "always deny remote writes". Task 5 states how the principle answers per level; Task 9 step 2 checks it.
4. **Core and annex disagreeing.** A core rule referencing an annex-only entity (OutcomeMeasurement, value score) as if always present. Check in Task 10, step 3.
5. **The first Project's running setup contradicting a new Must without a follow-on line.** For example, the presence rule (SEC-15 onward) or `client.json`, which do not exist yet. Each such Must is listed under "Not yet met on acceptance" in the spec-history note (Task 11).

---

### Task 1: The mapping check and the spec-history note skeleton

**Files:**
- Create: `.github/scripts/spec-id-mapping.sh`
- Create: `docs/spec-history/2026-11-29-v2.2-to-v3.0.md`

**Interfaces:**
- Produces: `bash .github/scripts/spec-id-mapping.sh <old-spec-file> <mapping-note> [<new-spec-file>]`, exit 0 when complete. Every later task runs it as `bash .github/scripts/spec-id-mapping.sh <(git show master:SPEC.md) docs/spec-history/2026-11-29-v2.2-to-v3.0.md SPEC.md`.
- Produces: the mapping table in the note, header row exactly `| 2.2 ID | Fate | 3.0 home | Note |`.

- [ ] **Step 1: Write the note skeleton**

Sections: `# Specification change 2.2 to 3.0 (2026-11-29)`, `Type` (material, §1.3 item 6), `Issue`, `Change`, `Impact`, `Not yet met on acceptance`, `ID mapping` (the table, empty), `Text of 2.2` (cites `git show <commit>:SPEC.md` for the last 2.2 commit). Follow the shape of `docs/spec-history/2026-11-28-v2.1-to-v2.2.md`.

- [ ] **Step 2: Write the script**

IDs are read from the old spec with `\b[A-J][0-9]{2}\b|\bK[0-9]{2}\b|FR-[0-9]{3}|POL-[0-9]{2}|ECON-[0-9]{2}|SEC-[0-9]{2}|AT-[0-9]{2}|\bR[0-9]{1,2}\b`. The script fails, listing the IDs, when:
- an old ID has no row in the mapping table (first column);
- a row's Fate is not one of `Kept`, `Changed`, `Moved to annex`, `Merged into <ID>`, `Retired`;
- with the third argument: an old ID marked `Retired` or `Merged into` is still defined in the new spec (appears at the start of a table row, `| <ID> |`, or as `**<ID>.**`);
- with the third argument: the new spec defines an ID of the new ranges (`K..`, `FR-031+`, `SEC-15+`, `AT-32+`) that also appears in the old spec.

Header comment: what it checks and why (§0.2), as in `hygiene.sh`.

- [ ] **Step 3: Run it to see it fail**

Run: `bash .github/scripts/spec-id-mapping.sh <(git show master:SPEC.md) docs/spec-history/2026-11-29-v2.2-to-v3.0.md`
Expected: exit 1, listing 190 unmapped IDs (the count measured on 2026-11-29).

- [ ] **Step 4: Commit (on the user's word)**

```bash
git add .github/scripts/spec-id-mapping.sh docs/spec-history/2026-11-29-v2.2-to-v3.0.md
git commit -m "docs(spec): ID mapping check and the 2.2 to 3.0 note skeleton"
```

### Task 2: Header, conventions, decision authority, mission, glossary

**Files:**
- Modify: `SPEC.md` (replace the header, §0 to §3)
- Modify: `docs/spec-history/2026-11-29-v2.2-to-v3.0.md` (mapping rows)

**Interfaces:**
- Produces: section numbers later tasks use. 3.0 outline (fixed here, later tasks fill it): §0 Conventions, §1 Decision authority and truthfulness, §2 Mission, §3 Glossary, §4 Questionnaire and configuration levels, §5 Functional requirements, §6 Autonomy, guard and approval, §7 A card's flow, §8 Knowledge, §9 Economics of a subscription seat, §10 Security, §11 Architecture constraints, §12 Data model, §13 Acceptance tests, §14 Onboarding a client, §15 Deliverables and configuration files, §16 Definition of Done, Annex A Discovery.
- Produces: glossary terms used verbatim later: Operator, Client, Project, Card, Delivery plan, Delivery screen, Approval granularity (`plan`, `per-write`), Session mode, Background mode, Guard, Pack.

- [ ] **Step 1: Write the header and §0**: status `3.0 draft, under review`, change history kept with a 3.0 row marked draft; §0.2 gains `Moved to annex` and the new ID ranges; `[config]` rule kept.
- [ ] **Step 2: Write §1**: 2.2 §1.3 materiality (all seven items), §1.5 truthfulness, §1.6 change control, kept in meaning; 2.2 §1.4 becomes the default posture of a newly onboarded client (pointer to §14).
- [ ] **Step 3: Write §2** from design "What the user decided" items 1, 4, 5: mission, the four distinct records (discover, decide, implement, verify) reduced to decide, implement, verify, deliver; 2.2 mission items 4, 5, 7, 12 marked for the annex. Primary objective restated: intervention only where a decision is the user's; success metrics from the design (interventions per card, guard questions per session under about one, zero new false blocks).
- [ ] **Step 4: Write §3** with the 2.2 terms that stay plus the new terms above.
- [ ] **Step 5: Fill mapping rows** for every 2.2 ID these sections define or retire, then run the script with the third argument. Expected: still exit 1, but none of the IDs owned by 2.2 §0 to §3 listed.
- [ ] **Step 6: Commit (on the user's word)**: `docs(spec): 3.0 conventions, authority, mission and glossary`.

### Task 3: Questionnaire, configuration levels, configuration files

**Files:**
- Modify: `SPEC.md` (§4, §15)
- Modify: the note (mapping rows for A01 to J08)

**Interfaces:**
- Consumes: glossary terms (Task 2).
- Produces: the K IDs and the three level names (`operator`, `client`, `project`) and file names `operator.json` (data root), `.agentic/client.json`, `.agentic/project.json`, used by Tasks 5, 6, 8.

- [ ] **Step 1: Write §4**: resolution modes and statuses kept (2.2 §1.2.1, §1.2.2, §1.2.3 answer record); the levels rule (a lower level narrows, never widens); questions grouped by level per the design's "Three levels of answers". Kept: A01 to A03, A06, A07, B, C, E (trimmed), G, H, I, J01 to J05, J07, J08. A04, A05, D, F to the annex. New K questions at least: K01 client AI policy (narrows I01), K02 approval granularity (default `per-write`), K03 language rules for client-facing text, K04 approvers when different from H05, K05 background mode allowed (default no). I01 `Merged into K01` where it is client policy, or `Changed` if kept at operator level as the outer list: pick one and record why.
- [ ] **Step 2: Write §15**: deliverables of onboarding (from 2.2 §18.1), maintained documents (2.2 §18.2), configuration files table with `operator.json`, `client.json`, `project.json`, `questionnaire-answers.md`, `autonomy-policy.json`, `economic-policy.json`; `objectives.md` only when the annex is enabled. Secrets never in these files (SEC-04).
- [ ] **Step 3: Fill mapping rows** for A01 to J08; run the script. Expected: no questionnaire ID listed.
- [ ] **Step 4: Commit (on the user's word)**: `docs(spec): 3.0 questionnaire by level and configuration files`.

### Task 4: Functional requirements

**Files:**
- Modify: `SPEC.md` (§5); the note (FR rows)

**Interfaces:**
- Produces: FR-031 onward, referenced by Task 8's acceptance tests: at least FR-031 delivery plan and delivery screen, FR-032 approval granularity per client, FR-033 client isolation, FR-034 session mode, FR-035 background mode behind its three preconditions.

- [ ] **Step 1: Write §5**: each 2.2 FR given a fate per the design table (FR-005, FR-008, FR-014, FR-015, FR-021, FR-022 to the annex or retired; FR-006 kept as investigating a card's problem); priorities kept unless the design changes them; "Verified by" column pointing at 3.0 AT IDs (filled finally in Task 8).
- [ ] **Step 2: Fill FR mapping rows; run the script.** Expected: no FR listed.
- [ ] **Step 3: Commit (on the user's word)**: `docs(spec): 3.0 functional requirements for the delivery operator`.

### Task 5: Autonomy, guard and approval

**Files:**
- Modify: `SPEC.md` (§6); the note (R1 to R13, POL rows)

**Interfaces:**
- Consumes: K02 (Task 3), FR-031, FR-032 (Task 4).
- Produces: the Delivery plan validity rules that Task 6 and Task 8 reference as §6.5 (numbering inside §6 is the writer's, but name the subsection "Delivery plans").

- [ ] **Step 1: Write levels, matrix and POL rules**: matrix rows kept; R4 to the annex; R5 note: the user picks the card while priorities are provisional; R7 split into local (branches, commits) and remote (push, pull request) if the writer finds it clearer, recorded as `Changed`.
- [ ] **Step 2: Write the guard principle** exactly as the design's builder-check answer: per level, how the enforcement point answers (FORBIDDEN denied; APPROVAL without valid approval or plan item denied; covered by a valid approval or plan item passes; what only the user can judge and no row covers is asked; the legacy marker's ask is transitional). Plus a self-protection rule: what decides the guard is never changed by a session without the user.
- [ ] **Step 3: Write escalation and approval**: 2.2 §6.4.1 triggers kept (add: an ambiguous requirement under trigger 3 if not already covered); §6.4.2 contents kept; §6.4.3 extended: an approval refers to an action ID or a delivery plan ID; a plan approval covers exactly its listed writes; any other write needs its own approval; a plan expires when the diff changes after approval or after `[config, default: 24 h]`; under `per-write`, each write needs its own approval; presence for hard-to-undo customer-visible writes (one presence per plan under `plan`, per write under `per-write`).
- [ ] **Step 4: Keep §6.5 limits** (2.2) with "one card per session" in session mode.
- [ ] **Step 5: Fill R and POL mapping rows; run the script.** Expected: no R or POL ID listed.
- [ ] **Step 6: Commit (on the user's word)**: `docs(spec): 3.0 guard principle and delivery plan approval`.

### Task 6: A card's flow

**Files:**
- Modify: `SPEC.md` (§7); the note (rows for anything 2.2 §7, §8 and §9 defined that carries an ID)

**Interfaces:**
- Consumes: the Delivery plans subsection (Task 5).

- [ ] **Step 1: Write §7** from design decisions 2, 4, 5: user picks the card; spec, implementation, independent verification and gate run without stopping; stops only on an escalation trigger or exhausted recovery; the delivery screen contents (diff summary, criteria with evidence, verifiers' verdicts, delivery plan); session mode (one card per session, the user's PC) and background mode (per client, only with J01, admission in force and an answer for host-only builds). Categories, lifecycle (without `Monitoring` and `Outcome Verified`), mandatory fields (without value score, impact estimate, observation window), eligibility, dedup for cards the operator proposes, gate floor (2.2 §7.6 in full), failure (2.2 §7.7), and the minimal investigation before a bug card.
- [ ] **Step 2: Fill mapping rows; run the script.**
- [ ] **Step 3: Commit (on the user's word)**: `docs(spec): 3.0 card flow, session and background modes`.

### Task 7: Knowledge and the economics of a seat

**Files:**
- Modify: `SPEC.md` (§8, §9); the note (E and ECON rows)

- [ ] **Step 1: Write §8**: retained knowledge, staleness, epistemic status, per-client isolation of knowledge and memory; bulk ingestion no longer a core Must.
- [ ] **Step 2: Write §9**: ECON-01 with its 2.2 scope paragraph, ECON-02 to ECON-05, ECON-08 to ECON-10, ECON-13, ECON-14 kept where the rule holds for a seat with usage windows, no overage and admission of system-started runs; budget states kept in a simpler form if the writer can do it without changing their conditions; value unit, shadow price, value-aware selection to the annex. Each ECON ID gets a fate.
- [ ] **Step 3: Fill mapping rows; run the script.**
- [ ] **Step 4: Commit (on the user's word)**: `docs(spec): 3.0 knowledge and seat economics`.

### Task 8: Security, architecture constraints, data model, acceptance tests, onboarding, done

**Files:**
- Modify: `SPEC.md` (§10 to §14, §16); the note (SEC, AT rows)

**Interfaces:**
- Consumes: FR-031 to FR-035 (Task 4), K IDs (Task 3), Delivery plans (Task 5).

- [ ] **Step 1: Write §10**: SEC-01 to SEC-14 kept; SEC-15 client isolation (no data, knowledge, memory or credential crosses clients), SEC-16 presence for customer-visible hard-to-undo writes, SEC-17 fail closed when the enforcement point cannot answer, SEC-18 self-protection of the guard's configuration.
- [ ] **Step 2: Write §11**: boundaries (2.2 §15 boundaries 4 and 7 to the annex), 8 and 9 not bypassable, every technology choice an ADR, agent contracts with implementer and independent verifier separate.
- [ ] **Step 3: Write §12**: entities without the discovery group (to the annex), plus Client and DeliveryPlan; synthetic marker kept.
- [ ] **Step 4: Write §13**: 2.2 ATs kept where their requirement stays; AT-32 onward at least: an off-plan write is not passed; a changed diff expires the plan; a `per-write` client needs one approval per write; nothing of one client is readable from another client's Project; the enforcement point down means refusal; background mode refused while a precondition is missing.
- [ ] **Step 5: Write §14**: onboarding a client from 2.2 §1.1 P0 to P2 and §1.2.4 (batches of five questions), and the default posture (2.2 §1.4).
- [ ] **Step 6: Write §16**: Definition of Done for the operator.
- [ ] **Step 7: Fill SEC and AT rows; run the script with the third argument.** Expected: only IDs owned by the annex listed (those not yet given rows).
- [ ] **Step 8: Commit (on the user's word)**: `docs(spec): 3.0 security, architecture, data, tests and onboarding`.

### Task 9: Stage 1 checkpoint, the user reviews the core

- [ ] **Step 1: Checks**: em dash count 0 in SPEC.md and the note; hygiene; private-name check; `wc -l SPEC.md` recorded (the core alone, target about 400 lines, an estimate).
- [ ] **Step 2: Review Focus 1 and 3**: for each protection in Review Focus 1, `grep` its anchor in the new SPEC.md and list where it lives; read §6 for the principle against R7 and R8.
- [ ] **Step 3: Design conformance**: run the `design-conformance-reviewer` agent on the branch diff; fix what is a contradiction; list stale documents as follow-on in the note.
- [ ] **Step 4: Hand the core to the user.** Stop here until the user approves the core text. Apply their changes before Task 10.

### Task 10: Annex A, Discovery

**Files:**
- Modify: `SPEC.md` (Annex A); the note (remaining rows)

- [ ] **Step 1: Write Annex A** condensed: 2.2 §8 investigation protocol, §9 prioritisation (classes, value score formulas kept), §11 outcome verification and causality, §12 intelligence, A04, A05, D, F questions, R4, the moved FRs, ECONs, entities, ATs and DoD items. Each keeps its ID and meaning. States at its top: normative only for a Project that enables it in `project.json`.
- [ ] **Step 2: Fill the last mapping rows; run the script with the third argument.** Expected: exit 0.
- [ ] **Step 3: Review Focus 4**: grep the core for each annex-only entity and term (OutcomeMeasurement, value score, ValueRatio, Observation, telemetry); each hit must be conditional on the annex being enabled.
- [ ] **Step 4: Hand the annex to the user.** Stop until approved.

### Task 11: Version 3.0

**Files:**
- Modify: `SPEC.md` (header, change history), the note, `.github/scripts/hygiene.sh`, `docs/decision-log.md`, `docs/superpowers/specs/2026-11-29-spec-3-consolidation-design.md` (status line)

- [ ] **Step 1: Set version 3.0**, status "Baseline, accepted <date of the user's approval>", change history row (Material, approved).
- [ ] **Step 2: Complete the note**: Issue, Change, Impact, "Not yet met on acceptance" (every new Must not built today: SEC-16 presence, `client.json` and `operator.json`, delivery plans, K answers for the first Project) and the follow-on list from the design.
- [ ] **Step 3: Remove the SPEC.md exclusion** from the em dash check in `hygiene.sh` (the new text has none) and update its header comment.
- [ ] **Step 4: Decision-log entries**: the 3.0 change (material, user); the change to ADR 0006 (plan approval); the change to the guard-wall design (one presence per plan, pushes matching a plan).
- [ ] **Step 5: Mark the design** "approved 2026-11-29, implemented in SPEC.md 3.0".
- [ ] **Step 6: Run everything**: mapping script exit 0, hygiene clean, private-name check clean.
- [ ] **Step 7: Commit (on the user's word)**: `docs(spec): SPEC.md 3.0, the delivery operator`; then `/pr-flow` on the user's word.
