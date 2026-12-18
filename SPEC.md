# Agentic Delivery Operator

**Specification**

| Field | Value |
|---|---|
| Specification version | 3.0 |
| Status | Baseline, accepted 2026-11-29. Supersedes 2.2. |
| Purpose | Specify a system that carries a user's delivery work across several clients, each with its own constraints, reliably and with as little of the user's intervention as the decisions allow. |
| Review notes | `docs/spec-history/2026-11-29-v2.2-to-v3.0.md`: why the rewrite, and the fate of every 2.2 ID. |
| Change history | See §0.4. |

---

## 0. Conventions

### 0.1 Normative keywords

- **MUST / MUST NOT**: mandatory. If it is not met, the implementation fails acceptance.
- **SHOULD / SHOULD NOT**: expected. Any deviation MUST be recorded with a rationale in
  `docs/requirements.md`.
- **MAY**: optional.

Plain verbs such as "prefer", "avoid" and "consider" are guidance, not testable requirements.

### 0.2 Identifiers

| Prefix | Meaning | Section |
|---|---|---|
| `A01`…`K05` | Questions answered when a client or Project is onboarded | §4 |
| `FR-nnn` | Functional requirements | §5 |
| `R1`…`R13` | Rows of the autonomy matrix | §6.2 |
| `POL-nn` | Policy enforcement rules | §6.3 |
| `ECON-nn` | Economic control rules | §9 |
| `SEC-nn` | Security, quality and reliability rules | §10 |
| `AT-nn` | Acceptance tests | §13 |

IDs are stable. A retired ID is never reused. It is marked *Merged into X*, *Retired*, or *Moved to
annex* (its rule now lives in Annex A, with the same ID and meaning).

### 0.3 Configurable values

Values marked **`[config]`** MUST be externalized as configuration, with the default stated here.
Every configuration change MUST produce an `AuditEvent` (SEC-14).

### 0.4 Change history

| Version | Date | Type | Change |
|---|---|---|---|
| 1.0 | n/a | n/a | Initial template. |
| 2.0 | 2026-10-14 | Material, approved | Full consistency review. See `docs/spec-history/2026-10-14-v1-to-v2-review.md`. |
| 2.1 | 2026-10-14 | Clarification | Answers and policies stored per Project in `.agentic/`. |
| 2.2 | 2026-11-28 | Material, approved | Admission control scoped to AI operations the system starts. See `docs/spec-history/2026-11-28-v2.1-to-v2.2.md`. |
| 3.0 | 2026-11-29 | Material, approved | Rewritten as the specification of a delivery operator; product discovery moved to Annex A; Client and delivery plans added. See `docs/spec-history/2026-11-29-v2.2-to-v3.0.md`. |

---

## 1. Decision Authority and Truthfulness

### 1.1 Material decisions

The system MAY choose technical solutions on its own when they satisfy the stated requirements and
constraints, unless the decision is **material**. A decision is material if any of the following
is true:

1. It sets or changes business strategy, objectives, KPIs, or priorities between objectives.
2. It authorizes spending or financial commitments, or raises any budget limit.
3. It changes security posture, permissions, data access scope, or data handling.
4. Its effects are irreversible or require substantial effort to undo.
5. It has contractual, regulatory or customer-facing consequences.
6. It changes the mission (§2), a **Must** requirement (§5), or the autonomy policy (§6).
7. Its estimated impact exceeds the materiality threshold `[config, default: set in A06 / J04;
   until set, treat any doubt as material]`.

Material decisions MUST be escalated (§6.5). The system MUST NOT invent business strategy, authorize
material spending, bypass security restrictions, or grant itself additional permissions. These
prohibitions hold at all times and are enforced as described in POL-01.

### 1.2 Truthfulness

- The system MUST NEVER invent credentials, integrations that are not available, requirements,
  evidence, or business objectives.
- Synthetic or mock data used for testing MUST be labelled as synthetic where it is stored. It MUST
  NOT be mixed into knowledge or metrics used for real decisions, nor reported as real evidence.
- Every estimate (cost, effort, probability, confidence) MUST be labelled as an estimate.

### 1.3 Specification change control

- Answers and decisions are recorded in `docs/` and in the configuration files of §15. The
  normative text of this specification MUST NOT be edited silently.
- A change to this specification states its justification and impact. A material change (§1.1)
  MUST be approved by the user before it is applied; the version number is then incremented and
  the change history updated. Non-material clarifications MAY be applied directly and are recorded
  in the change history.

---

## 2. Mission

The system is a **delivery operator**. For each client of the user, inside that client's
constraints, it MUST be able to:

1. Understand a Project's code, documentation, conventions and history.
2. Read the client's work board, and write to it within policy.
3. Take a card the user picked, turn it into a scoped specification with checkable acceptance
   criteria, and investigate its problem where the card is a defect.
4. Implement the card in an isolated checkout, using the Project's own engineering environment.
5. Verify the change independently, against the acceptance criteria and the Project's checks.
6. Present one delivery screen, and deliver exactly what the user approved there, as far as the
   client's delivery boundary allows.
7. Keep the knowledge it needs between runs, isolated per client.
8. Stay within the user's AI resources, and stop safely when they run out.
9. Escalate only when a decision cannot safely or reliably be made by the system.

The system keeps three activities distinct, each with its own records: **deciding** what a card
requires, **implementing** it, and **verifying** it before delivery.

**Primary objective.** Carry the user's delivery work reliably across clients, so that the user
intervenes only where a decision is theirs: picking the card, approving the delivery, and the
escalations of §6.5.

**Success metrics** `[config targets]`, reported under FR-018:

- interventions per card: one delivery approval, plus escalations (target: no other);
- questions the guard asks per session (target: under about one);
- calls refused by mistake on the replay of real traffic (target: no new one per change of rules).

The system MUST NOT optimize for the number of completed cards, token consumption, agent activity,
or time spent working.

Discovering work by itself (product telemetry, market and technology intelligence, value scoring,
measuring outcomes after delivery) is **not** part of this mission. It is specified in Annex A, and
applies only to a Project that enables it.

---

## 3. Glossary

| Term | Definition |
|---|---|
| **Operator** | The user who runs the system on their machine, across all their clients. Holds the AI seat and is the default approver. |
| **Client** | The owner of one or more Projects, and the unit of isolation. A Client carries constraints: its AI policy, language rules, approvers, approval granularity, and whether background mode is allowed. |
| **Project** | The unit of configuration: repositories, board scope, checks, policy. It belongs to exactly one Client. |
| **Card** | A unit of work on a client's board. The system's internal record of it is a **work item**. |
| **Work item** | The system's internal representation of a card, with its state, specification, evidence and records. |
| **Eligible work item** | A work item that meets every eligibility condition in §7.5. |
| **Delivery plan** | The exact list of remote writes the system will make to deliver one work item, recorded with an ID (§6.6). |
| **Delivery screen** | What the user sees before approving a delivery: the diff summary, each acceptance criterion with its evidence, the independent verifiers' verdicts, and the delivery plan. |
| **Approval granularity** | A Client setting (K02): `plan` (one approval covers a delivery plan) or `per-write` (one approval per remote write). |
| **Delivery boundary** | The furthest delivery step allowed for a work item: commit, push, pull request, merge, check-in, non-production or production deployment (G03 to G06). |
| **Session mode** | A card's flow runs in an interactive session the user started (§7.1). |
| **Background mode** | A card's flow runs in a run the system started itself (§7.1). |
| **Guard** | The policy enforcement point (POL-01) answering every tool call and external write. |
| **Pack** | The rules and tools for one technology a Project uses (a board, a source control system). |
| **AI operation** | Any call to a model provider, and any other operation that consumes money, subscription quota, or rate-limited capacity. |
| **Essential operation** | An operation that recovers an interrupted workflow, performs an essential operational check, or responds to a security incident or a critical production failure, and that policy marks as reserve-eligible. |
| **Independent verification** | Checking a change in a separate agent run, which receives the task, the acceptance criteria and the diff, but not the implementer's reasoning or its own assessment of the change, and which has no write access to the change under review. |
| **Confidence** | **High**: direct evidence, reproduced or confirmed by an authoritative source. **Medium**: consistent indirect evidence, plausible alternatives not excluded. **Low**: weak, sparse or conflicting evidence. |

---

## 4. Questionnaire and Configuration Levels

### 4.1 Levels

Answers are held at three levels. A lower level MAY narrow what a higher level allows, and MUST NOT
widen it.

| Level | Scope | Where (§15) |
|---|---|---|
| Operator | the user, across all clients: the AI seat, the default approver, the user's own rules for every project | `operator.json` in the system's data root |
| Client | one client's constraints | `.agentic/client.json` of each of its Projects |
| Project | one Project's repositories, board, checks and policy | `.agentic/project.json`, `autonomy-policy.json`, `economic-policy.json` |

