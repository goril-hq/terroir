using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The project-layer rules on a neutral sample Project. A real Project proves its own rules with its
/// own vectors (<c>terroir vectors</c>), kept in that Project. These tests run on Windows paths.
/// In a collection of its own: the claim races run threads against each other.
/// </summary>
[Collection(nameof(ProjectRulesTests))]
public sealed class ProjectRulesTests : IDisposable
{
    private const string Config = """
        // sample Project
        {
          "project": { "id": "sample", "root": "" },
          "packs": ["azure-devops"],
          "rules": {
            "write_once": ["^docs/[^/]+/sheets/[^/]+\\.md$"],
            "card_reference_repositories": ["^repos/app(-[^/]+)?(/.*)?$"],
            "claims": {
              "resources": [
                { "match": "^repos/(?<name>[^/]+)", "resource": "checkout-${name}" },
                { "match": "^docs/(?<p>[^/]+)/STATUS\\.md$", "resource": "status-${p}", "ttl_minutes": 120, "single_writer_file": true },
              ],
              "ask_resources": [ { "match": "^checkout-lib$", "reason": "shared library" } ],
              "shared_repositories": ["docs"],
              "text_resources": [ { "match": "repos[\\\\/](?<name>[\\w.-]+)", "resource": "checkout-${name}" } ],
              "launches": [ { "match": "\\bApp\\.exe\\b", "runtime_resource": "app-runtime", "reason": "starts the app" } ],
            },
          },
        }
        """;

    private readonly HostFixture _root = new();
    private readonly TempDir _data = new();
    private IPathResolver _paths => _root.Paths;
    private readonly ProjectContext _project;

    public ProjectRulesTests()
    {
        _root.Write(".agentic/project.json", Config);
        _project = new ProjectLocator(_paths).Find(_root.Host("repos", "app"))!;
    }

    public void Dispose()
    {
        _root.Dispose();
        _data.Dispose();
    }

    [Fact]
    public void The_project_is_found_from_a_folder_below_its_root()
    {
        Assert.NotNull(_project);
        Assert.Equal("sample", _project.Config.Id);
        Assert.Equal(HostPath.Normalise(_root.HostRoot, null), _project.HostRoot);
        Assert.Equal(["azure-devops"], _project.Config.Packs);
    }

