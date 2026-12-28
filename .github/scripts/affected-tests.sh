#!/usr/bin/env bash
# The tests that cover a change, as a `dotnet test --filter` expression, so a task runs those while it
# works and the full suite once at the end (decision log 2026-12-18 and 2026-12-19).
#
#   affected-tests.sh <base>          files changed since <base>: git diff <base>...HEAD, the
#                                     uncommitted changes and the untracked files
#   affected-tests.sh --files <list>  one path per line from <list> (the tests use it)
#
# Prints one line on stdout, either
#   full        nothing narrow covers the change: run `dotnet test --configuration Release` whole
#   <filter>    the argument of `dotnet test --filter`
# and the reason on stderr. When in doubt it prints full: running more is never wrong.
#
# Rules:
#   - The vectors always run (GuardVectorTests, RemoteWritesVectorTests, VectorFileTests): they are the
#     rules' proof. So does EndToEndExpectationTests: its files hold what several rules answer.
#   - A source file adds its test classes (map in cover() below). The dispatcher, ServiceRules, the
#     service (src/Terroir.Cli), the Project layer, the shared hook types, the platform and install
#     code, a build file (csproj, props, rsp, global.json, slnx) and any source file the map does not
#     know print full.
#   - A test file adds its own class (the file name); a shared test helper prints full.
#   - A document or settings file adds the test classes of the doc-tests job (hygiene.yml). A change
#     made only of those prints that job's filter as it stands in hygiene.yml.
#   - Tests tagged Category=Timing never run here: they run alone, in their own CI job
#     (`--filter "Category=Timing"`), because a loaded machine fails them.
set -u

root=$(cd "$(dirname "$0")/../.." && pwd)

if [ "$#" -eq 2 ] && [ "$1" = "--files" ]; then
  files=$(cat "$2")
elif [ "$#" -eq 1 ] && [ "${1#-}" = "$1" ]; then
  base=$1
  files=$(
    git -C "$root" diff --name-only "$base...HEAD"
    git -C "$root" diff --name-only HEAD
    git -C "$root" ls-files --others --exclude-standard
  ) || { echo "full"; echo "affected-tests: cannot diff against $base, run everything" >&2; exit 0; }
else
  echo "usage: affected-tests.sh <base> | --files <list>" >&2
  exit 2
fi

# The doc-tests job's filter, read where it lives so the two cannot drift.
doc_filter=$(grep -o -- '--filter "[^"]*"' "$root/.github/workflows/hygiene.yml" | head -n 1 | sed 's/^--filter "//; s/"$//')
if [ -z "$doc_filter" ]; then
  echo "full"
  echo "affected-tests: no doc-tests filter found in hygiene.yml, run everything" >&2
  exit 0
fi
doc_terms=$(printf '%s' "$doc_filter" | grep -o 'FullyQualifiedName~[A-Za-z0-9_]*' | sed 's/FullyQualifiedName~//')

classes=" GuardVectorTests RemoteWritesVectorTests VectorFileTests EndToEndExpectationTests "
add() {
  for name in "$@"; do
    case "$classes" in *" $name "*) ;; *) classes="$classes$name " ;; esac
  done
}

