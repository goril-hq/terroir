# ADR 0004: SQLite, one system database plus one database per Project

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** §10.4 (structured data, indexing, relationships, evidence history), §16 (entities),
FR-011, SEC-07, SEC-14 (append-only audit), ECON-08 (atomic reservation), the README rule "runtime
data partitioned by Project", D06 of the first Project (data on this PC, deletable on request).

**Decision.**
- `system.db`: what is shared by every Project because it belongs to the user's account or PC:
  resource accounts, budget periods, reservations, usage records, the kill switch, the Project
  registry. It holds identifiers and numbers only, no project content.
- `projects/<project-id>/project.db`: everything about one Project: work items and their
  transitions, investigations, decisions, approvals, escalations, verification results, agent
  runs, knowledge sources and evidence references, audit events.
- Both under the data root, a folder on the host bind-mounted into the container as `/data`
  (ADR 0011; per OS, ADR 0008: `%LOCALAPPDATA%\apdlc\data` on Windows, `$XDG_DATA_HOME/apdlc/data`
  on Linux, `~/Library/Application Support/apdlc/data` on macOS), outside every repository and
  every `.agentic/` folder. Only the container writes it. WAL mode; reservations in `BEGIN IMMEDIATE` transactions. Audit tables are
  insert-only, enforced by triggers.

**Alternatives.**
1. Plain files (JSON per job, JSONL logs), as in the reference factory example.
2. PostgreSQL in Docker, from an infrastructure stack the user already runs.
3. One shared database with a project column.

**Trade-offs.**
- For: transactions and constraints without a server; one file per Project makes deleting a
  client's data on request one operation, and keeps clients physically apart; no Docker needed
  (Docker Desktop is installed but not running).
- Against: no concurrent writers across processes beyond SQLite's locking (enough for one user);
  backups need the files closed or the backup API.
- Alternative 1 cannot reserve atomically across concurrent sessions; 2 brings a service to run and
  a heavier failure mode (Rule I); 3 mixes clients in one file.

**Costs.** None.

**Security and privacy.** Per-Project files, local only, included in the user-run backup (I07 of
the first Project). Retention follows each Project's D06 (30 days for the first Project's
transcript-derived data).

**Migration.** Schema versions with forward migrations in `apdlc`; a move to a server database
later keeps the same schema.

**Reason.** Simplest storage that meets the atomicity and isolation rules.

**Revisit when.** Several users or machines share the system, or the knowledge index needs semantic
search that SQLite cannot serve (ADR 0010).
