---
name: rule-slice
description: The method for adding or changing a policy rule or pack in terroir (core rules, azure-devops, tfvc, github, a future gitlab or POSIX-shell slice, I2 approvals) - vectors first, the rule, mutations, counts recorded in the progress log. Use whenever a change touches src/Terroir.Core/Rules, the shell analysis, the dispatcher, or tests/vectors.
---

# A rule slice

A rule is only as good as the vectors that prove it. Every slice follows these steps, in order.

## 1. Read before writing

- `tests/vectors/README.md`: the vector format (`apdlc-vectors/1`), the layers (core or
  `pack:<name>`), and how a vector is classified (by what it touches, fixture scripts included).
- The rule and its neighbours in `src/Terroir.Core/Rules/` (a pack is a `RemoteWritePack` registered
  in `RemoteWritePolicy`), and the shell helpers in `src/Terroir.Core/Shell/`. Reuse them; do not
  redesign.
- The relevant ADR (0005 for the dispatcher, 0006 for approvals, 0002 for packs) and the roadmap
  row of the increment.

## 2. Vectors first

Write the vector file (or the new cases) before the rule: refusals **and** passes. Cover the plain
cases, then the tricky ones the existing files show: `&&`, `||`, `;`, pipes, loops, `xargs`,
`$(...)`, an environment prefix, quoted program names, a program called by path, the same text
inside a quoted argument, PowerShell and Bash forms. Use only generic names (owner `someone`, repo
`example`). Run the tests: the new vectors must fail before the rule exists.

## 3. The rule

- **Fail closed**: a command, verb, method or tool name that cannot be read before it runs (held
  in a variable, built at run time) is refused.
- Keep reads passing: a false block costs the user more than a missed read.
- A reason in every refusal says what was seen and what to do (ask the user first).

## 4. Prove it

1. **Affected tests while you work.** Ask the script which tests cover what you changed, then run
   them:
   ```
   filter=$(bash .github/scripts/affected-tests.sh origin/main 2>/dev/null)
   if [ "$filter" = full ]; then dotnet test --configuration Release; else dotnet test --configuration Release --filter "$filter"; fi
   ```
   `.github/scripts/affected-tests.sh <base>` reads the files changed since `<base>` (the branch's
   commits, the uncommitted changes and the new files) and prints one line: a `--filter`
   expression, or `full`. The vectors always run (`GuardVectorTests`, `RemoteWritesVectorTests`,
   `VectorFileTests`): they are
   the rules' proof. A source file adds the test classes the script's map gives it (its `cover`
   function: add a line there when you add a source file or a test class). A change to the
   dispatcher, `ServiceRules`, the service, the Project layer, a build file, or a source file the map
   does not know prints `full`: run the whole suite. A change made only of documents prints the doc
   tests job's filter. Tests tagged `Category=Timing` never run here (CI runs them alone, job
   `timing`); the expression excludes them. Do not hand-pick classes.
2. **The full suite once** when the slice is done, before its review:
   `dotnet test --configuration Release` (then `dotnet build-server shutdown`). Every test and
   vector passes, and the counts went up. Run local verification before merge.
3. **Mutations on the changed lines only**: break what the diff changed (`git diff <base> --
   src/`), never untouched code, in plausible ways (drop a verb, accept a write method, skip
   quoted names, ignore an option that takes a value). Each mutation runs the affected tests of
   step 1, not the full suite. Note how many vectors fail and restore the file byte for byte. A
   mutation no vector catches means a missing vector: add it. Mutations run once per pull request,
   on its whole diff, not once per task.
4. If the slice changes a Project's verdicts, `terroir vectors --project <root>` replays that
   Project's own vectors, with the native `terroir` or inside the container (`docs/usage.md`,
   `docs/development.md`).

## 5. Record

- A dated entry for the slice, appended last in its increment, in `docs/progress-log.md`, with the counts
  (vectors per layer, tests) and the mutations. The roadmap's Progress row is updated in the
  release pull request, not here.
- Decisions and known gaps in `tests/vectors/README.md`; a design decision in
  `docs/decision-log.md`.
- Ship through `/pr-flow` on the user's word. Do not rebuild or restart the running container:
  the new rule reaches the service with the next deployment the user decides.
