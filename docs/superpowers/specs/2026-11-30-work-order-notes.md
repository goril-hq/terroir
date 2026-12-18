# Work order and priorities: notes for later

Date: 2026-11-30. Status: notes from a design conversation, not a design. Input for the I4 (a
card's flow) and I8 (Annex A.4) designs. The user's decision: wait for the spec path (option C
below).

## What the user wants

- Before work starts on a Project, the system reads its cards and proposes an order, with a reason
  for each.
- Later, on some Projects, it picks the next card and runs it without the user.

## How priorities behave (the user's answers)

- Where priority comes from depends on the Project, and it often changes during the
  implementation.
- Changes come mostly from the client, mostly through the board, sometimes said to the user
  directly; sometimes from a critical bug found during the work; rarely from a meeting.

## Settled

- An order per Project, not one queue across clients.
- One exception across Projects: a critical bug anywhere raises an alert above everything.

## Proposed and not objected to (confirm in the I4 and I8 designs)

- Re-rank at each decision point (before picking the next card, when a signal arrives), not once.
- The board is the main signal, read only: a priority field raised, a card moved up, a new card, a
  change of sprint. Which fields mean priority is set per Project. A change the client tells the
  user directly is passed on in one line.
- A critical bug found during the work becomes a proposed card with its evidence, marked urgent,
  and the user is told at once (SPEC Annex A.3, class P1).
- The card in flight is never dropped by the system: it stops at a safe point (work committed on
  its branch, nothing pushed) and asks the user whether to switch.
- Picking without the user comes later, per Project, once that Project's objectives are written
  (SPEC Annex A, Rule A).

## Approaches considered

| Approach | Trade-off | Decision |
|---|---|---|
| A. A `/next` skill in the session reads the board and orders the cards | soon, no service change; nothing watches between sessions, no alert across Projects, the order is the model's judgement | not chosen |
| B. The service ranks deterministically (proved by vectors), a watcher reads the boards and raises alerts, skills only ask | meets re-ranking on a signal and the alert across Projects; needs a board reader per pack, a watcher, a read-only board credential for the service | recommended, not chosen |
| C. The spec path: I4, then Annex A.4 in I8 | the most complete, the furthest away | **chosen by the user, 2026-11-30** |

## Open for those designs

- Annex A.4's value scores assume objectives fixed up front, while the user's priorities move
  during the work. The design says how a shift during a card re-enters the ranking, and whether
  value scores are worth their cost next to urgency classes and the board's own order.
- Re-ranking on a signal and the alert across Projects need something running outside sessions
  (a watcher); A.4 does not describe one. It needs a home in I4 or I8.
- Where an alert reaches the user before the control tower (I5) exists.

## Related notes from the same conversation

- **Skills rather than agents** (for the I4 design and `docs/agent-contracts.md`): one session
  does the work through skills; subagents only where a fresh context is the point (the independent
  verifiers, SPEC 7.7) or to read a lot and return a conclusion (investigator, memory curator).
  Proposed: the spec-writer becomes a skill in the session. Open: whether three verifier runs are
  worth their cost below some risk level.
- **A model as the guard's gate** (an external classifier API was raised): no. The session writes
  the text the guard reads; a probability is not a guarantee at about 600 calls a day; a model's
  answers cannot be replayed or mutation-tested; every call would leave the PC (SPEC POL-01, R13,
  client AI policies). A classifier could help later outside the guard, for fuzzy, low-stakes
  choices (a card's category, duplicates, a model tier), locally or through an approved provider;
  inside the guard, only to turn a pass into a question.
- **Not locked to one provider**: approved, `2026-11-30-runtime-edge-design.md` and its plan in
  `docs/superpowers/plans/`.