# The test classes of a source file; returns 1 when the map does not know it.
cover() {
  case "$1" in
    src/Terroir.Core/Platform/PlainFile.cs | src/Terroir.Core/Platform/NoFollow.cs)
      add ProjectFileReadsTests RuleFileReadsTests KillSwitchTests DoctorTests CommandFileReadsTests PrivateNamesTests ;;
    src/Terroir.Core/Rules/RemoteWritesRule.cs | src/Terroir.Core/Rules/ForgePacks.cs)
      add RemoteWritesVectorTests RefusalAuditTests AnalyzerTimeoutTests PsIndirectionTests HereStringWriteTests ;;
    src/Terroir.Core/Rules/AutonomyRule.cs)
      add AutonomyDryRunReasonTests AutonomyPatternTests RefusalAuditTests ;;
    src/Terroir.Core/Rules/KillSwitchRule.cs | src/Terroir.Core/Control/*)
      add KillSwitchTests RouteTierTests ;;
    src/Terroir.Core/Rules/ProjectAccessRule.cs)
      add ProjectAccessTests ShellNestingTests ;;
    src/Terroir.Core/Rules/ProjectScopeRule.cs)
      add ProjectResolverTests ProjectAccessTests ;;
    src/Terroir.Core/Rules/SelfProtectionRule.cs | src/Terroir.Core/Rules/GuardPaths.cs | src/Terroir.Core/Rules/GitRunConfig.cs)
      add GuardPathsTests ;;
    src/Terroir.Core/Rules/GuardShellTargets.cs)
      add WildcardTests GuardPathsTests ;;
    src/Terroir.Core/Rules/AppTargets.cs | src/Terroir.Core/Rules/AppProfile.cs | src/Terroir.Core/Rules/ToolsRule.cs)
      add AppTargetsTests ProjectRulesTests ;;
    src/Terroir.Core/Shell/Ps*.cs)
      add PsIndirectionTests HereStringWriteTests AnalyzerTimeoutTests RegexTimeoutTests RemoteWritesVectorTests ConcurrencyTests ;;
    src/Terroir.Core/Shell/RemoteWriteAnalyzer.cs | src/Terroir.Core/Shell/HttpCallAnalysis.cs | src/Terroir.Core/Shell/PosixProgramLeaves.cs | src/Terroir.Core/Shell/PosixArrayAssignments.cs)
      add AnalyzerTimeoutTests HereStringWriteTests ReplaceEachTests RemoteWritesVectorTests ;;
    src/Terroir.Core/Shell/GitCallAnalysis.cs | src/Terroir.Core/Shell/ShellWrites.cs)
      add JoinContinuationsTests ShellNestingTests RemoteWritesVectorTests GuardPathsTests VectorRuleTests ProjectResolverTests ConcurrencyTests ;;
    src/Terroir.Core/Shell/BitShifts.cs)
      add BitShiftsTests JoinContinuationsTests ShellNestingTests RemoteWritesVectorTests GuardPathsTests VectorRuleTests ProjectResolverTests ;;
    src/Terroir.Core/Shell/CarriedHeredocs.cs)
      add CarriedHeredocsTests VectorRuleTests GuardVectorTests LegacyClaimsTests ProjectRulesTests ;;
    src/Terroir.Core/Shell/ShellParser.cs | src/Terroir.Core/Shell/CommitAnalysis.cs)
      add JoinContinuationsTests ShellNestingTests RemoteWritesVectorTests GuardPathsTests VectorRuleTests ProjectResolverTests ;;
    src/Terroir.Core/Shell/ShellNesting.cs)
      add ShellNestingTests ;;
    src/Terroir.Core/Platform/PathMap.cs | src/Terroir.Core/Platform/NetworkPath.cs)
      add PathMapTests NetworkPathTests ;;
    src/Terroir.Core/Platform/RegexTimeout.cs)
      add RegexTimeoutTests DoctorTests ;;
    src/Terroir.Core/Platform/Deadline.cs)
      add DispatcherFailClosedTests KillSwitchTests ProjectRulesTests ;;
    src/Terroir.Core/Platform/FileLock.cs)
      add SecretStoreTests ProjectRulesTests BackupTests ;;
    src/Terroir.Core/Hooks/SecretStore.cs)
      add SecretStoreTests ;;
    src/Terroir.Core/Privacy/*)
      add PrivateNamesTests PreCommitHookTests CommandFileReadsTests ;;
    src/Terroir.Core/Shadow/*)
      add ShadowComparisonTests DispatcherFailClosedTests ;;
    *) return 1 ;;
  esac
  return 0
}

# A document or a setting, as code-changed.sh reads them.
is_doc() {
  case "$1" in
    docs/* | .claude/* | .github/rulesets/*) return 0 ;;
    .github/dependabot.yml | .github/release.yml | .mcp.json) return 0 ;;
    templates/*.md) return 0 ;;
    */*) return 1 ;;
    *.md) return 0 ;;
  esac
  return 1
}

total=0
docs=0
full_reason=""
while IFS= read -r path || [ -n "$path" ]; do
  path=${path%$'\r'}
  [ -z "$path" ] && continue
  total=$((total + 1))
  case "$path" in
    *.csproj | *.props | *.targets | *.rsp | global.json | *.slnx | NuGet.config)
      full_reason="$path is a build file" ;;
    src/Terroir.Core/Hooks/Dispatcher.cs | src/Terroir.Core/Rules/ServiceRules.cs)
      full_reason="$path decides every verdict" ;;
    src/Terroir.Cli/* | src/Terroir.Core/Projects/* | src/Terroir.Core/Rules/ProjectRules.cs)
      full_reason="$path is the service or the Project layer" ;;
    src/*.cs)
      cover "$path" || full_reason="$path has no known test class" ;;
    src/*)
      full_reason="$path is a source file of a kind the map does not know" ;;
    tests/vectors/* | tests/e2e/* | tests/expected-skips/*) ;; # their tests always run
    tests/Terroir.Tests/*/*) full_reason="$path is a test fixture" ;;
    tests/Terroir.Tests/FakeHost.cs | tests/Terroir.Tests/HostFixture.cs | tests/Terroir.Tests/VectorCorpus.cs | tests/Terroir.Tests/Timing.cs | tests/Terroir.Tests/ConditionalFacts.cs)
      full_reason="$path is a helper shared by the tests" ;;
    tests/Terroir.Tests/*.cs)
      name=${path##*/}
      add "${name%.cs}" ;;
    .github/scripts/* | .github/workflows/*)
      add CiScriptTests AffectedTestsScriptTests DocTestsJobTests SkipHonestyTests ;;
    plugins/*)
      add HookScriptTests PluginTests ;;
    *)
      if is_doc "$path"; then
        docs=$((docs + 1))
      else
        full_reason="$path is not covered by a narrow set"
      fi ;;
  esac
  [ -n "$full_reason" ] && break
done <<EOF2
$files
EOF2

if [ -n "$full_reason" ]; then
  echo "full"
  echo "affected-tests: full suite: $full_reason" >&2
  exit 0
fi

if [ "$total" -eq 0 ]; then
  echo "full"
  echo "affected-tests: no changed file read, run everything" >&2
  exit 0
fi

if [ "$docs" -eq "$total" ]; then
  echo "$doc_filter"
  echo "affected-tests: $total documents or settings, the doc-tests job's filter" >&2
  exit 0
fi

if [ "$docs" -gt 0 ]; then
  for name in $doc_terms; do add "$name"; done
fi

filter=""
for name in $classes; do
  filter="${filter:+$filter|}FullyQualifiedName~$name"
done
echo "($filter)&Category!=Timing"
echo "affected-tests: $total changed files, ${classes# }" >&2
