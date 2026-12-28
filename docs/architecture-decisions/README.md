# Architecture decision records

One file per major technology decision (SPEC.md 3.0 §11). 0001 to 0011 accepted on 2026-11-28, when
the user approved the architecture at the end of P2 under spec 2.2; 0012 accepted on 2026-11-29;
0013 accepted on 2026-12-16.

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-agent-runtime-claude-code.md) | Agent runtime: Claude Code | accepted; amended by 0013 |
| [0002](0002-packaging-plugins-local-marketplace.md) | Packaging: Claude Code plugins from a local marketplace, three layers | accepted |
| [0003](0003-language-csharp-dotnet11-native.md) | Language: C# on .NET 11 for the whole core, one native binary per platform | accepted |
| [0004](0004-datastore-sqlite-per-project.md) | Datastore: SQLite, one system database plus one per Project | accepted; amended by the decision log 2026-12-09 and 2026-12-16 (JSON files today, SQLite from I2's records on) |
| [0005](0005-policy-enforcement-one-dispatcher-per-event.md) | Policy enforcement: one dispatcher, reached once per hook event | accepted; hook events as built: decision log 2026-12-16 |
| [0006](0006-approvals-action-ids-user-channel.md) | Approvals: action IDs approved through a user-only channel | accepted; amended by the decision log 2026-11-29 (delivery plans) and 2026-12-09 (approval by presence, writes run by the service) |
| [0007](0007-admission-gated-launch-points-local-accounting.md) | Admission: gated launch points, usage by local accounting | accepted |
| [0008](0008-distribution-container-image-native-fallback.md) | Distribution: a pinned container image, native binary as fallback | accepted; "fallback" superseded by 0012 |
| [0009](0009-control-tower-local-web-app.md) | Control tower: a live local web app | accepted; amended by the decision log 2026-12-09 (no approval by a click without presence; its smallest page comes in I2) |
| [0010](0010-knowledge-files-and-references-no-vector-store.md) | Knowledge: files plus a references index, no vector store | accepted |
| [0011](0011-deployment-one-container-curl-hook-shim.md) | Deployment: one container, reached by a curl hook shim | accepted; "one container" superseded by 0012 |
| [0012](0012-native-service-install-socket-transport.md) | Install: a native OS service under its own account, reached over a local socket; the container for development | accepted |
| [0013](0013-agent-runtimes-behind-adapters.md) | Agent runtimes: Claude Code, Codex and Junie behind adapters, each with a stated support level, approved per Project | accepted; designer's calls confirmed by the user 2026-12-16 (decision log) |

Format of each record: requirement, decision, alternatives, trade-offs, costs, security and
privacy, migration, reason, revisit conditions.

Revisions, all on 2026-11-28 and before approval: 0003, 0005 and 0008 when the user required tools
runnable on any platform and .NET 11 (UR-08); then 0004, 0005, 0007, 0008 and 0009, and the new 0011,
when the user chose a container-first deployment with nothing installed on the host (UR-09).
On 2026-11-29 ADR 0012 superseded parts of 0008 and 0011, which stay as they were written; the
change is in `docs/decision-log.md`. On 2026-12-16 ADR 0013 amended the decision of 0001 (one agent
runtime), which stays as it was written.

Two decision-log rows of 2026-12-09 amend records that also stay as they were written:

- **0006 and 0009**: the service executes a walled write after an approval by presence. A chat message or
  a tower click without presence releases no write; an action not approved in 24 h expires, not with its
  session. The smallest tower page comes in I2, the rest in I5.
- **0004**: the audit, the control state and the claims have been JSON files since I1. SQLite starts with
  I2's records; these files move to it in the first release after I2's (row of 2026-12-16).

## Reading them under spec 3.0

The records cite sections of spec 2.2. Accepted records are not edited; changes to what they decide
go to `docs/decision-log.md` (ADR 0006 is extended by delivery plans, 2026-11-29, and amended with 0004
and 0009 on 2026-12-09, above). Their references read as follows in spec 3.0 (`docs/spec-history/2026-11-29-v2.2-to-v3.0.md` maps every ID):

| Cited (2.2) | In 3.0 | Cited by |
|---|---|---|
| §1.1 (phases, increments before unattended work) | §7.1 (background mode preconditions), §14 (onboarding) | 0007 |
| §1.4 (bootstrap posture) | §14 (default posture) | README |
| §6.4.3 (approval validity) | §6.5.3 | 0006 |
| §10, §10.4, §10.6, §10.7 (knowledge, storage, staleness, epistemic status) | §8, §8.4, §8.6, §8.7 | 0004, 0010 |
| Rule I (simplest architecture) | §11 (preferences: no distributed infrastructure or specialised store without a need) | 0010 |
| §13, §13.9 (economics, attribution) | §9, §9.6 | 0007, 0009 |
| §15 (architecture, boundaries) | §11 | 0001, 0003, README |
| §16 (data model) | §12 | 0004 |
| §18.3 (per-Project configuration) | §15.2 | 0002 |
