# apdlc whole-project audit (HEAD 5cf217d, v0.3.0, 2026-12-16)

Read-only review by reading the code. No test was run: global.json pins SDK 11.0.101 and only 11.0.100 is installed (SEC-A12), so `dotnet test` cannot start. Full per-finding detail with IDs: [04-detailed-findings.md](../04-detailed-findings.md), section SEC-A.

## Strengths (specific)

- Dispatcher (src/Apdlc.Core/Hooks/Dispatcher.cs:26-37, 98-112): a rule exception denies any call that can change something; an audit failure in enforce mode denies; effects (claims) run only when the call goes ahead.
- Unknown tools are refused by name with exact case (ToolsRule, ToolTables); unmapped MCP servers refused; Agent/Task with remote isolation judged as sessions-out.
- GitCallAnalysis reads git word by word: spliced names (`g"i"t`, `g\it`, PowerShell backticks with escape-letter awareness), global options, `-c alias.*`, `--config-env`, xargs-fed verbs, quoted heredocs, work budgets against quadratic input.
- Nonce door (src/Apdlc.Cli/NonceDoor.cs): fixed operation list before any file access, strict 64-hex name, atomic claim by rename to a random name, owner/link/ACL checks on the claimed file and folder, delete before use, strict JSON (no extra or duplicate keys), bounded lifetime, Debug-level logging for pre-claim failures to avoid log flooding. POSIX identity check refuses a hand-run service.
- Service binds loopback only outside the container, refuses non-local Host/Origin on TCP, socket preferred; send.sh never falls back from socket to TCP and exits 2 on any failure.
- Process-wide regex timeout (200 ms) so a crafted command cannot hang the service.
- Audit stores hashes and lengths, not raw input.

## Issues

### Critical (Must Fix before enforce)

1. SEC-A01, bash command word built from an expansion: `gi${NOPE}t push origin main`, `x=it; g$x push origin main`, `git${IFS}push origin main` are allowed. GitCallAnalysis.cs:18 needs a blank after the literal letters; RemoteWriteAnalyzer.cs:2476 counts a word as dynamic only when it starts with `$` or holds `$(`/backtick, so PosixRuns (:2340) neither resolves nor refuses it. Traced through RuleText, UnreadableRunReason, ScriptRuns, PosixRuns, destructive-local, autonomy and R8: no rule fires. Fix: any unquoted `$`, glob char or `$'..'` in a command word makes it dynamic (resolve or refuse).
2. SEC-A02, PowerShell indirections: `Set-Alias g git; g push origin HEAD`, `function g { git @args }; g push origin HEAD`, `& (Get-Command git) push origin HEAD`, `& ('gi'+'t') push origin HEAD`, `$g = 'gi' + 't'; & $g push origin HEAD` all pass (GitCallAnalysis.cs:29, :532-536; RemoteWritesRule.cs:545-553 takes the first literal of a concatenation). No alias handling exists in src/Apdlc.Core. Fix: refuse alias creation, `@`-splatted verbs, call operator on non-literal targets, `git)`, multi-term assignments.

### Important (Should Fix)

