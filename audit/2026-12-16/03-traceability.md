# Specification-to-Implementation Traceability

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the specification reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).

judgement. "Unverified" marks a claim taken from a document without checking it against code or a
running system. "NYS" means "Not yet scheduled per roadmap": the requirement belongs to an
increment after I1, so its absence is not a defect.



Legend for "Depth": **D** verified deeply by reading the deciding code path (and the vectors or
tests named); **L** lighter reading (the class, a few lines, or a document cross-check); **R**
taken from the roadmap or `acceptance-tests.md` without code verification (unverified).

## 1 Functional requirements (SPEC §5)

| ID | Spec ref | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|---|
| FR-001 | §5, §8 | none | NYS (I6) | | R |
| FR-002 | §5, §8 | none | NYS (I6) | | R |
| FR-003 | §5 | guard only: `MatrixRows.ShellRows`/`McpRows` (R2, R3), packs in `RemoteWritesRule.KnownPacks` | NYS (I4) | board writes are gated by the guard; no integration exists | L |
| FR-004 | §5 | provided by the Claude Code runtime | Not applicable (to apdlc code) | requirements.md: "done by the runtime; recorded from I4" | L |
| FR-006 | §5, §7.9 | none | NYS (I4) | | R |
| FR-007 | §5 | none | NYS (I4) | | R |
| FR-009 | §5, §7.5 | none (worktree handling is the user's) | NYS (I4) | | R |
| FR-010 | §5, §7.7 | none | NYS (I4) | | R |
| FR-011 | §5 | none (no workflow state yet) | NYS (I3, I4) | | R |
| FR-012 | §5 | `Dispatcher.Answer` + `JsonLinesAuditSink` (every verdict, by hash); `ControlStore` log | Partial | actions and decisions recorded only as guard verdicts; no decision or evidence records (I4) | D |
| FR-013 | §5, §6 | `Dispatcher`, `ServiceRules.Build` (fixed order), rules in `src/Apdlc.Core/Rules` | Partial | running in **shadow** on the first Project (roadmap Progress I1); R5, R6, R12 not enforced (I3, I4); enabled per Project only (decision log 2026-11-28) | D |
| FR-016 | §5, §8.2 | none | NYS (I6) | | R |
| FR-017 | §5, §6.5 | none | NYS (I2, I5) | | R |
| FR-018 | §5, §2 | `ShadowComparison` (`apdlc compare`), `tools/replay` | Partial | false-block measurement only; no reports (I5) | L |
| FR-019 | §5 | one provider (ADR 0001) | Partial | deviation recorded in requirements.md §2 (as SPEC §0.1 requires for a Should) | L |
| FR-020 | §5 | `ProjectLocator` from cwd, `service.json` project list, per-Project `.agentic/` | Partial | several Projects yes; Client level not read (`project.client` ignored by `ProjectConfig.Parse`); requirements.md claims "per-Project databases" which do not exist | D |
| FR-023 | §5, §9.3 | none | NYS (I3) | | R |
| FR-024 | §5, §9.2 | none | NYS (I3) | | R |
| FR-025 | §5 | none | NYS (I3) | | R |
| FR-026 | §5, §9.4 | none | NYS (I3, I7) | | R |
| FR-027 | §5, §9.6 | none | NYS (I3, I5) | | R |
| FR-028 | §5 | none | NYS (I5); deviation recorded | | R |
| FR-029 | §5, SEC-11 | `KillSwitchRule`, `ControlStore`, `Program.ControlCommand`, `POST /control/{action}` | Partial | switch and revocation per Project or global work; per Client missing (I2); process stop within 60 s (I3); semantics differ from the target docs (SPEC-06) | D |
| FR-030 | §5, C10 | `ClaimsRule`, `FileClaimStore`, `ClaimsAnalysis` | Partial | one writer per checkout built in I1, ahead of requirements.md's "I4"; board assignment checks (I4) | L |
| FR-031 | §5, §6.6 | none | NYS (I2, I4, I5) | | R |
| FR-032 | §5, K02 | none (`approval_granularity` not read) | NYS (I2) | | L |
| FR-033 | §5 | none | NYS (I2, I6) | today a session of one Project can read any other Project's files (R1 has no scope check); the single audit file holds every Project's cwd (SPEC-05, SPEC-07) | L |
| FR-034 | §5, §7.1 | none | NYS (I4) | | R |
| FR-035 | §5, §7.1 | none | NYS (I7) | | R |

Annex A (FR-005, FR-008, FR-014, FR-015, FR-021): not applicable to the first Project; I8, I9.

## 2 Autonomy matrix rows (SPEC §6.2)

| Row | Spec ref | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|---|
| R1 | §6.2 | reads pass every rule (`Dispatcher.ReadTools`; `IsStrictlyReadOnly`) | Partial | "within granted scopes" not checked; FR-033 (I2, I6) | L |
| R2 | §6.2, C04 | `MatrixRows.Level("R2")` default APPROVAL, allowed A/N/Au; `ShellRows` (`gh issue create`, `glab issue create`, `az boards work-item create`), `McpRows`; `RemoteWritesRule` | Compliant (guard layer) | NOTIFY held as APPROVAL until I2 (recorded, decision log 2026-11-29); forms beyond the listed CLIs and REST stay gated, which is the safe side | D |
| R3 | §6.2, C05 | `MatrixRows.Level("R3")`; `AutonomyPolicy.Read` takes the strictest field value | Compliant (guard layer) | per-field levels collapse to the strictest (conservative, recorded) | D |
| R4 | Annex A | none | Not applicable | Annex A | L |
| R5 | §6.2, G01 | none | NYS (I4) | template key exists, not read | L |
| R6 | §6.2, G02 | none | NYS (I4) | | L |
| R7 | §6.2, G03 | `MatrixRows.Level("R7","local"/"push")`, `NotPlainPush`, `RepositoryScope.AllInside`; `AutonomyRule` gates commits when local = APPROVAL | Compliant (guard layer) | allowed levels match §6.2; template key names match the prefix match (`local_branch_and_commit`, `push_and_open_pr`) | D |
| R8 | §6.2, G04 | `R8Action` (verb read word by word), `MatrixRows` R8 F/A/Au, `core/r8-calls.json`, `forbidden-r8.json` | Compliant (guard layer) | FORBIDDEN denied with no route, marker included (§6.4 item 2) | D |
| R9 | §6.2, G05 | `AutonomyRule` deploy gate, stricter of R9 and R10 | Compliant (guard layer) | environment cannot be told from a command: stricter row (recorded) | D |
| R10 | §6.2, G06 | same | Compliant (guard layer) | same | D |
| R11 | §6.2, G07, SEC-06 | `AutonomyRule` hard-coded list (SQL deletes and grants, cloud deletes, security policy) | **Divergent** | G07 extensions and template `restricted_actions` are never read; three default categories (payment, contractual, external spending) not detectable and deferred to I2 escalations (recorded); G07 gap unrecorded (SPEC-01) | D |
| R12 | §6.2, J07 | none | NYS (I3) | | L |
| R13 | §6.2, §1.1 | `RepositoryScope` (outside B01 or read-only: deny, no route), `SelfProtectionRule` (data root writes denied), `KillSwitchRule` (control files) | Partial | repository and guard-state parts built; budget, provider and other-Client parts NYS (I2, I3, I6) | D |

## 3 Policy enforcement rules (SPEC §6.3)

| ID | Spec ref | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|---|
| POL-01 | §6.3 | `Dispatcher`, `ServiceRules`; `core.tools` refuses unknown tools (`ToolsRule`) | Partial | deterministic and outside the model (fact); not enforcing yet (shadow); applies only where the plugin is enabled per Project; R5, R6, R12 rows unread | D |
| POL-02 | §6.3 | none | NYS (I2, the wall: read-only tokens, write tokens held by the service) | open security finding of the first Project recorded in security-and-autonomy.md §4 | L |
| POL-03 | §6.3 | none | NYS (I3, I4) | | R |
| POL-04 | §6.3, §0.3 | `SelfProtectionRule` asks on `.agentic/` writes; `AutonomyPolicy.Level` reads the file on every call | **Divergent** | no AuditEvent for a configuration change; no "loaded by hash" although security-and-autonomy.md:11 says so (SPEC-02); the wall design pins policy in the service (decision log 2026-12-09), not built | D |
| POL-05 | §6.3, B01 | `RepositoryScope`, `core/repository-scope.json` | Compliant (guard layer) | where no list exists nothing passes at AUTONOMOUS (template comment, code) | L |
| POL-06 | Annex A | none | Not applicable | | L |

## 4 Security, quality and reliability (SPEC §10)

| ID | Spec ref | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|---|
| SEC-01 | §10 | approval marker asked, never passed (`RemoteWritesRule.LegacyMarker`, `core/approval-marker.json`) | Partial | covers approvals in commands; channel (I2) | L |
| SEC-02 | §10, §6.5.3 | same | Partial | AT-28 I1 part only | L |
| SEC-03 | §10 | per-Project packs and `mcp_servers` mapping (`ProjectConfig.McpServerMap`) | Partial | agent-level least privilege NYS (I2, I4) | L |
| SEC-04 | §10 | `core.secret-leak` (PostToolUse, `CoreRules.cs:360`), `core.secret-write`; audit keeps SHA-256 and length (`AuditEvent.From`) | Compliant (guard scope) | the audit stores `cwd` in clear (Dispatcher.cs `AuditEvent`); not a credential, but undocumented (DOC-11) | D |
| SEC-05 | §10 | none | NYS (I4, I7) | | R |
| SEC-06 | §10 | R13 parts (above), R11 hard-coded | Partial | see R11 Divergent | D |
| SEC-07 | §10 | none | NYS (I4) | | R |
| SEC-08 | §10 | none | NYS (I2, I4) | | R |
| SEC-09 | §10 | none | NYS (I3) | | R |
| SEC-10 | §10 | none | NYS (I4) | | R |
| SEC-11 | §10 | `KillSwitchRule`, `ControlStore` | Partial | per Client missing (I2); 60 s process stop (I3); unreadable control file with no cache reads as "off" (ControlStore.cs:63-66), cross-area for security | D |
| SEC-12 | §10 | none identifiable | Unclear | D06 and K01 are not represented in code; the requirement has no criterion (§1.5) | L |
| SEC-13 | §10 | none | NYS (I4) | | R |
| SEC-14 | §10 | `JsonLinesAuditSink` (append, one file per day), service ACLs (ADR 0012) | Partial | append-only by file mode and ACL, not by schema; fields lack agent identity or role, reasons and policy refs; control-log `set_by` is caller-declared via `--by` (Program.cs:88-89) (SPEC-04) | D |
| SEC-15 | §10 | none | NYS (I2, I6) | interim: one audit file for every Project and Client (SPEC-05) | L |
| SEC-16 | §10 | none | NYS (I2, the wall) | | R |
| SEC-17 | §10, §6.4 | `Dispatcher.Evaluate` (rule error refuses a changing call), `Dispatcher.Answer` (audit failure in enforce), `send.sh` (exit 2 on every failure; socket never retried over TCP), `/hook` 400 on unreadable payload, 500 on broken `project.json` in enforce; `HookScriptTests` | Compliant | the kill-switch store read is the exception noted under SEC-11 | D |
| SEC-18 | §10, §6.4 item 4 | `SelfProtectionRule`, `GuardPaths`, `GuardShellTargets`, `GitRunConfig`; data root denied; service ACLs | Compliant (guard layer) | known limits listed in security-and-autonomy.md:244-251 (writes by unread programs) | L |

## 5 Economic control rules (SPEC §9)

| IDs | Spec ref | Implementation ref | Status | Note | Depth |
|---|---|---|---|---|---|
| ECON-01 to ECON-14 | §9.1 to §9.5 | none (`economic-policy.json` template only, not read) | NYS (I3) | 14 IDs | R |
| ECON-15, ECON-16 | §9.6, §8 | none | NYS (I6) | 2 IDs | R |

## 6 Acceptance tests (SPEC §13)

| ID | Spec ref | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|---|
| AT-10 | §13 | `core/deploy.json`, `restricted.json`, `forbidden-r8.json`; `RefusalAuditTests` | Partial | simulated (vectors), and the service is in shadow, so "refused by the enforcement point" holds only in enforce; R11 extensions untested (SPEC-01) | L |
| AT-14 | §13 | `RefusalAuditTests` | Partial | audit part only; SEC-10 chain I4 | L |
| AT-28 | §13 | `core/approval-marker.json` | Partial | I1 part; channel I2 | L |
| AT-30 | §13 | `KillSwitchTests` | Partial | switch part; 60 s process stop (I3); per Client (I2) | L |
| AT-36 | §13 | `HookScriptTests.Service_down_exits_2`, `A_dead_socket_exits_2_and_never_tries_tcp`, `An_http_error_from_the_service_exits_2`; `DispatcherFailClosedTests` | Compliant (simulated in tests, real once on 2026-11-28 per acceptance-tests.md) | acceptance-tests.md cites the manual run, not `HookScriptTests` (SPEC-11) | L |
| AT-39 | §13 | `core/self-protection.json`, `guard-files.json`, `git-config.json`, `guard-links.json`, `spliced-programs.json` | Compliant (guard layer, simulated) | | L |
| AT-01, 02, 04, 05, 07, 08, 09, 11, 15 to 20, 22 to 27, 29, 31 to 35, 37, 38, 40 | §13 | none | NYS (I2 to I7) | 29 IDs, per acceptance-tests.md | R |

Annex A tests (AT-03, 06, 12, 13, 21): not applicable to the first Project.

## 7 Other normative clauses checked

| Clause | Implementation ref | Status | Deviation or gap | Depth |
|---|---|---|---|---|
| §6.4 answer by who must act (deny, pass, ask) | `Dispatcher.Evaluate` (deny over ask over none), `HookOutput` (`permissionDecision` ask/deny), rule set | Compliant | | D |
| §6.4 transitional marker: asked, never passed | `RemoteWritesRule`, `AutonomyRule` (Ask when marked, Deny otherwise) | Compliant | | D |
| §0.3 every configuration change produces an AuditEvent | none | **Missing** | an asked write to `.agentic/` is audited only as a hashed tool call; changes made outside a session leave no record (SPEC-02) | D |
| §12 data model (and ADR 0004) | JSON stores: `audit/audit-<date>.jsonl`, `control.json`, `control-log.jsonl`, `claims/<resource>.json` | Divergent (recorded 2026-12-09) | data-model.md not updated (DOC-06, SPEC-05) | D |
| §15.1 documents kept current | see section 3 | Partial | DOC-01 to DOC-08 | L |
| §15.2 configuration files | `project.json` and `autonomy-policy.json` read; `client.json`, `operator.json`, `economic-policy.json` not read | Partial | template claims a `doctor` check of `client.json` (SPEC-03) | D |

## 8 Counts per status

123 rows counted (each ID once; ECON-01 to ECON-16 counted as 16, grouped AT rows as 29).

| Status | Count |
|---|---|
| Compliant (most "guard layer" scope) | 14 |
| Partial | 22 |
| Divergent | 3 (R11, POL-04, §12 data model) |
| Missing | 1 (§0.3 configuration audit) |
| Unclear | 1 (SEC-12) |
| Not applicable | 3 (FR-004, R4, POL-06) |
| Not yet scheduled per roadmap | 79 |

Depth: 24 rows verified deeply (D), 28 by lighter reading (L), 71 taken from the roadmap or
`acceptance-tests.md` (R; every R row is NYS). No row was marked Compliant or Partial on R depth.

---

