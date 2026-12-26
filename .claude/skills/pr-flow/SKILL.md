---
name: pr-flow
description: Ship the current change to main through a branch and a pull request, the way this repository works by convention - checks, Conventional commit, push, pull request with gh, local verification, squash merge, local main updated. Use when the user asks to commit and ship, open and merge a PR, or "ship it".
disable-model-invocation: true
---

# Ship a change through a pull request

The user's invocation, or their "ship it" for a named change, is their word for this flow's
writes: the commit, the push, the pull request and the merge of **this** change once verification passes.
Nothing else (no tag, no release, no setting, no comment). Stop and ask if CI fails, if the diff
holds something the user did not ask for, or if a check refuses: going on then needs a new word.

**Needs `gh`**, installed and signed in (`gh auth status`; the user signs in with `gh auth login`
in their own terminal, never in a session). The pull request and the merge go through `gh`, never
through the GitHub connector's write tools (`create_pull_request`, `merge_pull_request`): the
`github` pack refuses every connector tool that is not a read. A `gh` write is refused too unless it
carries `CLAUDE_REMOTE_WRITE_OK=1`, which you add only because the user's word covers it; the hook
then puts the whole command to the user in Claude Code's own prompt, and nothing runs until they
accept. Run these commands in the Bash tool.

## Steps

1. **Look at the change.** `git status --short` and `git diff --stat`. Name the files that belong to
   this change; leave anything else unstaged and say so.
2. **Branch.** If on `main`, create `type/subject` (Conventional type: feat, fix, docs, test,
   chore, refactor, build, ci, perf). Never commit to `main`.
3. **Checks.** `dotnet test --configuration Release` when code or tests changed (then
   `dotnet build-server shutdown`). The pre-commit hook runs hygiene and the private-name check on
   `git commit`; if it refuses, fix the finding, never bypass it.
4. **Commit** by named paths, Conventional Commits, a body saying why. No em dash, no signature.
5. **Push**: `GCM_INTERACTIVE=never GIT_TERMINAL_PROMPT=0 CLAUDE_REMOTE_WRITE_OK=1 git push -u origin <branch>`.
   If authentication fails, ask the user to push from their terminal.
6. **Pull request**:
   `CLAUDE_REMOTE_WRITE_OK=1 gh pr create --base main --title "<type(scope): subject>" --body "<what and why>"`.
   The title is the commit's (a squash merge makes it the commit subject), the body prose: what and
   why. Give both `--title` and `--body`, so `gh` asks nothing, and keep the body in double quotes
   with no `$` or backtick, so the hook and the user read it whole (a body that needs them goes in
   a file: `--body-file <path>`). No `--dry-run`: `gh` may still push. `gh` prints the pull
   request's URL; note its number `<n>`.
7. **Verify** a clean checkout at the exact pushed SHA. Run `bash .github/scripts/local-ci.sh`.
   Record SHA, platform and results. On a public repository the pull request starts the
   hosted checks itself (`gh pr checks <n>`), and the merge needs them green. Never count absent checks as
   passed. Stop on failure, a changed SHA, missing local results or unfinished checks.
8. **Merge** only after successful local verification and green hosted checks (none run on a private repository):
   `CLAUDE_REMOTE_WRITE_OK=1 gh pr merge <n> --squash --match-head-commit <full pushed sha> --subject "<PR title> (#<n>)" --body "<commit body>"`.
   `--match-head-commit` makes `gh` refuse if the branch moved since CI ran. A merge is row R8 of
   the autonomy matrix, **FORBIDDEN by default**: the hook then denies the command, marker
   included, and it goes through only when this Project's `.agentic/autonomy-policy.json` sets R8
   above FORBIDDEN (the user's file, git-ignored: never edit it from a session; it is `APPROVAL`
   today, so the hook asks the user). If it denies the merge anyway (the row is missing or was changed) do
   not retry, do not go around it (no API call, no connector tool), and say what is ready: give the
   pull request's link and the CI result, ask the user to merge it (browser, Rider or their own
   terminal), and go on with step 9 once they say it is merged.
9. **Clean up.** Until this machine is migrated to v0.4.0, look at `claude plugin marketplace list` first:
   if `apdlc` points at this clone, stop here and say so, as a pull would turn the guard off without a
   word (`docs/installation.md`, "Move from apdlc to terroir"). Else `git switch main`,
   `git pull --ff-only`, `git branch -D <branch>` (the remote branch is deleted on merge). Report the PR
   link and the merge commit.