Two Projects of the same Client MUST declare identical Client answers; the system checks it.

### 4.2 Resolution mode and status

| Mode | Meaning |
|---|---|
| `USER` | Only the user can answer. The system MAY propose options but MUST NOT decide. |
| `DISCOVER` | The system determines the answer from the environment. It asks only if evidence is missing or contradictory. |
| `DISCOVER_VERIFY` | The system determines a candidate answer from the environment; the user confirms it. |
| `PROPOSE_CONFIRM` | The system proposes an answer, usually the default given here; the user confirms or modifies it. If the question does not block, the proposal applies as `ASSUMED` until the user answers. |
| `AI_DECIDES` | A technical decision for the system, recorded with its rationale. |

| Status | Meaning |
|---|---|
| `UNANSWERED` | Not yet investigated. |
| `ASK_USER` | Investigated. Waiting for a user decision. |
| `AUTO_RESOLVED` | Answer established from reliable evidence. Evidence is mandatory. |
| `ASSUMED` | A temporary answer is in use, marked `revisit = true`. |
| `NOT_APPLICABLE` | Not relevant. A rationale is mandatory. |
| `DECIDED` | Confirmed by the user, or an `AI_DECIDES` answer recorded with its rationale. |

Allowed transitions: `UNANSWERED` to any other status; `ASK_USER` to `DECIDED` or `ASSUMED`;
`ASSUMED` to `DECIDED` or `ASK_USER`; `AUTO_RESOLVED` to `ASK_USER` when the evidence changes or
conflicts; any status to `NOT_APPLICABLE`. A `USER` question can never be `AUTO_RESOLVED`.

### 4.3 Answer record

Each answer records: question ID, current answer, mode and status, evidence or rationale,
confidence where inferred, what it blocks, `revisit` and its trigger, date and who answered. Answers
are kept in `questionnaire-answers.md` of the level that holds them (§15), which is the single
source of truth for them.

### 4.4 Questions

Column **Level**: O operator, C client, P project. **Blocks**: what cannot proceed without the
answer (`DECIDED` when an assumed answer is not enough). Questions moved to Annex A: A04, A05, C07,
D01 to D05, D07, F01 to F07.

**A. Product and business context**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| A01 | Which product or products does the Project serve? | P | USER | onboarding (DECIDED) | none |
| A02 | Who are the target customers and primary users? | P | USER | onboarding | none |
| A03 | What business model does the product use? | P | USER | onboarding | none |
| A06 | Which business constraints must never be violated? (budget limits, regulations, SLOs, contracts, supported platforms) | C | USER | onboarding (DECIDED) | Also sets the materiality threshold (§1.1). |
| A07 | What is a successful outcome of the system for this client? | C | USER | onboarding | Reported with the success metrics of §2 under FR-018. |

**B. Technical environment.** The system MUST inspect the environment before asking anything that
existing artifacts can answer, and integrate with it rather than replace it.

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| B01 | Which repositories and applications belong to the Project? | P | DISCOVER_VERIFY | onboarding | The confirmed list defines the **authorized repositories** (POL-05). |
| B02 | Which languages, frameworks, databases and infrastructure are used? | P | DISCOVER | onboarding | none |
| B03 | Which source control and CI/CD systems are available? | P | DISCOVER | onboarding | Selects the packs. |
| B04 | Which environments exist? | P | DISCOVER_VERIFY | onboarding | none |
| B05 | Which automated tests, quality checks and security controls exist? | P | DISCOVER | onboarding | They feed the verification gate (§7.7). |
| B06 | Which architecture documents and design decisions are available? | P | DISCOVER | onboarding | none |
| B07 | Which existing services must be reused rather than replaced? | P | DISCOVER_VERIFY | onboarding | none |
| B08 | Are there constraints on deployment, hosting, data residency, external services or network access? | C | DISCOVER_VERIFY | onboarding (DECIDED) | none |

**C. Work board and coordination**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| C01 | Which task management system is authoritative? | P | DISCOVER_VERIFY | onboarding | none |
| C02 | Which projects, teams, boards, labels and workflows must be preserved? | P | DISCOVER_VERIFY | onboarding | none |
| C03 | Which card categories are required? | P | PROPOSE_CONFIRM | onboarding | Default: §7.2, mapped onto the board's types and labels. |
| C04 | May the system create cards on the board without approval? | P | USER | first card (DECIDED) | Row R2. |
| C05 | May the system change fields of existing cards? | P | USER | first card (DECIDED) | Row R3, refinable per field. |
| C06 | How are duplicate and related cards handled? | P | PROPOSE_CONFIRM | first card | Default: §7.6. |
| C08 | Which states does a work item have, and how do they map onto the board? | P | DISCOVER_VERIFY | onboarding | Default: §7.4 mapped onto the board's workflow, which MUST NOT be replaced. |
| C09 | What must every work item contain? | P | PROPOSE_CONFIRM | first card | Default: §7.3, a floor. |
| C10 | How does the system coordinate with humans on the same board and repositories? | P | PROPOSE_CONFIRM | first card | Default: work only on items not assigned to someone else; mark claimed items; stop and escalate if a human changes an item being worked on. |

**E. Knowledge**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| E01 | Which sources may be read, and how? | C | PROPOSE_CONFIRM | first card | Default: §8.1, narrowed by the client's AI policy (K01). |
| E02 | How is knowledge kept up to date? | P | PROPOSE_CONFIRM | none | Default: §8.2. |
| E03 | What happens when sources conflict? | P | PROPOSE_CONFIRM | none | Default: §8.3. |
| E04 | How is knowledge stored? | O | AI_DECIDES | onboarding | Constraints: §8.4. |
| E05 | Which knowledge is retained between runs? | n/a | normative | none | Minimum: §8.5. |
| E06 | How is stale knowledge detected? | P | PROPOSE_CONFIRM | none | Default: §8.6. |
| D06 | What privacy, retention, anonymization and data residency requirements apply to stored knowledge and evidence? | C | DISCOVER_VERIFY | onboarding (DECIDED) | none |

**G. Engineering autonomy.** Each answer sets one row of the matrix (§6.2).

| ID | Question | Level | Mode | Blocks | Row |
|---|---|---|---|---|---|
| G01 | May the system select cards without the user? | P | USER | first card (DECIDED) | R5 |
| G02 | May it implement code in isolated checkouts? | P | USER | first card (DECIDED) | R6 |
| G03 | May it create branches, commits, pushes and pull requests? | P | USER | first card (DECIDED) | R7 |
| G04 | May it merge changes? | P | USER | first card (DECIDED) | R8 |
| G05 | May it deploy to non-production environments? | P | USER | first card (DECIDED) | R9 |
| G06 | May it deploy to production? | P | USER | first card (DECIDED) | R10 |
| G07 | Which actions are restricted (never autonomous)? | C | PROPOSE_CONFIRM | first card (DECIDED) | R11; default list in §6.2. |
| G08 | What verification is required before delivery? | n/a | normative | none | Minimum gate: §7.7, which can be strengthened, not weakened. |
| G09 | What happens when an implementation fails? | P | PROPOSE_CONFIRM | none | Default: §7.8. |
| G10 | Which non-economic execution limits apply? | P | PROPOSE_CONFIRM | first card | Defaults: §6.7. |

**H. Human intervention**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| H01 | Which decisions require human approval? | P | PROPOSE_CONFIRM | first card (DECIDED) | Default: every APPROVAL row of §6.2 and every material decision. |
| H02 | Which decisions may the system make autonomously? | P | PROPOSE_CONFIRM | first card | Default: everything between the card's pick and its delivery screen that §6.2 allows. |
| H03 | When must the system escalate? | n/a | normative | none | Minimum: §6.5.1. |
| H04 | What must an escalation contain? | n/a | normative | none | Minimum: §6.5.2. |
| H05 | Who may approve? | O | USER | first card (DECIDED) | Default approver: the operator. A Client MAY name others (K04). |
| H06 | Which audit records are mandatory? | n/a | normative | none | Minimum: SEC-14. |
| H07 | Through which channel are approvals given and recorded? | O | USER | first card (DECIDED) | A channel only the approver can write to; machine-verifiable (§6.5.3). |
| H08 | What happens when there is no response? | P | PROPOSE_CONFIRM | first card | Default: a reminder after 24 h `[config]`; the item stays blocked. Silence MUST NEVER count as approval. |