3. SEC-A03 (High), deploy rows escaped by a comment: `terraform apply -auto-approve # --dry-run` and `Publish-AzWebApp ... # -WhatIf` pass because the dry-run lookahead (AutonomyRule.cs:20-22) scans the rest of the statement, comments included; `terraform 'apply'` never matches. Read these calls word by word as R8Action does.
4. SEC-A04 (High), Project resolved from cwd only (ProjectConfig.cs:379-404): from a cwd outside the Project tree, such as a hand-made worktree in the temp folder (repo convention) where the git-ignored `.agentic/project.json` is absent, R13 repository scope, commit_forbidden, write-once, claims and the Project's packs are skipped; marked writes to unauthorized repositories are asked instead of denied.
5. SEC-A05 (Medium), claims check-then-write race (ProjectRules.cs:144-167, ClaimStore.cs:102-106): concurrent sessions both pass; non-atomic writes.
6. SEC-A06 (Medium), claim detail holds 90 chars of raw command (ProjectRules.cs:273), persisted and shown to other sessions.
7. SEC-A09 (Medium), repo pre-commit hook matches the Bash tool only and a narrow regex (.claude/settings.json; pre-commit-check.sh:18-19): PowerShell commits, `git --no-pager commit`, `git -C x commit` skip hygiene and the private-name check.
8. SEC-A12 (Medium), global.json pins 11.0.101 (Dependabot #51) but the machine has 11.0.100: local build, tests and IDE load fail. Probably the IDE error the user saw.
9. SEC-A13 (Medium), no vectors for any family above.
10. SEC-A07 (Medium, unconfirmed), Monitor commands always read as bash (HookPayload.cs:41); wrong if Monitor runs PowerShell on Windows.

### Minor (Nice to Have)

- SEC-A08: UnreadableRunReason returns null on exception unless a download is named (RemoteWriteAnalyzer.cs:1840-1843); should fail closed.
- SEC-A10: AutonomyPolicy re-reads the policy file per row; duplicate row keys resolve silently.
- SEC-A11: actions pinned by tag not SHA; SHA256SUMS unsigned.
- GitCallAnalysis caches the last answer in a static by string reference (:77-90): correct but fragile under concurrency; a per-call memo (HookContext.Memo) is clearer.
- Pre-existing git aliases in the user's global config are invisible to the guard (ADR 0011 never runs git); worth listing as an accepted risk explicitly if not already.

## Recommendations

1. Before enforce: add deny vectors for SEC-A01 to A03 inputs, then close them with a single "command word must be literal" rule shared by bash and PowerShell, applied after wrappers and keywords.
2. Move deploy/restricted detection onto the word reader used for git, R8 and forge CLIs.
3. Decide (decision log) how a call is bound to a Project when its cwd is outside every Project root.
4. Make claims atomic (create-new or lock-and-compare), store no raw text.
5. Extend the repository commit hook to PowerShell; install SDK 11.0.101.

## Coverage

- Deep: Dispatcher, HookPayload, ShellParser, GitCallAnalysis, RemoteWritesRule (whole), RemoteWriteAnalyzer (IsStrictlyReadOnly, RuleText, UnreadableRunReason, PosixRuns, word helpers), AutonomyRule, DestructiveLocalRule, ClaimStore, ClaimsRule, CommitForbiddenRule, AutonomyPolicy, ProjectConfig parse and locator, NonceDoor (open, sweep, parse), Service.cs routes 100-330, send.sh, hooks.json, pre-commit-check.sh, ToolsRule (Evaluate).
- Skimmed: SelfProtectionRule (head and Evaluate start), ToolTables, RepositoryScope (head), ProjectAccessRule, RegexTimeout, release.yml, ci.yml (triggers and actions), windows.ps1 (grep for ACL and service setup).
- Not read: GuardPaths, GuardShellTargets, ShellWrites, HttpCallAnalysis, GitRunConfig, R8Action, ForgePacks, CoreRules (em dash, secrets, commit message), ControlStore, ShadowComparison, DoorClient, ServiceClient, Doctor, Program.cs, linux.sh, macos.sh, SystemNonceFileFacts, tests, most docs. Self-protection bypasses were therefore not hunted.

## Declined to judge

- Nonce door OS facts implementation (SystemNonceFileFacts): not read, trust assumed from tests' existence only.
- Wall design (I2): design only, no code to judge.
- Kill switch callable by any local caller: by design (tightening only).
- Shadow vs enforce rollout timing: user's decision.
- Docs versus code consistency: not checked beyond the decision-log entries read.
- Performance budgets: tests exist, not run.
- Holding against the user's live sign-ins: an accepted risk in the wall design.

## Assessment

The engine is carefully engineered, with solid fail-closed plumbing, a well-built nonce door and an unusually rich vector suite, but the shell analysis still recognizes programs by their literal spelling: several one-line spellings of `git push` (bash expansions in the command word, PowerShell aliases, functions, call operators) and a comment-suffixed deploy pass every rule, so it is not ready to enforce against a bypassing session. Fix the command-word rule and Project binding, add the vectors, and install the pinned SDK so tests run again.
