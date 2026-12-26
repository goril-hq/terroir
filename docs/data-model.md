# Data model

Concrete schema for SQLite (ADR 0004), covering SPEC.md 3.0 §12 and, for Projects that enable it,
Annex A. Version 2, 2026-11-29 (version 1, 2026-11-28, followed 2.2): Client and delivery plans
added; the discovery tables marked as Annex A.
Conventions: every table has `id` (text, stable, prefixed), `created_at`, `updated_at` (UTC ISO
8601); external identifiers in `external_ref` (`system:id`, for example `ado:5432`); synthetic
records carry `synthetic = 1` (§1.2). Generated text is never the authoritative state (§12): state
is in typed columns written by `terroir`.

## system.db (identifiers and numbers only, shared by every Project)

| Table | Key columns | Notes |
|---|---|---|
| `client` | id, config_hash, granularity (plan, per-write), background_allowed | Client registry (§4.1); `config_hash` of `client.json`, identical across its Projects |
| `project` | id, client_id, root_path, data_path, enabled, packs, discovery | Project registry (FR-020); `discovery` true enables Annex A |
| `resource_account` | id, provider, account_ref, billing_model, resource_type, window, limit, limit_source, usage_source, freshness_at, shadow_price, reserve_pct, warn_pct | §9.2; `limit_source` = verified-provider, local-accounting, estimate, configured |
| `budget_period` | id, resource_account_id, starts_at, ends_at, capacity, state | state = Normal, Constrained, Reserve-only, Exhausted (§9.4) |
| `resource_reservation` | id, operation_id, project_id, resource_account_id, amount, essential, priority_class, status, released_at | atomic insert in `BEGIN IMMEDIATE` (ECON-08) |
| `usage_record` | id, operation_id, project_id, workflow_run_id, agent_run_id, session_id, model, input_tokens, output_tokens, cache_tokens, cost_estimate, quota_units, started_at, ended_at, source | ECON-10, §9.6; no prompt content |
| `cost_estimate` | id, operation_id, project_id, estimate, upper_bound, uncertainty | ECON-07, FR-025 |
| `control` | key, value, set_by, set_at | kill switch (global and per Project; per Client planned in I2), revoked integrations |

## project.db (one per Project)

| Group | Table | Key columns |
|---|---|---|
| Scope | `product`, `repository` | id, name, url, access (write, read-only), trunk |
| Knowledge | `knowledge_source` | id, path, type, hash, modified_at, authority_rank, expires_at |
| | `knowledge_item` | id, claim, epistemic_status (verified fact, inferred relationship, hypothesis), source_id, stale |
| | `evidence_reference` | id, target_type, target_id, path_or_url, locator, retrieved_at |
| Business (Annex A) | `business_objective`, `product_metric` | id, text, weight; id, name, source (empty on the first Project) |
| Discovery | `observation` (Annex A), `hypothesis`, `investigation` (core for defect cards, §7.9; Annex A for findings), `external_intelligence` (Annex A) | id, signal, significance; id, explanation, status, rejected_reason; id, finding, confidence, decision; id, url, publisher, published_at, retrieved_at, actionable |
| Work | `work_item` | id, external_ref, product_id, category, title, state, previous_state, priority_class, value_score, provisional, confidence, effort_estimate, risk, fields_complete, claimed_by_session, assigned_to |
| | `work_item_transition` | id, work_item_id, from_state, to_state, trigger, actor, at (insert-only) |
| | `task_dependency` | id, from_id, to_id, relation (blocks, relates-to, caused-by) |
| | `decision` | id, subject_type, subject_id, decision, rationale, material, by |
| | `dedup_decision` | id, candidate_ids, outcome, method |
| Execution | `workflow_run`, `agent_run` | id, work_item_id, kind, status, step; id, workflow_run_id, role, model, session_id, started_at, ended_at, outcome |
| | `code_change` | id, work_item_id, repository_id, branch, commits, pull_request_ref, scope_ok |
| | `verification_result` | id, work_item_id, criterion, tier, result, evidence_reference_id, independent (bool) |
| | `delivery_plan` | id (P-yyyymmdd-nnn), work_item_id, diff_hash, granularity, status (proposed, approved, executing, executed, expired, refused), expires_at |
| | `delivery_plan_item` | id, plan_id, row (R2, R3, R7, R8), kind (push, pull-request, board-state, check-in), payload_hash, payload_summary, presence_required, status (pending, executed, failed) |
| | `delivery` | id, work_item_id, plan_id, boundary_reached, at |
| | `deployment` | id, environment, at, by |
| | `outcome_measurement` (Annex A) | id, work_item_id, result (achieved, partial, not_achieved, inconclusive), association_label |
| Governance | `autonomy_policy` | id, version, matrix_json, loaded_from_hash, loaded_at |
| | `action` | id (A-yyyymmdd-nnn), work_item_id, row (R2 to R12), payload_hash, payload_summary, status (proposed, approved, refused, executed, expired) |
| | `approval` | id, action_id or plan_id or escalation_id, approver, channel (chat, tower, legacy-marker), presence (bool), at, used_at |
| | `escalation` | id, trigger, decision_required, options_json, recommendation, blocking, approvers, reminder_at, status |
| | `audit_event` | id, at, agent_role, session_id, event, input_refs, decision, tool_actions, permissions_used, policy_or_budget_ref (insert-only, SEC-14) |
| | `question_record` | id (A01 to K05), level (operator, client, project), status, revisit, mirrored_from (the `questionnaire-answers.md` of that level is the source of truth) |

## Relationships preserved (SEC-10)

`work_item -> code_change -> verification_result -> delivery_plan -> approval -> delivery`, each by
foreign key, with the card's `external_ref` on `work_item`; under Annex A, `observation ->
investigation -> work_item` before it and `delivery -> outcome_measurement` after it; `usage_record.agent_run_id` and `workflow_run_id` link
cost to the run that produced it.

## Retention

Per Project, from its D06. First Project: records derived from transcripts follow the 30-day
posture; audit, approvals and decisions are kept for the life of the Project unless the client asks
for deletion (then the Project folder is deleted).