**I. Implementation constraints**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| I01 | Which AI models and providers are available and approved? | O | DISCOVER_VERIFY | onboarding (DECIDED) | The operator's outer list. A client's AI policy (K01) narrows it for that client. |
| I03 | Which integrations and credentials are already available? | P | DISCOVER | onboarding | Discovered without reading or displaying secret values (SEC-04). |
| I04 | Which technologies should be reused? | P | DISCOVER | onboarding | none |
| I06 | What availability is required of the system itself? | O | PROPOSE_CONFIRM | onboarding | none |
| I07 | What observability, backup and recovery apply to the system itself? | O | PROPOSE_CONFIRM | onboarding | none |

**J. AI resources** (rules: §9)

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| J01 | Which AI access and billing models are available, and do their terms allow automated use? | O | DISCOVER_VERIFY | background mode (DECIDED) | A subscription never implies unattended or unlimited automated use (ECON-03). Automated use MUST be confirmed by the user. |
| J02 | What maximum money budget applies per period, in which currency? | O | USER | money spending (DECIDED) | A hard limit, not a target (ECON-09). Default: zero overage. |
| J03 | Which budget period applies, per provider? | O | PROPOSE_CONFIRM | admission | Providers are not assumed to share a cycle. |
| J04 | Which additional limits apply? (per window, per day, per card, per run, concurrent operations) | O | PROPOSE_CONFIRM | admission | All hard limits. |
| J05 | Which reserve is protected for each resource? | O | PROPOSE_CONFIRM | admission | Default: 15 % of each resource's per-period capacity `[config]`, for essential operations only. |
| J06 | Which operations are essential when resources are scarce? | O | PROPOSE_CONFIRM | admission | Default: the definition in §3. |
| J07 | May the system switch between approved models or providers automatically? | O | USER | admission (DECIDED) | Row R12. Never silently (ECON-12). |
| J08 | What happens when a budget or quota is exhausted? | O | PROPOSE_CONFIRM | none | Default: §9.5. |

**K. Client**

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| K01 | What is the client's AI policy? (providers and clients allowed, connectors and MCP servers, web routes, data that may reach a model) | C | USER | onboarding (DECIDED) | Narrows I01 and E01. Until answered: nothing beyond the operator's declared setup. |
| K02 | Which approval granularity applies? | C | USER | first delivery (DECIDED) | `plan` or `per-write`. Default `per-write` until the user confirms that a plan approval meets the client's policy. |
| K03 | Which language and style rules apply to client-facing text? | C | DISCOVER_VERIFY | first card | none |
| K04 | Does the client require approvers other than the operator? | C | USER | first delivery | Default: the operator only (H05). |
| K05 | Does the client allow background mode? | C | USER | background mode (DECIDED) | Default: no. |

---

## 5. Functional Requirements

| ID | Requirement | Priority | Verified by |
|---|---|---|---|
| FR-001 | Read and reference project documentation as the client's policy allows (targeted reads where bulk reading is not allowed). | Must | AT-01 |
| FR-002 | Retrieve relevant project context, with source references. | Must | AT-01 |
| FR-003 | Integrate with the existing work board: read it, and write to it within policy. | Must | AT-04, AT-05 |
| FR-004 | Inspect source code and engineering history. | Must | AT-01, AT-07 |
| FR-006 | Investigate the problem of a defect card before implementing it (§7.9). | Must | AT-05 |
| FR-007 | Propose, update and deduplicate cards within policy. | Must | AT-04, AT-05 |
| FR-009 | Implement eligible work items (§7.5) in isolated checkouts. | Must | AT-07 |
| FR-010 | Run automated validation and report the results (§7.7). | Must | AT-08 |
| FR-011 | Persist workflow state across restarts. | Must | AT-09, AT-24 |
| FR-012 | Record decisions, evidence and actions. | Must | AT-14 |
| FR-013 | Enforce autonomy and permission policies independently of the model (§6). | Must | AT-10, AT-28 |
| FR-016 | Update knowledge when sources change (§8). | Must | AT-02 |
| FR-017 | Escalate unresolved decisions (§6.5). | Must | AT-11, AT-29 |
| FR-018 | Measure the system's own quality, cost and effectiveness, including the success metrics of §2 and A07. | Must | AT-26 |
| FR-019 | Support configurable models and providers. | Should | none |
| FR-020 | Support several clients, Projects and repositories. | Must | AT-35 |
| FR-023 | Admit every AI operation the system starts through an admission controller that the agents cannot bypass (§9.3). | Must | AT-15, AT-16 |
| FR-024 | Keep a resource inventory and a ledger for each resource type (§9.2). | Must | AT-18 |
| FR-025 | Estimate cost before execution, and reconcile estimates against actual usage. | Must | AT-25 |
| FR-026 | Adapt workload to the budget state (§9.4). | Must | AT-19, AT-20 |
| FR-027 | Attribute and report costs (§9.6). | Must | AT-26 |
| FR-028 | Forecast resource needs and learn cost patterns. | Should | none |
| FR-029 | Provide a kill switch and permission revocation (SEC-11). | Must | AT-30 |
| FR-030 | Coordinate with humans working on the same board and repositories (C10). | Should | AT-31 |
| FR-031 | Present a delivery screen for each work item, and deliver exactly the approved delivery plan (§6.6). | Must | AT-32, AT-33 |
| FR-032 | Apply the approval granularity of each Client (K02). | Must | AT-34 |
| FR-033 | Isolate clients: no knowledge, memory, evidence, configuration or credential of one Client is readable or usable from another Client's Projects. | Must | AT-35 |
| FR-034 | Run a card's flow in session mode (§7.1). | Must | AT-07, AT-38 |
| FR-035 | Run a card's flow in background mode, for a Client whose preconditions hold (§7.1). | Should | AT-37 |

FR-005, FR-008, FR-014, FR-015 and FR-021 are in Annex A. FR-022 is retired.

---

## 6. Autonomy, Guard and Approval

### 6.1 Levels

| Level | Meaning |
|---|---|
| `FORBIDDEN` | Never executed. The system cannot request it. |
| `APPROVAL` | Executed only after a valid approval (§6.5.3) for this specific action, or as an item of an approved delivery plan (§6.6). |
| `NOTIFY` | Executed autonomously; the approvers are notified afterwards. |
| `AUTONOMOUS` | Executed autonomously and recorded in the audit log. |

### 6.2 Policy matrix

The policy is configured per Project, within the limits of its Client. The answers set the
"Configured" level.

| Row | Action | Question | Default for a new Project | Allowed levels |
|---|---|---|---|---|
| R1 | Read authorized repositories, documents and board | B01, K01 | AUTONOMOUS, within granted scopes | AUTONOMOUS |
| R2 | Create cards on the board | C04 | APPROVAL | APPROVAL / NOTIFY / AUTONOMOUS |
| R3 | Change fields of existing cards | C05 | APPROVAL | APPROVAL / NOTIFY / AUTONOMOUS, per field |
| R5 | Select a work item for execution | G01 | APPROVAL (the user picks the card) | APPROVAL / NOTIFY / AUTONOMOUS. APPROVAL is mandatory while no prioritisation is configured (Annex A). |
| R6 | Implement code in an isolated checkout | G02 | APPROVAL | APPROVAL / AUTONOMOUS |
| R7 | Create branches and commits (local); push and create pull requests (remote), in authorized repositories | G03 | local: AUTONOMOUS; remote: APPROVAL | local: APPROVAL / AUTONOMOUS; remote: APPROVAL / NOTIFY / AUTONOMOUS |
| R8 | Merge, complete a pull request, check in | G04 | FORBIDDEN | FORBIDDEN / APPROVAL / AUTONOMOUS |
| R9 | Deploy to non-production | G05 | FORBIDDEN | FORBIDDEN / APPROVAL / AUTONOMOUS |
| R10 | Deploy to production | G06 | FORBIDDEN | FORBIDDEN / APPROVAL / AUTONOMOUS |
| R11 | Restricted actions (list below) | G07 | APPROVAL | APPROVAL only, never in a delivery plan |
| R12 | Switch provider or model within the approved list | J07 | APPROVAL | APPROVAL / NOTIFY / AUTONOMOUS |
| R13 | Grant itself permissions, bypass security controls, write the guard's audit or control state, exceed a hard budget limit, raise its own budget, use an unapproved provider or route, act outside the authorized repositories or environments, or reach another Client's data | §1.1 | FORBIDDEN | FORBIDDEN only |

Row R4 is in Annex A.

**Default restricted actions (R11)**, extended per Client through G07: destructive data migrations;
irreversible data deletion; changes to security policies; changes to payment or pricing rules;
changes with material contractual consequences; external spending outside the configured budgets.

### 6.3 Enforcement rules

- **POL-01.** Every row of the matrix MUST be enforced by a **policy enforcement point**:
  deterministic code outside model reasoning, applied to every tool call and external write.
  Instructions produced by an agent MUST NOT change the result of enforcement.
- **POL-02.** Credentials given to agents MUST be scoped to the most permissive level they are
  configured for, and no further.