    [Theory]
    [InlineData("/d/work/x/../y", null, @"D:\work\y")]
    [InlineData("y/z", @"D:\work", @"D:\work\y\z")]
    [InlineData(@"D:\work\", null, @"D:\work")]
    [InlineData("/home/someone/./x", null, "/home/someone/x")]
    public void Host_paths_are_normalised_without_the_file_system(string path, string? cwd, string expected) =>
        Assert.Equal(expected, HostPath.Normalise(path, cwd));

    [Theory]
    [InlineData("dispatch")]
    [InlineData("e2e")] // the kind's name before 2026-12-27, still in Projects' own files
    public void A_Projects_own_vectors_may_name_the_dispatch_kind_either_way(string kind)
    {
        var dash = (char)0x2014;
        string Vector(string id, string json, string expect) =>
            $$"""{ "id": "{{id}}", "name": "{{id}}", "kind": "{{kind}}", "input": { "Json": {{JsonSerializer.Serialize(json)}} }, "expect": "{{expect}}" }""";
        string Edit(string text) =>
            JsonSerializer.Serialize(new { session_id = "s", tool_name = "Edit", cwd = _root.HostRoot, tool_input = new { file_path = _root.Host("notes.md"), old_string = "a", new_string = text } });
        var file = $$"""{ "rule": "written-text", "vectors": [ {{Vector("dash", Edit("a " + dash + " b"), "2")}}, {{Vector("plain", Edit("a, b"), "0")}}, {{Vector("unreadable", "{", "2")}} ] }""";

        var outcomes = ProjectVectors.Run("written-text.json", file, _project, _paths)!;

        Assert.Equal(["2", "0", "2"], outcomes.Select(o => o.Got));
        Assert.All(outcomes, o => Assert.True(o.Ok));
    }

    [Fact]
    public void A_write_onto_an_existing_write_once_file_is_refused()
    {
        _root.Write("docs/a/sheets/s1.md", "applied");
        var existing = _root.Host("docs", "a", "sheets", "s1.md");
        var fresh = _root.Host("docs", "a", "sheets", "s2.md");

        Assert.Equal(Decision.Deny, Run(new WriteOnceRule(), "s", "Write", new() { ["file_path"] = existing, ["content"] = "x" }).Decision);
        Assert.Equal(Decision.None, Run(new WriteOnceRule(), "s", "Write", new() { ["file_path"] = fresh, ["content"] = "x" }).Decision);
        Assert.Equal(Decision.None, Run(new WriteOnceRule(), "s", "Edit", new() { ["file_path"] = existing, ["old_string"] = "a", ["new_string"] = "b" }).Decision);
    }

    [Fact]
    public void Card_reference_follows_the_repository()
    {
        Assert.True(CommitMessageRule.RequiresCard(_project, _root.Host("repos", "app-42")));
        Assert.False(CommitMessageRule.RequiresCard(_project, _root.Host("repos", "tools")));
    }

    [Fact]
    public void One_writer_per_checkout_another_session_is_asked_and_takes_over()
    {
        var rule = Claims();
        var file = _root.Host("repos", "app", "a.cs");

        Assert.Equal(Decision.None, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);
        var asked = Run(rule, "two", "Edit", new() { ["file_path"] = file });
        Assert.Equal(Decision.Ask, asked.Decision);
        Assert.Contains("checkout-app", asked.Reason);

        // Refused (the call never ran, so no PostToolUse): one still holds it, two is asked again.
        Assert.Equal(Decision.None, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "two", "Edit", new() { ["file_path"] = file }).Decision);

        // Approved: the call ran (PostToolUse), so two holds it now; one is asked in turn.
        Run(rule, "two", "Edit", new() { ["file_path"] = file }, "PostToolUse");
        Assert.Equal(Decision.None, Run(rule, "two", "Edit", new() { ["file_path"] = file }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);

        // Released at session end.
        Run(rule, "one", "", [], "SessionEnd");
        Run(rule, "two", "", [], "SessionEnd");
        Assert.Equal(Decision.None, Run(rule, "three", "Edit", new() { ["file_path"] = file }).Decision);
    }

    [Fact]
    public void A_shell_write_claims_the_checkout_it_names()
    {
        var rule = Claims();
        Run(rule, "one", "Bash", new() { ["command"] = "git -C repos/app commit -m x" });

        Assert.Equal(Decision.Ask, Run(rule, "two", "Bash", new() { ["command"] = "dotnet build repos/app/App.sln" }).Decision);
        Assert.Equal(Decision.None, Run(rule, "two", "Bash", new() { ["command"] = "git -C repos/app log -3" }).Decision);
    }

    [Fact]
    public void Shared_repositories_are_staged_and_committed_by_named_path()
    {
        var rule = Claims();

        Assert.Equal(Decision.Deny, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -A" }).Decision);
        Assert.Equal(Decision.Deny, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -- a/x.md && git -C docs commit -m x" }).Decision);
        Assert.Equal(Decision.None, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -- a/STATUS.md && git -C docs commit -m x -- a/STATUS.md" }).Decision);
        Assert.Equal(Decision.Deny, Run(rule, "two", "Bash", new() { ["command"] = "git -C docs add -- a/STATUS.md" }).Decision);
    }

    [Fact]
    public void Asks_before_a_shared_library_write_and_an_application_start()
    {
        var rule = Claims();

        Assert.Equal(Decision.Ask, Run(rule, "one", "Edit", new() { ["file_path"] = _root.Host("repos", "lib", "a.cs") }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "one", "PowerShell", new() { ["command"] = @"Start-Process .\bin\App.exe" }).Decision);
    }

    [Fact]
    public void Outside_any_project_the_project_rules_say_nothing()
    {
        using var elsewhere = new HostFixture();
        var context = Context("one", "Edit", new() { ["file_path"] = elsewhere.Host("a.cs") }, "PreToolUse", cwd: elsewhere.HostRoot);

        Assert.Null(context.Project);
        Assert.Equal(Decision.None, Claims().Evaluate(context).Decision);
    }

    [Fact]
    public void A_call_another_rule_refuses_takes_no_claim()
    {
        // A commit without its card is refused by the commit rule: it must not hold the checkout
        // against the next session, whose commit is right.
        var claims = Claims();
        var both = new IRule[] { new CommitMessageRule(), claims };
        _root.Write("repos/app/.git/HEAD", "ref: refs/heads/main\n");

        var refused = new Dispatcher(both, new NullAuditSink()).Evaluate(Context("one", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: no card\"" }, "PreToolUse", _root.HostRoot));
        var next = new Dispatcher(both, new NullAuditSink()).Evaluate(Context("two", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: #4605 tidy\"" }, "PreToolUse", _root.HostRoot));

        Assert.Equal(Decision.Deny, refused.Decision);
        Assert.Equal(Decision.None, next.Decision);
        // and an allowed one does take it: the next session is asked
        Assert.Equal(Decision.Ask, Run(claims, "three", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: #4605 more\"" }).Decision);
    }

    [Fact]
    public void Two_sessions_racing_for_one_checkout_one_wins()
    {
        // Two stores on one folder, as two processes hold it: nothing in memory is shared.
        var folder = Path.Combine(_data.Path, "claims");
        string[] sessions = ["one", "two"];
        var dispatchers = sessions.Select(_ => ClaimsOver(new FileClaimStore(folder))).ToArray();
        var calls = sessions.Select(s => Edit(s, "a.cs")).ToArray();

        for (var round = 0; round < 50; round++)
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            var results = Together(2, i => dispatchers[i].Evaluate(calls[i]));

            var winner = Array.FindIndex(results, r => r.Decision == Decision.None);
            Assert.True(winner >= 0, $"round {round}: nobody won: {results[0].Reasons}");
            Assert.True(results[1 - winner].Decision == Decision.Ask, $"round {round}: both sessions passed");
            Assert.Contains($"checkout-app is claimed by another session ({sessions[winner]})", results[1 - winner].Reasons, StringComparison.Ordinal);
            Assert.Equal(sessions[winner], new FileClaimStore(folder).Read("checkout-app")?.Session);
        }
    }

    [Fact]
    public void Parallel_calls_of_one_session_all_pass()
    {
        var folder = Path.Combine(_data.Path, "claims");
        var dispatchers = Enumerable.Range(0, 8).Select(_ => ClaimsOver(new FileClaimStore(folder))).ToArray();
        var calls = Enumerable.Range(0, 8).Select(i => Edit("one", $"f{i}.cs")).ToArray();

        var results = Together(8, i => dispatchers[i].Evaluate(calls[i]));

        Assert.All(results, r => Assert.True(r.Decision == Decision.None, r.Reasons));
        Assert.Equal("one", new FileClaimStore(folder).Read("checkout-app")?.Session);
    }

    [Fact]
    public void A_claim_taken_between_the_judgement_and_the_answer_is_asked()
    {
        // The race made certain: the rule judges the checkout free, then the other session writes.
        var inner = new FileClaimStore(Path.Combine(_data.Path, "claims"));

        var result = ClaimsOver(new OvertakenStore(inner, "checkout-app")).Evaluate(Edit("one", "a.cs"));

        Assert.Equal(Decision.Ask, result.Decision);
        Assert.Contains("checkout-app is claimed by another session (two)", result.Reasons, StringComparison.Ordinal);
        Assert.Equal("two", inner.Read("checkout-app")?.Session);
    }

    [Fact]
    public void A_claim_that_lapsed_is_taken_over()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        store.Write(ClaimOf("two") with { Last = DateTimeOffset.UtcNow.AddDays(-2) });

        Assert.Equal(Decision.None, ClaimsOver(store).Evaluate(Edit("one", "a.cs")).Decision);
        Assert.Equal("one", store.Read("checkout-app")?.Session);
    }

    [Fact]
    public void The_first_resource_lost_skips_the_later_ones()
    {
        // A commit of a single-writer file takes the file, then the checkout: the file lost, the
        // checkout must not be held by a call the user may still refuse.
        _root.Write(".agentic/project.json", Config.Replace(
            "\"resources\": [", "\"resources\": [ { \"match\": \"^docs$\", \"resource\": \"checkout-docs\" },", StringComparison.Ordinal));
        var command = new Dictionary<string, string> { ["command"] = "git -C docs add -- a/STATUS.md && git -C docs commit -m x -- a/STATUS.md" };
        var free = new FileClaimStore(Path.Combine(_data.Path, "free"));
        var lost = new FileClaimStore(Path.Combine(_data.Path, "lost"));

        var taken = ClaimsOver(free).Evaluate(Context("one", "Bash", command, "PreToolUse", _root.HostRoot));
        Assert.Equal(Decision.None, taken.Decision);
        Assert.Equal("one", free.Read("status-a")?.Session);
        Assert.Equal("one", free.Read("checkout-docs")?.Session);

        var result = ClaimsOver(new OvertakenStore(lost, "status-a")).Evaluate(Context("one", "Bash", command, "PreToolUse", _root.HostRoot));
        Assert.Equal(Decision.Ask, result.Decision);
        Assert.Contains("status-a is claimed by another session (two)", result.Reasons, StringComparison.Ordinal);
        Assert.Equal(ClaimState.Free, lost.Lookup("checkout-docs").State);
    }

    [Theory]
    [InlineData("the lock is held")]
    [InlineData("the claim file cannot be read")]
    [InlineData("the claims folder cannot be made")]
    public void A_claim_that_cannot_be_recorded_is_asked_and_names_no_path(string why)
    {
        var folder = Path.Combine(_data.Path, "claims");
        IDisposable? held = null;
        switch (why)
        {
            case "the lock is held":
                held = FileLock.Acquire(Path.Combine(folder, "claims.lock"), TimeSpan.Zero);
                break;
            case "the claim file cannot be read":
                // A folder in its place: opening it is refused on every system.
                Directory.CreateDirectory(Path.Combine(folder, "checkout-app.json"));
                break;
            default:
                File.WriteAllText(folder, "");
                break;
        }

        using (held)
        {
            var result = ClaimsOver(new FileClaimStore(folder)).Evaluate(Edit("one", "a.cs"));

            Assert.Equal(Decision.Ask, result.Decision);
            Assert.Contains("[core.claims]", result.Reasons, StringComparison.Ordinal);
            Assert.Contains("could not be recorded", result.Reasons, StringComparison.Ordinal);
            Assert.Contains("only if no other session works there", result.Reasons, StringComparison.Ordinal);
            Assert.DoesNotContain(_data.Path, result.Reasons, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("claims.lock", result.Reasons, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_start_is_recorded_after_it_ran_never_before()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        var rule = new ClaimsRule(_ => store);
        var start = new Dictionary<string, string> { ["command"] = @"Start-Process .\bin\App.exe" };

        Assert.Equal(Decision.Ask, Run(rule, "one", "PowerShell", start).Decision);
        Assert.Equal(ClaimState.Free, store.Lookup("app-runtime").State);

        Run(rule, "one", "PowerShell", start, "PostToolUse");
        Assert.Equal("one", store.Read("app-runtime")?.Session);
    }

    [Fact]
    public void Take_leaves_a_blocking_claim_and_takes_the_rest_over()
    {
        var folder = Path.Combine(_data.Path, "claims");
        var store = new FileClaimStore(folder);
        store.Write(ClaimOf("one"));

        Assert.Equal(ClaimTake.Lost, store.Take(ClaimOf("two"), _ => true, out var holder));
        Assert.Equal("one", holder?.Session);
        Assert.Equal("one", store.Read("checkout-app")?.Session);

        // The session's own claim never blocks it, whatever the caller says; one that no longer
        // counts is taken over.
        Assert.Equal(ClaimTake.Taken, store.Take(ClaimOf("one"), _ => true, out holder));
        Assert.Null(holder);
        Assert.Equal(ClaimTake.Taken, store.Take(ClaimOf("two"), _ => false, out holder));
        Assert.Null(holder);
        Assert.Equal("two", store.Read("checkout-app")?.Session);

        // A file that reads but does not parse holds nothing.
        File.WriteAllText(Path.Combine(folder, "checkout-app.json"), "{ \"session\": \"tw");
        Assert.Equal(ClaimTake.Taken, store.Take(ClaimOf("one"), _ => true, out _));
        Assert.Equal("one", store.Read("checkout-app")?.Session);
    }

    [WindowsFact]
    public void A_claim_file_that_cannot_be_read_is_never_taken_over()
    {
        // The file is held by another program for a moment: longer than the read, shorter than the
        // write would try. Taking it for "no claim" would win once it is let go.
        var folder = Path.Combine(_data.Path, "claims");
        var store = new FileClaimStore(folder);
        store.Write(ClaimOf("two"));
        using var held = new FileStream(Path.Combine(folder, "checkout-app.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var letGo = new Timer(_ => held.Dispose(), null, 1000, Timeout.Infinite);

        Assert.Throws<IOException>(() => store.Take(ClaimOf("one"), _ => true, out _));

        held.Dispose();
        Assert.Equal("two", store.Read("checkout-app")?.Session);
    }

    [Fact]
    public void A_claim_with_no_file_to_go_to_is_not_taken()
    {
        var folder = Path.Combine(_data.Path, "claims");
        Assert.Throws<ClaimNameException>(() => new FileClaimStore(folder).Take(ClaimOf("one") with { Resource = "../checkout-app" }, _ => false, out _));
        Assert.Throws<InvalidOperationException>(() => new FileClaimStore(folder, readOnly: true).Take(ClaimOf("one"), _ => false, out _));
    }

    [Fact]
    public void A_mapping_that_gives_no_file_name_is_asked_and_says_what_to_fix()
    {
        _root.Write(".agentic/project.json", Config.Replace("^repos/(?<name>[^/]+)", "^repos/(?<name>.+)", StringComparison.Ordinal));

        var result = ClaimsOver(new FileClaimStore(Path.Combine(_data.Path, "claims"))).Evaluate(Edit("one", "a.cs"));

        Assert.Equal(Decision.Ask, result.Decision);
        Assert.Contains("claims mapping", result.Reasons, StringComparison.Ordinal);
        Assert.Contains("sanitize", result.Reasons, StringComparison.Ordinal);
        Assert.DoesNotContain("doctor", result.Reasons, StringComparison.Ordinal);
        Assert.DoesNotContain("a.cs", result.Reasons, StringComparison.Ordinal);
        Assert.DoesNotContain(_data.Path, result.Reasons, StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    public void A_mapping_that_gives_a_character_no_file_name_holds_is_asked_and_says_what_to_fix()
    {
        foreach (var character in new[] { "*", "\\\"" })
        {
            _root.Write(".agentic/project.json", Config.Replace("checkout-${name}", "checkout-${name}" + character, StringComparison.Ordinal));

            var result = ClaimsOver(new FileClaimStore(Path.Combine(_data.Path, "claims"))).Evaluate(Edit("one", "a.cs"));

            Assert.Equal(Decision.Ask, result.Decision);
            Assert.Contains("claims mapping", result.Reasons, StringComparison.Ordinal);
            Assert.Contains("sanitize", result.Reasons, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_cut_claim_file_is_never_left()
    {
        var folder = Path.Combine(_data.Path, "claims");
        var store = new FileClaimStore(folder);
        store.Write(ClaimOf("one"));
        var done = false;
        var read = 0;
        var bad = new List<string>();
        var reader = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                foreach (var file in Directory.GetFiles(folder, "*.json"))
                {
                    try
                    {
                        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var text = new StreamReader(stream);
                        var json = text.ReadToEnd();
                        read++;
                        if (Path.GetFileName(file) != "checkout-app.json" || !json.EndsWith('}'))
                        {
                            bad.Add($"{Path.GetFileName(file)}: {json.Length} characters");
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Being replaced right now: not a cut file.
                    }
                }

                // As a real reader, it leaves the file closed most of the time: on Windows a rename
                // over a file someone holds open is refused, and retried.
                Thread.Sleep(5);
            }
        });

        reader.Start();
        try
        {
            for (var i = 0; i < 250; i++)
            {
                store.Write(ClaimOf(i % 2 == 0 ? "one" : "two"));
            }
        }
        finally
        {
            Volatile.Write(ref done, true);
            reader.Join();
        }

        Assert.True(read > 0, "the reader never read a claim");
        Assert.True(bad.Count == 0, $"{bad.Count} of {read} reads saw a cut file, the first: {bad.FirstOrDefault()}");
        Assert.Equal(["checkout-app.json", "claims.lock"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ReleaseSession_takes_the_lock()
    {
        var folder = Path.Combine(_data.Path, "claims");
        var store = new FileClaimStore(folder);
        store.Write(ClaimOf("one"));

        using (FileLock.Acquire(Path.Combine(folder, "claims.lock"), TimeSpan.Zero))
        {
            // The wait is what the request has left, not the lock's own two seconds.
            using var request = Deadline.Start(TimeSpan.FromMilliseconds(50));
            var waits = new[]
            {
                Assert.Throws<TimeoutException>(() => store.ReleaseSession("one")),
                Assert.Throws<TimeoutException>(() => store.Write(ClaimOf("two"))),
                Assert.Throws<TimeoutException>(() => store.Take(ClaimOf("two"), _ => false, out _)),
            };
            Assert.All(waits, e => Assert.DoesNotContain("waited 2 s", e.Message, StringComparison.Ordinal));

            // Reading needs no lock.
            Assert.Equal("one", store.Read("checkout-app")?.Session);
        }

        store.ReleaseSession("one");
        Assert.Equal(ClaimState.Free, store.Lookup("checkout-app").State);
    }

    [Fact]
    public void A_wait_is_never_longer_than_what_the_request_has_left()
    {
        var most = TimeSpan.FromSeconds(2);
        Assert.Equal(most, Deadline.Left(most));
        using (Deadline.Start(TimeSpan.FromMinutes(5)))
        {
            Assert.Equal(most, Deadline.Left(most));
        }

        using (Deadline.Start(TimeSpan.FromSeconds(1)))
        {
            Assert.InRange(Deadline.Left(most), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }

        using (Deadline.Start(TimeSpan.FromSeconds(-1)))
        {
            Assert.Equal(TimeSpan.Zero, Deadline.Left(most));
        }
    }

    [Fact]
    public void A_rename_that_keeps_failing_ends_with_the_request()
    {
        // A folder in the target's place refuses the rename on every system. It is gone after a second:
        // a write that tried for its own two seconds would succeed.
        var target = Path.Combine(_data.Path, "claims", "checkout-app.json");
        Directory.CreateDirectory(target);
        Exception? e;
        using (var gone = new Timer(_ => Directory.Delete(target), null, 1000, Timeout.Infinite))
        using (Deadline.Start(TimeSpan.FromMilliseconds(50)))
        {
            e = Record.Exception(() => FileLock.WriteAtomic(target, [1]));
        }

        Assert.True(e is IOException or UnauthorizedAccessException, $"the write ended with {e?.GetType().Name ?? "no error"}");
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!));
    }

    private HookContext Edit(string session, string file) =>
        Context(session, "Edit", new() { ["file_path"] = _root.Host("repos", "app", file) }, "PreToolUse", _root.HostRoot);

    private static Claim ClaimOf(string session) =>
        new("checkout-app", session, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Edit a.cs");

    private static Dispatcher ClaimsOver(IClaimStore store) => new([new ClaimsRule(_ => store)], new NullAuditSink());

    // Runs every call on its own thread, released together.
    private static T[] Together<T>(int count, Func<int, T> call)
    {
        var results = new T[count];
        var errors = new Exception?[count];
        using var start = new Barrier(count);
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() =>
        {
            start.SignalAndWait();
            try
            {
                results[i] = call(i);
            }
            catch (Exception e)
            {
                errors[i] = e;
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.All(errors, Assert.Null);
        return results;
    }

    // Another session ("two") writes its claim on one resource just before the reservation runs.
    private sealed class OvertakenStore(FileClaimStore inner, string resource) : IClaimStore
    {
        public Claim? Read(string name) => inner.Read(name);

        public void Write(Claim claim) => inner.Write(claim);

        public void ReleaseSession(string session) => inner.ReleaseSession(session);

        public ClaimTake Take(Claim claim, Func<Claim, bool> blocks, out Claim? holder)
        {
            if (claim.Resource == resource)
            {
                inner.Write(claim with { Session = "two" });
            }

            return inner.Take(claim, blocks, out holder);
        }
    }

    private ClaimsRule Claims()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        return new ClaimsRule(_ => store);
    }

    [Fact]
    public void App_tools_defaults_to_refuse_and_reads_by_target()
    {
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("{}").AppTools);
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("""{ "app_tools": null }""").AppTools);
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("""{ "app_tools": "refuse" }""").AppTools);
        Assert.Equal(AppToolsMode.ByTarget, ProjectConfig.Parse("""{ "app_tools": "by-target" }""").AppTools);
    }

    [Theory]
    [InlineData("BY-TARGET", AppToolsMode.ByTarget)]
    [InlineData("By-Target", AppToolsMode.ByTarget)]
    [InlineData("Refuse", AppToolsMode.Refuse)]
    public void App_tools_matches_ignoring_case(string value, AppToolsMode mode) =>
        Assert.Equal(mode, ProjectConfig.Parse("{ \"app_tools\": \"" + value + "\" }").AppTools);

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"by target\"")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("{}")]
    public void A_bad_app_tools_value_is_a_load_error(string value)
    {
        var e = Assert.Throws<FormatException>(() => ProjectConfig.Parse("{ \"app_tools\": " + value + " }"));
        Assert.Contains("app_tools", e.Message);
    }

    [Fact]
    public void Mcp_server_values_are_a_pack_read_only_or_an_app_profile()
    {
        var c = ProjectConfig.Parse("""
            { "mcp_servers": { "a": "azure-devops", "b": "read-only", "c": "app:publish", "d": "APP:Ui", "e": "GitHub" } }
            """);
        Assert.Equal(5, c.McpServers.Count);
        Assert.Equal("read-only", c.McpServers["b"]);
        Assert.Equal("app:publish", c.McpServers["c"]);
        foreach (var profile in AppProfile.All)
        {
            Assert.Equal("app:" + profile, ProjectConfig.Parse("{ \"mcp_servers\": { \"x\": \"app:" + profile + "\" } }").McpServers["x"]);
        }
    }

    [Theory]
    [InlineData("\"azure-devop\"")]
    [InlineData("\"app:nope\"")]
    [InlineData("\"app:\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("[]")]
    public void A_bad_mcp_server_value_is_a_load_error_naming_the_key_and_value(string value)
    {
        var e = Assert.Throws<FormatException>(() => ProjectConfig.Parse("{ \"mcp_servers\": { \"x-server\": " + value + " } }"));
        Assert.Contains("x-server", e.Message);
        Assert.Contains("mcp_servers", e.Message);
        if (value.StartsWith('"') && value.Length > 2)
        {
            Assert.Contains(value.Trim('"'), e.Message);
        }
    }

    [Fact]
    public void A_server_mapped_read_only_or_to_an_app_profile_matches_no_pack()
    {
        var servers = ProjectConfig.Parse("""{ "mcp_servers": { "docs": "read-only", "opaque": "app:publish" } }""").McpServers;
        var policy = RemoteWritePolicy.With(RemoteWritePolicy.KnownPacks.Values.ToArray());
        Assert.Null(policy.McpJudge("mcp__docs__write_thing", _ => "", servers));
        Assert.Null(policy.McpJudge("mcp__opaque__write_thing", _ => "", servers));
    }

    [Fact]
    public void A_bad_mcp_server_value_fails_the_project_lookup()
    {
        // The hook route turns this into HTTP 500 when enforcing (the shim exits 2): every call refused.
        _root.Write("bad/.agentic/project.json", """{ "project": { "id": "b" }, "mcp_servers": { "example": "writer" } }""");
        var e = Assert.Throws<FormatException>(() => new ProjectLocator(_paths).Find(_root.Host("bad")));
        Assert.Contains("example", e.Message);
    }

    [Theory]
    [InlineData("mcp__example__do_thing", "\"example\"", "mcp_servers")]
    [InlineData("mcp__plugin_github_github__get_me", "plugin_github_github", "enable the pack github")]
    [InlineData("FutureTool", "\"FutureTool\"", "built-in tool table")]
    [InlineData("mcp__example", "mcp__example", "mcp__<server>__<tool>")]
    [InlineData("mcp__scheduled-tasks__list_scheduled_tasks", "list_scheduled_tasks", "lists scheduled tasks")]
    public void Core_tools_refusals_name_what_was_seen_and_the_fix(string tool, string seen, string fix)
    {
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", tool, []);
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains(seen, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(fix, verdict.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Agent", "isolation", "remote", "isolation \"remote\"", "sessions-out")]
    [InlineData("mcp__terminal__open_terminal_tab", "cwd", "D:\\elsewhere", "\"D:\\elsewhere\"", "Drop cwd")]
    [InlineData("mcp__ccd_session__start_session", "workspace", "w", "the key workspace", "sessions-out")]
    public void Core_tools_refusals_of_an_input_name_what_was_seen(string tool, string key, string value, string seen, string fix)
    {
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", tool, new() { [key] = value });
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains(seen, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(fix, verdict.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/home/someone/example", "/home/someone/example/", Decision.None)]
    [InlineData("/home/someone/example", "/home/someone/Example", Decision.Deny)]
    [InlineData("C:\\Users\\someone\\example", "c:/users/someone/EXAMPLE/", Decision.None)]
    [InlineData("/Users/someone/src/example", "/Users/someone/src\\example", Decision.Deny)]
    [InlineData("/Users/someone/src/example/", "/Users/someone/src/example", Decision.None)]
    [InlineData("/Users/someone/src/example", "/Users/someone/src/example//", Decision.Deny)]
    [InlineData("D:\\", "D:", Decision.Deny)]
    [InlineData("D:\\", "d:/", Decision.None)]
    [InlineData("D:\\example", "D:example", Decision.Deny)]
    [InlineData("D:\\example", "\\example", Decision.Deny)]
    public void The_terminal_cwd_follows_the_host_path_rules(string hookCwd, string cwd, Decision expect)
    {
        var context = Context("s", "mcp__terminal__open_terminal_tab", new() { ["cwd"] = cwd }, "PreToolUse", hookCwd);
        var verdict = new Dispatcher([new ToolsRule(RemoteWritePolicy.Core)], new NullAuditSink()).Evaluate(context).Verdicts.Single();
        Assert.Equal(expect, verdict.Decision);
    }

    [Theory]
    [InlineData("""{ "cwd": "/home/someone/example", "cwd": "/home/someone/other" }""", Decision.Deny)]
    [InlineData("""{ "cwd": "/home/someone/other", "cwd": "/home/someone/example" }""", Decision.Deny)]
    [InlineData("""{ "cwd": "/home/someone/example", "CWD": "/home/someone/example" }""", Decision.None)]
    public void The_terminal_cwd_reads_every_key_that_matches(string input, Decision expect)
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"mcp__terminal__open_terminal_tab\",\"cwd\":\"/home/someone/example\",\"tool_input\":" + input + "}";
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), _paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), null);
        var verdict = new Dispatcher([new ToolsRule(RemoteWritePolicy.Core)], new NullAuditSink()).Evaluate(context).Verdicts.Single();
        Assert.Equal(expect, verdict.Decision);
    }

    [Fact]
    public void Core_tools_caps_a_long_name_in_a_reason()
    {
        var name = "Future" + new string('x', 5000);
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", name, []);
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.DoesNotContain(name, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(AppTargets.Shown(name), verdict.Reason, StringComparison.Ordinal);
    }

    // Through the dispatcher, as the service runs rules: a rule's effects (claims) apply only there.
    private RuleVerdict Run(IRule rule, string session, string tool, Dictionary<string, string> input, string hookEvent = "PreToolUse") =>
        new Dispatcher([rule], new NullAuditSink()).Evaluate(Context(session, tool, input, hookEvent, _root.HostRoot)).Verdicts.Single();

    private HookContext Context(string session, string tool, Dictionary<string, string> input, string hookEvent, string cwd)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = session,
            ["tool_name"] = tool,
            ["cwd"] = cwd,
            ["tool_input"] = input,
        }, RwJson.Default.DictionaryStringObject);
        var payload = HookPayload.Parse(json, hookEvent);
        return new HookContext(payload, _paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(),
            new ProjectLocator(_paths).Find(cwd));
    }
}

/// <summary>Runs <see cref="ProjectRulesTests"/> with no other test class beside it.</summary>
[CollectionDefinition(nameof(ProjectRulesTests), DisableParallelization = true)]
public sealed class ProjectRulesCollection;
