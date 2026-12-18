# ADR 0010: Knowledge in files plus a references index, no vector store

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** §10 (FR-001, FR-002, FR-016, staleness §10.6, epistemic status §10.7), E04 of the
first Project (AI decides), E01 of the first Project (targeted reads only, no bulk ingestion), the
user's wish for local memory consolidation, isolated per client.

**Decision.**
- Knowledge stays where it is authored: Markdown memory notes, project cards, rules, status pages,
  decision files, evidence folders.
- The Project database keeps a **references index**: `KnowledgeSource` (path, type, hash, modified
  time, authority rank) and `KnowledgeItem` (a claim with its epistemic label and its
  `EvidenceReference`s), not the documents' content. Retrieval is targeted: search by name and
  keyword over the sources a task names, then read only what is needed.
- **Staleness**: a deterministic check compares hashes and times, flags the items derived from a
  changed source, and verifies that files, flags, branches and dates named in memory notes still
  hold.
- **Memory consolidation**: a skill run per Project (never across Projects), on request or proposed
  at `/release`: merge duplicates, fix stale facts, keep the index short, propose promotions
  (a correction seen twice becomes a rule, a rule broken twice becomes a rule module). Promotion to
  the user scope is limited to preferences about the user, with his approval. The SessionStart rule
  warns when a session opens in a subfolder of a Project root, the cause of today's fragmented
  memories.

**Alternatives.**
1. A vector store with embeddings (local or remote).
2. A third-party memory server (agentmemory and similar).
3. A knowledge graph store.

**Trade-offs.**
- For: no new service; compatible with the first Project's client policy (no bulk ingestion, no new
  MCP server); files stay readable and diffable; per-client isolation is physical.
- Against: no semantic recall; retrieval quality depends on good names and indexes.
- Alternative 2 captures every prompt and tool output and runs as an MCP server, which the first
  Project's client policy does not allow without consent; 1 and 3 need a requirement that keyword
  retrieval fails (§10.4).

**Costs.** None.

**Security and privacy.** Content never leaves its Project folder; the index holds paths, hashes and
short claims; retention follows each Project's D06.

**Migration.** Increment I6.

**Reason.** Rule I and §10.4: no specialised store without a requirement that simpler storage fails.

**Revisit when.** Measured retrieval misses justify semantic search on a Project whose policy allows
it; then a local embedding model, per Project, by a new ADR.