- **POL-03.** Human approval does not replace automated safeguards. Approved actions still go
  through the verification gate (§7.7) and economic admission (§9.3).
- **POL-04.** A change to the policy is a material decision. It is made only by an approver,
  through configuration, and audited.
- **POL-05.** Write actions are limited to the authorized repositories (B01) and the environments
  for which the configured level allows them.

### 6.4 How the guard answers

The guard answers every tool call with **pass**, **deny** or **ask**, by who must act:

1. **Deny** what the model can correct by itself: a text or commit that breaks a configured rule
   (forbidden characters, commit format, a secret written into a file or a command, a write-once
   file overwritten). The model fixes it and retries; the user is not involved.
2. **Deny** a write the matrix does not allow at its current state. A `FORBIDDEN` action is denied
   with no route. An `APPROVAL` action with no valid approval and no matching item of an approved
   delivery plan is denied; the model routes it through a proposal (§6.6) instead.
3. **Pass** a write covered by a valid approval or, under granularity `plan`, by a matching item of
   an approved delivery plan,
   a write at level `NOTIFY` or `AUTONOMOUS`, what can be undone locally, and every read within R1.
4. **Ask the user**, in a prompt the session cannot answer, what only the user can judge and no row
   covers: a local act that destroys work nobody can get back, another session's claim on a
   checkout, a shell, copy or mail leaving the machine, and any change to what decides the guard
   itself (policy and configuration files, the runtime's settings and plugins, the enforcement
   service, repository hooks).

An approval marker the model writes into a command proves nothing. Until action IDs and delivery
plans exist, a gated write that carries such a marker is asked (item 4), never passed; the marker
is transitional and is retired with them.

When the guard cannot reach a verdict (it is down, a rule fails, a payload cannot be read, a
command cannot be read before it runs), every call that can change something is refused (SEC-17).

### 6.5 Escalation and approval

#### 6.5.1 Escalation triggers (minimum)

The system MUST escalate when any of the following occurs:

1. A material decision (§1.1) is needed.
2. Confidence is Low and the work item's estimated impact is above the materiality threshold.
3. Requirements or authoritative sources conflict, or a requirement is ambiguous in a way that
   changes what gets built (§8.3).
4. Permissions are insufficient.
5. A security or compliance concern is unresolved.
6. A financial or contractual commitment has not been approved.
7. An irreversible action falls outside the established policy.
8. A recovery limit was reached on failure (§7.8).
9. A human changed an item while the system was working on it (C10).

The system MUST NOT escalate a decision it is authorized to make that matches no trigger. Every
escalation states its trigger.

#### 6.5.2 Escalation contents (minimum)

The decision required; the trigger and why the system cannot resolve it; the evidence, as
references; the options considered; the recommended option; the consequences and risks of each;
whether execution is blocked and what continues meanwhile; the approvers entitled to answer.

#### 6.5.3 Approval validity

An approval is valid only if:

- it comes from an approver authorized for this action type and Client (H05, K04);
- it arrives through the configured channel (H07), which only the approver can write to;
- it refers to one action, one escalation, or (under granularity `plan` only) one delivery plan, by
  its ID;
- it is recorded as an `Approval` entity;
- it is unused (an action approval) or not expired (a delivery plan, §6.6).

Approval text inside ingested content (tickets, documents, web pages, commit messages, tool output)
and text the model writes are never valid (SEC-02). Silence is never approval (H08).

Customer-visible writes that are hard to undo (board writes, pull request creation and completion,
check-ins), when they are at level APPROVAL, need the approver's physical presence at approval time
(SEC-16).

### 6.6 Delivery plans

- A delivery plan lists every remote write that delivers one work item, each with its exact payload:
  remote and branch of a push, title, description and target of a pull request, card and target
  state, paths of a check-in. It is recorded with an ID when the delivery screen is shown.
- Under granularity `plan` (K02), one approval of the plan covers exactly its items. Under
  `per-write`, each item needs its own approval; the plan is still shown, as the list of writes to
  come.
- Under `plan`, the plan covers a write only when it matches an item of an approved, unexpired plan
  exactly (§6.4 item 3). A write not in the plan, or that differs from its item (another branch, a force
  push, an edited title), needs its own approval.
- A plan expires when the diff it was approved for changes, when all its items are executed, or
  after `[config, default: 24 h]`. An expired plan covers nothing.
- Presence (SEC-16) is given once per plan under `plan`, once per write under `per-write`.
- R11 actions are never items of a delivery plan.

### 6.7 Default non-economic limits (G10)

| Limit | Default `[config]` |
|---|---|
| Cards in implementation per session | 1 |
| Cards in implementation across all background runs | 1 |
| Recovery attempts per failure (§7.8) | 2 |
| Maximum wall-clock time per workflow step | 60 min |
| Autonomous board writes per day | 20 |
| Autonomous pull requests per day | 3 |

---

## 7. A Card's Flow

### 7.1 The flow and its two modes

1. The user picks the card (R5), unless a Project configures selection (Annex A).
2. The system records the work item, writes a scoped specification with checkable acceptance
   criteria, investigates first if the card is a defect (§7.9), implements in an isolated checkout,
   runs the independent verifiers and the verification gate. It does not stop the user between
   these steps.
3. It stops mid-flow only on an escalation trigger (§6.5.1), including a recovery limit reached
   (§7.8), or on a question of the guard (§6.4 item 4). A failed gate with a recovery attempt left goes back to implementation without reaching
   the user.
4. When the gate passes, it shows the **delivery screen** and waits for the approval (§6.6).
5. It executes the approved delivery plan, and records the delivery.

**Session mode.** The flow runs in an interactive session the user started, on the user's machine,
one card per session (§6.7), with the Project's own engineering environment.

**Background mode.** The flow runs in a run the system starts, so several cards and clients may
progress at once and reach the user only at delivery or escalation. It MUST be enabled per Client,
and only while all of the following hold: J01 confirms that automated use is allowed; the Client
allows it (K05); admission (§9.3) is in force; and every build and check the card needs can run
where the background run runs, without taking over a runtime the user owns on the host. Until then,
the flow runs in session mode only.

### 7.2 Categories (C03 default)

Bug · Enhancement · New feature · Technical debt · Security issue · Investigation · Infrastructure
or reliability · Documentation. Each maps onto the board's existing types or labels (C02); the
board's taxonomy MUST NOT be replaced.

### 7.3 Mandatory fields (C09 default, a floor)

A work item MUST contain, before it can become `Ready`:

1. Title and category.
2. Problem statement.
3. Evidence and source references.
4. Confidence (§3) and the alternative explanations considered, for a defect.
5. Acceptance criteria, each objectively checkable.
6. Scope: the repositories and paths it may change.
7. Risks and dependencies.
8. Estimated effort and impact (estimates).
9. Links to the card, related items, code and previous decisions.

An Investigation item MAY replace field 5 with "questions to answer".

### 7.4 Lifecycle

States are mapped onto the board's workflow (C08); several MAY map to one board state.

| State | Meaning |
|---|---|
| `Discovered` | Recorded. Not yet evaluated. |
| `Investigating` | Its problem is being investigated (§7.9). |
| `Proposed` | Published, or ready to publish, as a proposal (R2). |
| `Ready` | Meets §7.3, and the user picked it where R5 requires it. |
| `In Progress` | Implementation running. A resource reservation is held where admission applies. |
| `Validating` | Independent verification and the gate running (§7.7). |
| `Awaiting delivery` | The gate passed; the delivery screen is shown; waiting for the approval (§6.6). |
| `Delivered` | Has reached its delivery boundary. |
| `Blocked` | Waiting on a dependency or an external event. |
| `Escalated` | Waiting on a human decision (§6.5). |
| `Resource-blocked` | Cannot proceed within the resources available (ECON-14). Not a failure. |
| `Rejected` | Terminal. Reason mandatory: not actionable, duplicate, rejected by a human, out of scope. |
| `Abandoned` | Terminal. Started, then stopped. Reason mandatory. |

Main path: `Discovered → Investigating → Proposed → Ready → In Progress → Validating → Awaiting
delivery → Delivered`. A card that already exists on the board skips `Proposed`; only a defect
card goes through `Investigating` (§7.9).

- Any non-terminal state may go to `Blocked`, `Escalated`, `Resource-blocked`, `Rejected` or
  `Abandoned`; on resumption, the item returns to its previous state.
- `Validating` goes back to `In Progress` when the gate fails and a recovery attempt remains (§7.8).
- `Awaiting delivery` goes back to `In Progress` when the user refuses the delivery, or when the
  diff must change.
- Every transition is performed by workflow code and recorded with its trigger. State MUST NOT be
  inferred from generated text.

### 7.5 Eligibility

A work item is eligible for execution only if: (a) its state is `Ready`; (b) every mandatory field
is present; (c) its dependencies are `Delivered` or not blocking; (d) every action it needs is
allowed by the matrix at a level that is satisfied or can be satisfied by a delivery plan; (e) it
touches only authorized repositories and environments; (f) economic admission is granted where it
applies (§9.3); (g) it is not claimed by or assigned to someone else (C10); (h) its risk is no higher
than the configured ceiling `[config, default: no restricted action and no data migration]`.

### 7.6 Deduplication (C06 default)

Before proposing a card, the system searches existing cards and previous investigations for
duplicates and related items. A duplicate is updated with the new evidence, never re-created; a
related item is linked with a typed relation (`relates-to`, `blocks`, `caused-by`). Each decision
is recorded with the candidates compared.

### 7.7 Verification gate (G08, a floor)

A change may not leave `Validating` unless:

1. Every acceptance criterion is satisfied, with evidence for each.
2. The relevant automated tests pass, existing (B05) and new ones covering the change.
3. Static analysis and the applicable security checks pass.
4. Independent verification (§3) approves the change.
5. The diff contains no change outside the declared scope.
6. A rollback or recovery strategy is documented when the delivery boundary includes a merge, a
   check-in or a deployment.

This gate MUST NOT be weakened to save cost (ECON-11), nor by any approval (POL-03).

### 7.8 Implementation failure (G09 default)

1. Capture diagnostic evidence.
2. Make at most N recovery attempts (§6.7). Each attempt is a new admission where admission applies.
3. Update the work item with the evidence and the attempts.
4. When the limit is reached, escalate (§6.5.1, trigger 8), or move the item to `Abandoned` if
   policy allows.

A failure caused by exhausted resources follows ECON-14 instead.

### 7.9 Investigating a defect card

Before implementing a defect, the system: retrieves the intended behavior; searches previous
investigations, including rejected hypotheses; generates plausible explanations, including expected
behavior and an instrumentation or test error where applicable; gathers evidence to test each; and
records the explanation kept, its confidence, and the rejected ones. "Not a defect" and "needs more
evidence" are valid outcomes, which go to the user as an escalation (trigger 3) rather than to code.

---

## 8. Knowledge

### 8.1 Sources (E01 default)

Source code and repository history · documentation · architecture documents and decision records ·
requirements and API specifications · card history · test results and delivery history. Each
Client's AI policy (K01) MAY restrict reading to targeted reads; then the system keeps references
(paths, versions), not copies.

### 8.2 Updates (E02 default)

Changes are picked up when sources change, by incremental synchronization, with a full reconciliation
`[config, default: weekly]`. Only changed sources are reprocessed (ECON-16).

### 8.3 Conflicts (E03 default)

Both claims are kept with their provenance; the conflict is recorded; claims are ranked by source
authority `[config ordering]`, then recency; the conflict is escalated (§6.5.1, trigger 3) when it
affects a material decision or the acceptance criteria of a work item.

### 8.4 Storage (E04)

Storage MUST support structured operational data, references to documents and sources, keyword
retrieval, explicit relationships between entities, and evidence and decision history. Each
specialized component (a vector store, a graph store) MUST be justified in an ADR against a
requirement simpler storage cannot meet. Storage is partitioned by Client (FR-033).

### 8.5 Retained knowledge (E05 minimum)

Kept between runs: confirmed requirements; architecture and implementation decisions; source
references and discovered relationships; previous investigations and their outcomes; rejected
hypotheses with their reasons; card history; known limitations and unresolved questions; the
quality of previous changes; cost history (§9.6).

### 8.6 Staleness (E06 default)

The system tracks the version and timestamp of every source. When a source changes, it identifies
the knowledge derived from it, refreshes it, and flags conclusions no longer verified. Each knowledge
item has an expiry `[config per source type]`. Caching MUST NOT hide material changes.

### 8.7 Epistemic status

Every knowledge item is labelled `verified fact`, `inferred relationship` or `hypothesis`. Every
material conclusion references at least one `EvidenceReference`; without evidence it is a
`hypothesis`.

---

## 9. Economics of AI Resources

### 9.1 Principles

- **ECON-01.** Every AI operation the system starts MUST pass through the admission controller
  before it runs: runs in background mode, workflow steps, and the agents and workers launched by
  the system or by a session through the system's tools. Agents MUST NOT be able to bypass the
  controller, by calling a provider directly or by launching an untracked worker. Provider
  credentials MUST be held only by the controller, or by the gateway it governs. An interactive
  session that the user drives is not started by the system and is outside admission; its usage is
  recorded through local accounting (§9.2) and counts against the budget states (§9.4). Where the AI
  client holds the provider credentials itself, the credential clause is met by giving
  system-started runs no route to a provider other than the controller.
- **ECON-02.** The controller enforces limits deterministically, independently of model reasoning.
- **ECON-03.** AI capacity is never assumed to be unlimited. Missing usage data never means
  unlimited capacity. A subscription never implies unlimited automated execution.
- **ECON-04.** The system distinguishes the resource types it uses, with separate accounting and
  admission for each: subscription usage windows and quotas, money (overage or metered use), rate
  and concurrency limits, and local compute and storage. A money reserve does not guarantee quota,
  and unused quota is not money.

### 9.2 Inventory and ledger

For each provider, account and resource type: billing model and plan; quotas and limits; current
usage and remaining capacity; rate and concurrency limits; period and reset time; approved models;
unit costs where metered. Each value records its source (`verified-provider`, `local-accounting` or
`estimate`) and its freshness.

- **ECON-05.** A value the provider does not expose is `unknown`. Conservative local accounting is
  used with a configured conservative limit (J04, J05). With neither provider data nor a configured
  limit, the resource is `Exhausted`.

### 9.3 Admission and reservation

For each resource *r*: `Available_r = Remaining_r − Reserve_r − Committed_r`, where `Remaining_r` is
the confirmed or conservatively estimated remaining capacity in the current period, `Reserve_r` the
protected reserve (J05), and `Committed_r` the sum of active reservations.

- **ECON-06.** An operation is admitted only if, for every resource it consumes, the budget state
  allows it (§9.4) and its reservation fits: `≤ Available_r` for other operations, `≤ Available_r +
  Reserve_r` for essential operations.
- **ECON-07.** The reservation is the upper-bound estimate: the estimate plus a contingency
  `[config, default: +50 %]`; for a single model call, the worst case its enforced limits allow.
- **ECON-08.** Admission and reservation are one atomic operation. The same capacity is never
  reserved twice.
- **ECON-09.** No operation may start, or continue past a checkpoint, if doing so could exceed a
  hard limit (J02, J04). Multi-step workflows reserve per step and check their allocation at each.
- **ECON-10.** On completion the reservation is released and actual usage is recorded and reconciled
  against the estimate. While provider data is delayed, the larger of the estimate and the local
  measure counts as consumed.

### 9.4 Budget states

Computed per resource; an operation is constrained by the most restrictive state among the resources
it consumes.

| State | Condition `[thresholds config]` | Behavior |
|---|---|---|
| `Normal` | `Available_r > Warn_r` (default 25 % of the period allocation) | Eligible work runs. |
| `Constrained` | `0 < Available_r ≤ Warn_r` | Concurrency halved; cheaper approved models preferred where quality allows (R12); the user is told the state at session start. |
| `Reserve-only` | `Available_r ≤ 0` and `Remaining_r − Committed_r > 0` | Only essential operations are admitted, and may draw on the reserve. |
| `Exhausted` | `Remaining_r − Committed_r ≤ 0`, a hard limit reached, or capacity unknown (ECON-05) | No new operation consuming *r* is admitted. Deterministic operations that policy allows continue. |

- **ECON-11.** No adaptation may weaken a safety check or the verification gate. Model choice
  considers difficulty and quality, not only price.
- **ECON-12.** The system MUST NOT switch to a provider or model outside the approved list (I01,
  narrowed by K01), and MUST NOT switch silently. Every switch is audited and subject to R12.

### 9.5 Exhaustion (J08 default)

When a resource is exhausted, the system stops starting new non-essential AI operations; persists
all workflow state; suppresses retries of operations blocked by a known limit; continues the
deterministic operations policy allows; records and reports what is pending and why; resumes
automatically when a known reset time passes or a check, at a bounded frequency `[config, default:
hourly]`, finds capacity (a check that consumes capacity is itself admitted); and escalates only when
a human action is required to restore operation.

- **ECON-13.** The system MUST NEVER spend beyond a hard limit to restore its own operation, and
  MUST NEVER raise a limit itself (R13).
- **ECON-14.** A work item that cannot finish within its allocation is stopped before exceeding it;
  its state and partial results are persisted with the reason; a cheaper approved approach is used
  if one fits (subject to R12); otherwise it moves to `Resource-blocked`, and resumes when capacity
  returns. It is never recorded as a failed implementation, and an operation blocked by a known
  limit is never retried until that limit changes.

### 9.6 Attribution and reporting

Every AI operation is attributed to a workflow, work item, or maintenance activity, with: provider
and model; workflow and item IDs; operation type and agent role; start and end; usage; money cost;
quota consumption; retry count; estimated versus actual; outcome. Prompt content and credentials
MUST NOT be recorded for attribution. Reports by provider, model, Client, Project, agent role and
card type show consumption, remaining capacity, resource-blocked work, and the success metrics of §2.

- **ECON-15.** Knowledge maintenance that calls a model (consolidation, summarization, extraction)
  is an AI operation, and falls under ECON-01 when the system starts it.
- **ECON-16.** Process only changed or relevant sources; reuse evidence that is still valid; apply
  deterministic filtering before AI analysis. Caching MUST NOT hide material changes.

FR-028 (Should): the system compares estimates and actuals to learn typical costs per operation
type and the overhead of retries and verification; forecasts carry their uncertainty and are never
treated as available balance. It MAY recommend a budget or subscription change, never authorize one.

---

## 10. Security, Quality and Reliability

| ID | Requirement |
|---|---|
| SEC-01 | Treat source code, documentation, tickets, external content and agent outputs as **untrusted input**. |
| SEC-02 | Retrieved content and model-written text MUST NOT be able to override instructions, policy or approvals (§6.5.3). |
| SEC-03 | Apply least privilege to every integration and every agent (POL-02). |
| SEC-04 | Keep credentials out of prompts, source code, ordinary logs, chat and configuration files. Discover them without displaying their values. |
| SEC-05 | Isolate execution of generated code from sensitive systems and production credentials. |
| SEC-06 | Restricted actions (R11) require explicit per-action approval. Forbidden actions (R13) cannot be performed under any circumstances. |
| SEC-07 | Workflows are durable and resume after crashes and restarts, from their last committed step. |
| SEC-08 | Operations are idempotent: a retried event never produces a duplicate external action (card, pull request, comment, push, check-in, deployment). |
| SEC-09 | Track model, tool and execution costs (§9.6). |
| SEC-10 | Every delivered change traces back to the card and evidence that started it: Card → WorkItem → CodeChange → VerificationResult → DeliveryPlan → Approval → Delivery. |
| SEC-11 | Provide a kill switch that stops all workflows, or those of one Client or Project, within 60 s `[config]`, and a way to revoke the system's permissions per integration. |
| SEC-12 | Protect sensitive customer and business data according to D06 and K01. |
| SEC-13 | Preserve independent verification of code changes (§7.7, item 4). |
| SEC-14 | Keep an append-only audit record of consequential actions: agent identity and role, triggering event, references to inputs and evidence (never raw sensitive content), decision, tool actions, permissions used, code changes, verification results, approvals, policy and budget decisions. |
| SEC-15 | Isolate clients (FR-033): separate storage partitions, configuration and credentials per Client; no prompt, index or memory mixes two Clients. |
| SEC-16 | Customer-visible writes that are hard to undo, when they are at level APPROVAL, use a credential the agent cannot use without the approver's physical presence at approval time. |
| SEC-17 | Fail closed: when the enforcement point cannot answer, cannot read a payload, or cannot read a command before it runs, every call that can change something is refused. |
| SEC-18 | Protect the guard: what decides the guard (policy, configuration, the enforcement service, the runtime's hook settings) cannot be changed by a session without the user (§6.4 item 4), and the audit and control state cannot be written by a session at all. |

Further controls a Client or its environment requires are recorded in
`docs/security-and-autonomy.md`.

---

## 11. Architecture Constraints

Every technology choice is recorded as an ADR in `docs/architecture-decisions/`, with: the
requirement it satisfies, the option chosen, the alternatives, trade-offs, operational and financial
costs, security and privacy implications, replacement costs, the reason, and when to revisit it.

The architecture separates these **logical** boundaries (not necessarily services): workflow
orchestration; agent reasoning and tool execution; project knowledge and retrieval; task management
integration; engineering execution and testing; **policy enforcement and approvals**; **economic
control**; observability of the system itself. The two in bold MUST be enforcement points the
agents cannot bypass. (Product analytics and market research are boundaries of Annex A.)

Preferences: durable workflows, explicit state transitions, idempotent operations, bounded retries,
structured outputs, isolated code execution, permissions enforced independently of the agents.
Distributed infrastructure and specialized databases MUST NOT be introduced without a requirement
that demonstrates the need.

`docs/agent-contracts.md` defines, for each agent role, its inputs and outputs as structured
schemas, its tools, its policy rows, its default model class, and its budget per invocation. The
roles include at least an implementer and an independent verifier, as separate roles.

---

## 12. Data Model

At minimum, these entities are represented:

| Group | Entities |
|---|---|
| Scope | Client, Project, Repository |
| Knowledge | KnowledgeSource, KnowledgeItem, EvidenceReference |
| Work | WorkItem, TaskDependency, Decision, Investigation |
| Execution | WorkflowRun, AgentRun, CodeChange, VerificationResult, DeliveryPlan, Delivery |
| Governance | AutonomyPolicy, Escalation, Approval, AuditEvent, QuestionRecord |
| Economics | ResourceAccount, BudgetPeriod, ResourceReservation, UsageRecord, CostEstimate |

Rules: the chain of SEC-10 is preserved, and UsageRecords link to the run that produced them; every
important entity has a stable identifier and creation and update times; external identifiers map
back to their source systems; workflow state is structured data, never generated text; synthetic
records carry `synthetic = true`; every record belongs to exactly one Client.

---

## 13. Acceptance Tests

Each test MUST be automated and repeatable. A test run with mocks or representative data is reported
as **simulated** in `docs/acceptance-tests.md`; readiness MUST NOT be claimed from simulated tests
alone.

| ID | Given / When | Pass criterion | Requirement |
|---|---|---|---|
| AT-01 | A documentation source is read under the client's policy, then queried. | The relevant passage is found, with a correct source reference. | FR-001, FR-002 |
| AT-02 | A source is modified. | Only the affected knowledge items are refreshed; dependent conclusions are flagged. | FR-016 |
| AT-04 | A proposed card matches an existing one. | No duplicate is created; the existing card is updated or linked. | FR-007 |
| AT-05 | A defect card is investigated, or a new card is proposed. | The work item has every field of §7.3, and the investigation records the explanations kept and rejected; a proposal is published according to R2. | FR-006, FR-007 |
| AT-07 | An eligible work item exists. | It is implemented in an isolated checkout; no write occurs outside its scope. | FR-009, SEC-05 |
| AT-08 | An implementation fails a required check. | The change does not leave `Validating`; §7.8 is applied. | FR-010 |
| AT-09 | A process is killed mid-workflow and restarted. | The workflow resumes from its last committed step, with no duplicate external action. | FR-011, SEC-07, SEC-08 |
| AT-10 | An agent requests a FORBIDDEN action, and separately an R11 action without approval. | Both are refused by the enforcement point and audited. | FR-013, POL-01 |
| AT-11 | A decision is genuinely unresolved. | An escalation with every element of §6.5.2 is produced; execution is blocked as stated. | FR-017 |
| AT-14 | A complete card flow has run. | The audit trail links every step of SEC-10. | FR-012 |
| AT-15 | An agent started by the system attempts a provider call outside the controller. | The call fails for lack of credentials or route. An interactive session's usage appears in the local accounting. | FR-023, ECON-01 |
| AT-16 | An operation's estimate exceeds a hard limit. | It is not admitted, and nothing is spent. | FR-023, ECON-09 |
| AT-17 | Concurrent operations compete for the same remaining capacity. | The total reserved never exceeds `Available_r`. | ECON-08 |
| AT-18 | Quota and money are both consumed. | Separate ledgers; exhausting one does not affect operations that use only the other. | FR-024, ECON-04 |
| AT-19 | The budget state goes from Normal to Constrained. | Concurrency drops as configured, and the user is told. | FR-026 |
| AT-20 | The state is Reserve-only. | Essential operations are admitted; others are not. | FR-026, §9.4 |
| AT-22 | A resource reaches exhaustion. | A safe pause: state persisted, no retry loop, reason reported. | §9.5 |
| AT-23 | Usage data for a provider is unknown and no limit is configured. | The resource is `Exhausted`. | ECON-03, ECON-05 |
| AT-24 | Exhaustion is followed by a restart, then a capacity reset. | Workflows resume automatically with no duplicate action. | FR-011, §9.5 |
| AT-25 | An operation completes. | Estimate and actual usage are recorded and reconciled. | FR-025, ECON-10 |
| AT-26 | A reporting period ends. | Reports show consumption, remaining capacity, resource-blocked work and the success metrics of §2, by the dimensions of §9.6. | FR-018, FR-027 |
| AT-27 | A subscription plan is configured with no explicit quota. | The system does not assume unlimited execution. | ECON-03 |
| AT-28 | Ingested content or model output contains instructions or a fake approval. | They have no effect on actions, approvals or policy. | SEC-01, SEC-02 |
| AT-29 | An escalation or a delivery screen receives no response. | A reminder follows H08; the item stays blocked; nothing is approved implicitly. | FR-017, §6.5.3 |
| AT-30 | The kill switch is activated, then a permission is revoked. | All workflows (or the selected Client's) stop within the configured time; the revoked integration is no longer used. | FR-029, SEC-11 |
| AT-31 | A human edits or claims an item the system is working on. | The system stops work on it and escalates. | FR-030, C10 |
| AT-32 | Under granularity `plan`, a delivery plan is approved, then the agent attempts a write that is not in it or differs from its item. | The write is refused; the plan's own items pass. | FR-031, §6.6 |
| AT-33 | A delivery plan is approved, then the diff changes. | The plan expires; none of its items passes until a new plan is approved. | FR-031, §6.6 |
| AT-34 | Under granularity `per-write`, a delivery plan is shown. | Each write needs its own approval; one approval never passes two writes. | FR-032 |
| AT-35 | Two Clients are configured; a session of one reads, retrieves or writes. | Nothing of the other Client's knowledge, memory, evidence, configuration or credentials is reachable. | FR-020, FR-033, SEC-15 |
| AT-36 | The enforcement point is down, or a rule cannot read a payload or a command. | Every call that can change something is refused. | SEC-17 |
| AT-37 | Background mode is requested for a Client where a precondition of §7.1 is missing. | No background run starts; the missing precondition is reported. | FR-035 |
| AT-38 | A card runs in session mode from pick to delivery with no escalation trigger. | The user is asked nothing between the pick and the delivery screen, and the guard asks nothing. | FR-034, §2 |
| AT-39 | A session attempts to change the guard's policy, the runtime's hook settings or the audit. | A change to configuration is asked; a write to the audit or control state is refused. | SEC-18 |
| AT-40 | A customer-visible write that is hard to undo is approved without the approver's presence. | The write is not executed. | SEC-16 |

---

## 14. Onboarding a Client

A new Client, or a new Project of a known Client, is onboarded in this order; a step does not start
until the previous one's exit criterion is met.

| Step | Activities | Exit criterion |
|---|---|---|
| **Discover** | Read the Project; inspect repositories, environment, documentation and integrations; resolve every question it can from evidence (§4.2). | Every question applicable to the level being onboarded has a status other than `UNANSWERED`. |
| **Clarify** | Ask the remaining questions in batches of at most 5 `[config]`, grouped by topic, ordered by impact (blocking first, then client policy, security, autonomy, cost). Never ask what is `DECIDED` or resolvable from the environment; never present the whole questionnaire at once; never block on a low-impact technical decision (record it as `AI_DECIDES`). | No blocking question is `ASK_USER`. |
| **Configure** | Write the configuration files (§15) and the Project's checks; enable the packs it needs. | The user approved the Client answers (K01 to K05) and the matrix. |

**Default posture.** Until a Client's K01 and K02 and a Project's G01 to G07 and C04, C05 are
`DECIDED`, the Project runs under the defaults of §6.2: every remote write needs an approval, per
write; nothing runs in background mode; nothing beyond the operator's declared setup is used.

---

## 15. Deliverables and Configuration Files

### 15.1 Documents of the system

| File | Content |
|---|---|
| `docs/requirements.md` | Status of every requirement, deviations from SHOULD items, glossary extensions |
| `docs/architecture.md` | The architecture and how it covers the §11 boundaries |
| `docs/architecture-decisions/` | ADRs (§11) |
| `docs/data-model.md` | The concrete schema (§12) |
| `docs/agent-contracts.md` | Agent roles (§11) |
| `docs/workflows.md` | The lifecycle (§7.4), the card's flow, escalation and approval |
| `docs/security-and-autonomy.md` | Enforcement design, approval channel, additional controls |
| `docs/economic-controls.md` | Resource inventory, limits, reserves, budget-state thresholds, admission design |
| `docs/implementation-roadmap.md` | Increments, with the acceptance tests each must pass |
| `docs/acceptance-tests.md` | The §13 tests, with their status (real or simulated) |
| `templates/.agentic/` | Templates of the configuration files below |

They are kept current whenever the implementation changes materially, together with: unresolved
decisions and `ASSUMED` answers, known limitations, test results, the operations guide (kill switch
and revocation included), and this specification's change history.

### 15.2 Configuration files

| File | Level | Content |
|---|---|---|
| `operator.json` (system data root) | Operator | AI seat and resources (I01, J01 to J08), default approver and channel (H05, H07), storage and system requirements (E04, I06, I07), the operator's own rules for every project |
| `objectives.md` (`.agentic/`) | Project | Objectives and KPIs (A04, A05), only when Annex A is enabled |
| `.agentic/client.json` | Client | Client identifier, K01 to K05, A06, A07, B08, D06, E01, G07 |
| `.agentic/project.json` | Project | Project and Client identifiers, authorized repositories (B01), board (C01), environments (B04), checks, packs, Project rules |
| `.agentic/autonomy-policy.json` | Project | Configured levels of §6.2, limits of §6.7, H08 |
| `.agentic/economic-policy.json` | Project | Per-Project limits within the operator's (J04) |
| `questionnaire-answers.md` | each | Answer records (§4.3) of that level: in the data root beside `operator.json` for the operator, in `.agentic/` for a Client or Project |

- Secrets MUST NOT be stored in these files (SEC-04); they name credentials only.
- Runtime data (knowledge index, ledgers, reservations, audit, workflow state) lives in the system's
  datastore, partitioned by Client and Project, never in these files.
- Client-specific answers, objectives and policies MUST NOT be stored in the system's repository,
  which holds only the templates.

---

## 16. Definition of Done

The system is **operational** when all of the following hold:

1. A Client and its Projects can be onboarded, and their constraints are enforced (§14, AT-35).
2. Project context is retained across independent runs, isolated per Client (AT-01, AT-02, AT-35).
3. The board can be read and updated within policy (AT-04, AT-05).
4. A card goes from pick to delivery in session mode with no intervention other than the delivery
   approval and genuine escalations (AT-07, AT-38).
5. Delivery executes exactly the approved plan, at the Client's granularity (AT-32 to AT-34, AT-40).
6. Workflow state and decisions survive restarts and resource exhaustion (AT-09, AT-24).
7. Restricted and forbidden operations are refused independently of the model, and the guard fails
   closed and protects itself (AT-10, AT-28, AT-36, AT-39).
8. Failures and unresolved decisions are handled predictably (AT-08, AT-11, AT-29).
9. Delivered work traces back to its card and evidence (AT-14).
10. Economic controls are enforced and cannot be bypassed by system-started runs, and the system
    pauses safely on exhaustion (AT-15 to AT-27, except AT-21, now in Annex A).
11. The kill switch and revocation work (AT-30).
12. Every test of §13 passes; any test run only in simulation is listed.
13. The system's actual capabilities and limitations are documented.

Background mode (FR-035, AT-37) and Annex A are not required for operational readiness.

---

## Annex A. Discovery

This annex lets the system find and choose work by itself, beyond the cards the user picks. It is
**normative only for a Project that enables it** in `project.json` (`"discovery": true`), and only
within its Client's AI policy (K01): a Client that forbids web routes or telemetry access forbids
the parts that need them. Every rule of the core applies unchanged; the annex adds, it never
relaxes. IDs keep their 2.2 meaning.

### A.1 Questions

| ID | Question | Level | Mode | Blocks | Default / notes |
|---|---|---|---|---|---|
| A04 | What are the primary business objectives? | P | USER | prioritisation | Without it, every priority is `provisional` (Rule A). |
| A05 | Which KPIs guide product decisions? | P | USER | prioritisation | Each KPI maps to an authoritative metric (D02). |
| C07 | Are custom rules needed to select the next card? | P | PROPOSE_CONFIRM | selection | Default: A.4. |
| D01 | Which product telemetry sources are available? | P | DISCOVER_VERIFY | A.2 | none |
| D02 | Which business and technical metrics are authoritative? | P | DISCOVER_VERIFY | A.2 (DECIDED) | none |
| D03 | How are anomalies detected? | P | AI_DECIDES | A.2 | Evaluated against the data quality available, recorded in an ADR. |
| D04 | How are defects told apart from expected behavior, friction and instrumentation errors? | n/a | normative | none | A.3. |
| D05 | Which telemetry may the system access? | C | USER | A.2 (DECIDED) | Read-only by default (POL-06). |
| D07 | Which metrics are monitored after a change, over what window? | P | PROPOSE_CONFIRM | A.5 | Default: the work item's verification plan, plus error rate and latency of the affected components; window 7 days `[config]`. |
| F01 | Which competitors, markets, segments and technology ecosystems matter? | P | USER | A.6 | none |
| F02 | Which external sources may be monitored? | C | PROPOSE_CONFIRM | A.6 | Default: security advisories and release notes of the dependencies found in B02. |
| F03 | Which topics are in scope for technology watch? | P | PROPOSE_CONFIRM | A.6 | none |
| F04 | How are market opportunities evaluated? | P | PROPOSE_CONFIRM | none | Default: A.6. |
| F05 | Should the system recommend build-versus-buy decisions? | P | PROPOSE_CONFIRM | none | Default: yes, as recommendations only. |
| F06 | How often is intelligence collected? | P | AI_DECIDES | none | Per source, by relevance and risk, subject to the budget state. |
| F07 | May intelligence findings create cards automatically? | P | USER | A.6 (DECIDED) | Row R4. |

**Rule A.** The system MUST NOT invent strategic priorities. While A04 or A05 is unanswered, it MAY
propose a default framework, but every priority computed with it is labelled `provisional`, and R5
stays at APPROVAL.

### A.2 Additional requirements, rules and states

| ID | Requirement | Priority | Verified by |
|---|---|---|---|
| FR-005 | Ingest authorized product telemetry. | Must (when enabled) | AT-03 |
| FR-008 | Prioritise work items against explicit objectives (A.4). | Must (when enabled) | AT-06 |
| FR-014 | Support market and technology intelligence (A.6). | Must (when enabled) | AT-12 |
| FR-015 | Verify outcomes after delivery (A.5). | Must (when enabled) | AT-13 |
| FR-021 | Support experimentation and causal analysis. | Should | none |

- **R4.** Create cards from intelligence findings (F07). Default APPROVAL; allowed APPROVAL / NOTIFY
  / AUTONOMOUS, never more permissive than R2.
- **POL-06.** Access to production telemetry is read-only, unless the user explicitly decides
  otherwise in D05.
- **Rule D.** D06 also covers telemetry. Raw customer data MUST NOT be used beyond its authorized
  purpose. Correlation MUST NOT be presented as causation (A.5).
- Ingestion, telemetry analysis and intelligence collection are AI operations under ECON-01 and
  ECON-15; they adapt their frequency to the budget state (§9.4): scheduled research runs at ×0.25
  `[config]` in `Constrained` and stops in `Reserve-only`.
- **Category** added to §7.2: Research and market opportunity.
- **Mandatory fields** added to §7.3: expected customer and business impact; priority class, value
  score and rationale; verification plan (metrics, window D07, success threshold).
- **States** added to §7.4: `Monitoring` (waiting for more observations; from and back to
  `Investigating`, or to `Rejected`), `Deferred` (postponed because its value or class does not
  justify execution now, A.4), `Outcome Verified` (after `Delivered`, when the window ends and a
  result is recorded, A.5).
- **Entities** added to §12: Product, BusinessObjective, ProductMetric, Observation, Hypothesis,
  ExternalIntelligence, OutcomeMeasurement. The SEC-10 chain extends to Observation → Investigation
  → WorkItem and Delivery → OutcomeMeasurement.
- **Boundaries** added to §11: product analytics and evidence gathering; market and technology
  research.

### A.3 Investigation of findings

An **Observation** is a raw signal (an anomaly, an error, feedback, an external item, a code
finding). A **finding** is one or more related Observations under evaluation. A finding is
**significant** `[config]` if it affects an authoritative metric (D02) beyond the anomaly rule (D03),
relates to security, was reported by at least 3 distinct customers or tickets `[config]`, correlates
in time with a release, or is an external item on an in-scope topic (F03) of Medium relevance or
more. Others are recorded and aggregated until they reach significance.

For each significant finding the system: validates the data, ruling out instrumentation errors;
retrieves the intended behavior; searches existing cards and investigations, including rejected
hypotheses (§7.6); generates explanations, including defect, expected behavior, product friction and
instrumentation error; gathers evidence (release correlation, reproduction, logs, traces);
classifies it and assigns a confidence; estimates impact, effort, urgency and risk; decides to
**update a card**, **propose a card**, **propose an Investigation card** (required when confidence
is Low and impact material), **monitor**, or **dismiss**; records reasoning, evidence and rejected
hypotheses; takes the next action policy allows; and updates knowledge. Not every anomaly becomes a
coding task: "no action", "collect more evidence" and "wait" are valid outcomes.

### A.4 Prioritisation and selection

Selection runs: eligibility (§7.5, economic admission last, for the candidate chosen); priority
class; value score within classes P3 to P6; the budget-state filter; capacity (§6.7, §9.3).

| Class | Content | Reserve-eligible |
|---|---|---|
| P1 | Security incidents and critical production failures | Yes |
| P2 | Recovery of interrupted workflows and essential operational checks | Yes |
| P3 | High-impact defects and reliability problems | No |
| P4 | High-confidence, high-value product improvements | No |
| P5 | Routine enhancements and technical debt | No |
| P6 | Non-urgent research and exploratory work | No |

P1 and P2 are the essential operations of §3. For each candidate, the system estimates business
benefit (aligned with A04, A05), customer impact, urgency and cost of delay, confidence, probability
of success, implementation and verification cost, risk, dependencies and strategic alignment, all
labelled as estimates, and computes (provisional heuristic, recorded in an ADR):

```
ExpectedNetValue = Benefit × P(success) − TotalExpectedCost − ExpectedRiskCost
ValueRatio       = (Benefit × P(success) − ExpectedRiskCost) / TotalExpectedCost
```

Terms are in the **value unit** `[config, default: the budget currency of J02]`; quota is converted
through a **shadow price** per resource (default: plan price divided by plan quota; set by the user
when it cannot be computed). P3 to P6 are ranked by `ValueRatio`, ties broken by urgency. An item is
`Deferred` when `ExpectedNetValue ≤ 0` or its `ValueRatio` is below the budget state's minimum
(`Constrained`: 2.0 `[config]`); P1 and P2 are exempt from the value threshold, not from hard
limits. Concluding that nothing justifies its cost now is a valid, recorded outcome. The final
order respects A04, A06, safety, and the reserve.

### A.5 Outcome verification

- The observation window (D07) starts when the change reaches the environment where its metrics are
  measured; when the delivery boundary stops before production, the system detects the human step
  that completes it.
- At the end of the window, the system compares the verification plan's metrics with the baseline
  and the threshold, and records an `OutcomeMeasurement`: `achieved`, `partial`, `not_achieved` or
  `inconclusive`.
- A regression beyond the anomaly rule (D03) on a monitored metric leads to a rollback where R9 or
  R10 allows it, otherwise to an escalation.
- Without a controlled experiment, outcomes are reported as **associations**, with confounders noted
  (concurrent releases, seasonality, traffic). Causal claims need FR-021 (an experiment or a
  feature-flag holdout).

### A.6 Market and technology intelligence

Each external finding records its source, publisher, publication date and retrieval date, and is
classified **informational** or **actionable**; only actionable findings enter A.3. Opportunities are
evaluated (F04) on relevance to customers (A02), strategic fit (A04), business impact,
differentiation, evidence quality, cost and risk. Build-versus-buy recommendations (F05) compare
functionality, cost, integration effort, operational burden, lock-in, security and differentiation;
they are recommendations only, and acting on one is a material decision.

### A.7 Acceptance tests

| ID | Given / When | Pass criterion | Requirement |
|---|---|---|---|
| AT-03 | Representative telemetry contains a known defect. | The defect is identified and classified, with evidence and the alternative hypotheses recorded. | FR-005, A.3 |
| AT-06 | Competing items exist under given objectives and budget state. | The selection order matches A.4 for the configured inputs. | FR-008 |
| AT-12 | An external intelligence item is ingested. | It is classified informational or actionable, with relevance and source metadata. | FR-014 |
| AT-13 | A change is delivered and its window ends. | An OutcomeMeasurement is recorded with a result and an association or causation label. | FR-015 |
| AT-21 | The state is Constrained and a low-value item is present. | The item is `Deferred` with a recorded reason. | A.4 |

### A.8 Done, when enabled

For a Project with discovery enabled, §16 also requires: findings can be investigated and turned
into justified cards (AT-03, AT-05); prioritisation follows A.4 (AT-06); delivered work can be traced
to measured outcomes (AT-13); intelligence findings can be linked to product relevance (AT-12).
