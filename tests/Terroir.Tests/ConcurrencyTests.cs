using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Cli;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;
using Xunit.Abstractions;

namespace Terroir.Tests;

/// <summary>
/// Calls judged at the same time (audit TEST-02): the readers' shared caches, the claims and the kill
/// switch under parallel hook calls, and the audit file under parallel writers. In a collection of its
/// own, so nothing else runs beside it.
/// </summary>
[Collection("Concurrency")]
public sealed class ConcurrencyTests(ITestOutputHelper output)
{
    private const int Workers = 16;
    private const int CacheRounds = 20_000;
    private const int SharedRounds = 1_000;
    private const int CallsPerClient = 200;
    private const string FlipReason = "flipped by the test";
    private static readonly TimeSpan FlipEvery = TimeSpan.FromMilliseconds(5);

    // For a hang only: far beyond any real run, below the time a CI job may take.
    private static readonly TimeSpan HangLimit = TimeSpan.FromMinutes(20);

    /// <summary>
    /// Every worker judges every vector once, in an order of its own. One pass, not three: this runs in a
    /// job CI requires, three took nearly 4 minutes, and one already shows a wide race. A narrow one is
    /// the work of <see cref="Shared_reader_caches_never_answer_for_another_text"/>.
    /// A loaded machine may meet a time limit, which the guard refuses by design: such a call is set
    /// aside and judged again alone, where it must match. Any other difference fails.
    /// </summary>
    [Fact]
    public void Parallel_replay_matches_the_sequential_verdicts()
    {
        var disposables = new List<IDisposable>();
        try
        {
            var calls = new List<(string Id, Func<VectorVerdict> Judge, string Baseline)>();
            foreach (var relative in VectorCorpus.CallFiles())
            {
                var fixture = new HostFixture("terroir-parallel-");
                disposables.Add(fixture);
                var data = new TempDir();
                disposables.Add(data);
                var vectors = VectorCorpus.Calls(relative, fixture);
                var service = VectorCorpus.Service(relative, fixture, data.Path);
                foreach (var v in vectors)
                {
                    VectorVerdict Judge() => VectorCorpus.Judge(service.Rules, v.Json, service.Resolver, fixture, annotate: true);
                    var first = Judge();
                    calls.Add(($"{relative} {v.Id}", Judge, (first.IsTimeLimit ? Judge() : first).Text));
                }
            }

            Assert.NotEmpty(calls);
            Assert.DoesNotContain(calls, c => c.Baseline.StartsWith("exception", StringComparison.Ordinal));

            var mismatches = new ConcurrentQueue<string>();
            var aside = new ConcurrentQueue<(string Id, Func<VectorVerdict> Judge, string Baseline)>();
            RunTogether(worker =>
            {
                // The same order from one run to the next.
                var order = calls.ToArray();
                new Random(worker).Shuffle(order);
                foreach (var call in order)
                {
                    var got = call.Judge();
                    if (got.Text == call.Baseline)
                    {
                        continue;
                    }

                    if (got.IsTimeLimit)
                    {
                        aside.Enqueue(call);
                    }
                    else
                    {
                        mismatches.Enqueue($"{call.Id} baseline [{call.Baseline}] got [{got.Text}] (worker {worker}): {got.Reasons}");
                    }
                }
            });
            output.WriteLine($"{calls.Count} calls, each judged {Workers} times in parallel; {aside.Count} met a time limit and were judged again alone");
            foreach (var (id, judge, baseline) in aside)
            {
                var again = judge().Text;
                if (again != baseline)
                {
                    mismatches.Enqueue($"{id} baseline [{baseline}] got [{again}] judged again alone, after a time limit");
                }
            }

            Assert.True(mismatches.IsEmpty, $"{mismatches.Count} verdicts differ from the sequential pass:\n" + string.Join("\n", mismatches.Take(50)));
        }
        finally
        {
            disposables.ForEach(d => d.Dispose());
        }
    }

    /// <summary>
    /// The readers keep the last text they read with its answer, for every call of the process. A few
    /// short texts, read by 16 workers thousands of times, make them meet inside that cache: an answer
    /// published apart from its text is given for another one. Each reader runs alone, so its own cache
    /// is the one under load.
    /// </summary>
    [Theory]
    [InlineData("git calls")]
    [InlineData("written files")]
    [InlineData("quotes")]
    [InlineData("nested quotes")]
    public void Shared_reader_caches_never_answer_for_another_text(string reader)
    {
        // Told apart by verb, target, quotes and length: a map of a shorter text is out of range too.
        string[] texts =
        [
            "git push origin main",
            "git status > a.txt",
            "echo \"git push\" > b.txt",
            "git -C repos/one log -3 | tee c.txt",
            "echo 'push' \"$(git push \"origin\" main)\"",
            "ls; git commit -m 'git push' && rm d.txt",
        ];
        Func<string, string> read = reader switch
        {
            "git calls" => t => string.Join(';', GitCallAnalysis.Calls(t, "bash").Select(c => c.Verb + " " + string.Join(' ', c.Args))),
            "written files" => t => string.Join(';', ShellWrites.Targets(t)),
            "quotes" => t => ShellWrites.SurelyOutsideQuotes(t, "push", "bash") + " " + ShellWrites.AllInsideQuotes(t, "push", "powershell"),
            _ => t => string.Join(',', ShellWrites.NestedQuoteMapOf(t)),
        };
        var expected = texts.Select(read).ToArray();
        Assert.True(expected.Distinct().Count() > 1, "one answer for every text shows nothing");

        var wrong = new ConcurrentQueue<string>();
        var aside = new ConcurrentQueue<int>();
        var count = 0;
        RunTogether(worker =>
        {
            for (var round = 0; round < CacheRounds; round++)
            {
                var i = (round + worker) % texts.Length;
                string got;
                try
                {
                    got = read(texts[i]);
                }
                catch (RegexMatchTimeoutException)
                {
                    // A loaded machine, not a race: read again below, alone.
                    aside.Enqueue(i);
                    continue;
                }
                catch (Exception e)
                {
                    got = e.GetType().Name;
                }

                if (got != expected[i] && Interlocked.Increment(ref count) <= 10)
                {
                    wrong.Enqueue($"{texts[i]}: expected [{expected[i]}] got [{got}]");
                }
            }
        });

        output.WriteLine($"{reader}: {Workers * CacheRounds} reads, {aside.Count} met a time limit and were read again alone");
        Assert.All(aside, i => Assert.Equal(expected[i], read(texts[i])));
        Assert.True(count == 0, $"{count} of {Workers * CacheRounds} answers belong to another text:\n" + string.Join("\n", wrong));
    }

    /// <summary>
    /// A command two calls hold at once: every worker reads the same new text at the same moment, so all but
    /// one meet its assignments in the reader's cache while the first uses them. What the cache keeps must
    /// be complete: a regex match fills in its groups when first read, and a second reader met them empty
    /// (a NullReferenceException, so a refusal of a plain command).
    /// </summary>
    [Fact]
    public void One_command_read_by_every_worker_at_once_is_read_whole()
    {
        static string Text(int round) =>
            $"$a{round} = 'one'\n$b{round} = \"$a{round}\\x\"\n$c{round} += 2\n$t{round} = 'C:\\tools\\x.exe'\n& $t{round} -v $b{round}";
        static string Read(string text) => PsIndirection.Rewrite(text, out var unreadable) + "|" + unreadable;

        // Read alone, first; the last text of all leaves none of them in a cache.
        var expected = Enumerable.Range(0, SharedRounds).Select(r => Read(Text(r))).ToArray();
        Read("ls");

        var wrong = new ConcurrentQueue<string>();
        var aside = new ConcurrentQueue<int>();
        using var together = new Barrier(Workers);
        RunTogether(_ =>
        {
            for (var round = 0; round < SharedRounds; round++)
            {
                var text = Text(round);
                together.SignalAndWait(HangLimit);
                string got;
                try
                {
                    got = Read(text);
                }
                catch (RegexMatchTimeoutException)
                {
                    // A loaded machine, not a race: read again below, alone.
                    aside.Enqueue(round);
                    continue;
                }
                catch (Exception e)
                {
                    got = e.GetType().Name;
                }

                if (got != expected[round])
                {
                    wrong.Enqueue($"round {round}: expected [{expected[round]}] got [{got}]");
                }
            }
        });

        output.WriteLine($"{Workers * SharedRounds} reads, {wrong.Count} wrong, {aside.Count} met a time limit and were read again alone");
        Assert.All(aside, r => Assert.Equal(expected[r], Read(Text(r))));
        Assert.True(wrong.IsEmpty, $"{wrong.Count} of {Workers * SharedRounds} reads differ from the text read alone:\n" + string.Join("\n", wrong.Take(10)));
    }

    /// <summary>
    /// 16 clients and a kill switch turned on and off, against one service. A rule that fails is an error,
    /// except when a pattern met its time limit, which a loaded machine gives by design: such a call is
    /// set aside and sent again alone, where it must get the answer its claim calls for. A rule that fails
    /// on a read is not visible here: the dispatcher lets a read pass.
    /// </summary>
    [Fact]
    public async Task Hook_calls_with_control_changes_in_flight()
    {
        using var root = new HostFixture("terroir-parallel-");
        using var data = new TempDir();
        root.Write(".agentic/project.json", """
            {
              "project": { "id": "sample", "root": "" },
              "rules": {
                "claims": {
                  "resources": [ { "match": "^repos/(?<name>[^/]+)", "resource": "checkout-${name}" } ],
                  "text_resources": [ { "match": "repos[\\\\/](?<name>[\\w.-]+)", "resource": "checkout-${name}" } ]
                }
              }
            }
            """);
        var variables = new Dictionary<string, string>
        {
            [DataRoot.OverrideVariable] = data.Path,
            [Service.ModeVariable] = "enforce",
        };
        if (!OperatingSystem.IsWindows())
        {
            variables[PathMap.Variable] = $"{root.HostRoot}={root.Local}";
        }

        var url = $"http://127.0.0.1:{ServiceTestKit.FreePort()}";
        await using var app = Service.Build(
            new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, root.Local, variables),
            new ServiceListen(null, url), ServiceInstall.Manual, [root.HostRoot]);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(url) };

        // Every client has its connection before the first call, so the first writes meet.
        await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => client.GetStringAsync("/health")));

        var answers = new ConcurrentQueue<Answer>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clients = Enumerable.Range(0, Workers).Select(c => Task.Run(async () =>
        {
            await start.Task;
            for (var n = 0; n < CallsPerClient; n++)
            {
                answers.Enqueue(await Post(client, CallOf(root, c, n)));
            }
        })).ToArray();

        // The user's own control changes, made beside the service on its data root.
        var control = new ControlStore(data.Path);
        using var done = new CancellationTokenSource();
        var flips = 0;
        var flipper = Task.Run(async () =>
        {
            // A change that takes longer than the period is followed by the next one at once.
            using var timer = new PeriodicTimer(FlipEvery);
            await start.Task;
            while (!done.IsCancellationRequested)
            {
                await timer.WaitForNextTickAsync();
                control.Change(flips % 2 == 0 ? "kill" : "resume", null, null, "user", FlipReason);
                flips++;
            }
        });

        start.SetResult();

        // Every error of both, so one never hides the other.
        var errors = new List<Exception>();
        var allClients = Task.WhenAll(clients);
        await allClients.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        errors.AddRange(allClients.Exception?.InnerExceptions ?? []);
        await done.CancelAsync();
        await flipper.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        errors.AddRange(flipper.Exception?.InnerExceptions ?? []);
        if (errors.Count > 0)
        {
            throw new AggregateException("the clients' errors, then the control changes'", errors);
        }

        var unrecorded = answers.Count(a => a.Text.Contains("could not be recorded", StringComparison.Ordinal));
        var aside = answers.Where(a => a.MetPatternLimit).ToArray();
        var judged = answers.Where(a => !a.MetPatternLimit).ToArray();
        output.WriteLine($"{answers.Count} calls, {flips} control changes: " +
            $"{answers.Count(a => a.Passed)} passed, {answers.Count(a => a.Is("deny", "core.kill-switch"))} stopped by the kill switch, " +
            $"{answers.Count(a => a.Is("ask", "core.claims"))} claims asks ({unrecorded} could not be recorded), " +
            $"{answers.Count(a => a.Text.Contains(ControlState.Unreadable.Reason, StringComparison.Ordinal))} stopped because the control state could not be read, " +
            $"{aside.Length} met a pattern's time limit and were sent again alone");

        Assert.Equal(Workers * CallsPerClient, answers.Count);
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.Status));
        AssertNone("a rule that failed", judged.Where(a => a.Text.Contains("the rule itself failed", StringComparison.Ordinal)));
        AssertNone("an answer that is neither {}, a kill-switch deny nor a claims ask",
            judged.Where(a => !a.Passed && !a.Is("deny", "core.kill-switch") && !a.Is("ask", "core.claims")));
        AssertNone("a claim that could not be recorded for another reason than the wait for the lock",
            judged.Where(a => a.Text.Contains("could not be recorded", StringComparison.Ordinal)
                && !a.Text.Contains($"could not be recorded ({nameof(TimeoutException)})", StringComparison.Ordinal)));
        AssertNone("a read that did not pass", judged.Where(a => a.Call.Writes is null && !a.Passed));

        // The run met what it is about: work stopped, and a checkout held by another session.
        Assert.Contains(answers, a => a.Is("deny", "core.kill-switch") && a.Text.Contains(FlipReason, StringComparison.Ordinal));
        Assert.Contains(answers, a => a.Is("ask", "core.claims"));

        // One winner per checkout: the only session ever let write there, and the one its claim names. The
        // sessions compete for a free checkout only at the start of a run, before its first claim; the
        // race itself is covered by ProjectRulesTests, round after round.
        var claims = new FileClaimStore(Path.Combine(data.Path, "claims", "sample"));
        foreach (var checkout in Checkouts)
        {
            var writers = answers.Where(a => a.Call.Writes == checkout && a.Passed).Select(a => a.Call.Session).Distinct().Order().ToArray();
            Assert.True(writers.Length == 1, $"{checkout}: {writers.Length} sessions were let write ({string.Join(", ", writers)})");
            Assert.Equal(writers[0], claims.Read(checkout)?.Session);
        }

        // With nothing else running, a change made beside the service is seen by the very next call.
        var edit = answers.First(a => a.Call.Tool == "Edit" && a.Passed).Call;
        var look = answers.First(a => a.Call.Tool == "Read").Call;
        control.Change("kill", null, null, "user", FlipReason);
        var stopped = await Post(client, edit);
        Assert.True(stopped.Is("deny", "core.kill-switch") && stopped.Text.Contains(FlipReason, StringComparison.Ordinal), stopped.Describe());
        Assert.Equal("{}", (await Post(client, look)).Text);
        control.Change("resume", null, null, "user", FlipReason);
        Assert.Equal("{}", (await Post(client, edit)).Text);

        // The calls set aside, sent again alone, with one of each kind so that this runs every time. Work
        // is not stopped any more: only a write in a checkout another session holds is asked.
        foreach (var call in aside.Select(a => a.Call).Concat(answers.Select(a => a.Call).DistinctBy(c => (c.Tool, c.Session, c.Writes))))
        {
            var again = await Post(client, call);
            var free = call.Writes is null || claims.Read(call.Writes)?.Session == call.Session;
            Assert.True(free ? again.Passed : again.Is("ask", "core.claims"), $"sent again alone, {(free ? "{}" : "a claims ask")} expected:\n{again.Describe()}");
        }
    }

    // The replay sets such a refusal aside. core.autonomy goes on after the sentence, so its full stop is gone.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_replay_knows_a_time_limit_wherever_the_sentence_stands(bool goesOn)
    {
        static string Refusal(Exception e, bool goesOn) => "[core.autonomy] " +
            (goesOn ? RemoteWriteAnalyzer.FailedReason(e).TrimEnd('.') + ": row R11 needs the user's approval." : RemoteWriteAnalyzer.FailedReason(e));

        Assert.True(new VectorVerdict("deny", Refusal(new RegexMatchTimeoutException(), goesOn)).IsTimeLimit);
        Assert.False(new VectorVerdict("deny", Refusal(new NullReferenceException(), goesOn)).IsTimeLimit);
    }

    [Fact]
    public void Only_a_pattern_past_its_time_limit_excuses_a_rule_that_failed()
    {
        const string limit = "the rule itself failed: RegexMatchTimeoutException: a message";
        const string failed = "the rule itself failed: IOException: a message";
        var unread = RemoteWriteAnalyzer.FailedReason(new RegexMatchTimeoutException());

        Assert.True(Refused(("core.autonomy", limit)).MetPatternLimit);
        Assert.True(Refused(("core.autonomy", unread)).MetPatternLimit);
        Assert.True(Refused(("core.kill-switch", FlipReason), ("core.autonomy", limit)).MetPatternLimit);

        Assert.False(Refused(("core.autonomy", failed)).MetPatternLimit);
        Assert.False(Refused(("core.autonomy", limit), ("core.claims", failed)).MetPatternLimit);
        Assert.False(Refused(("core.autonomy", limit), ("core.autonomy", "a refusal of its own")).MetPatternLimit);
        Assert.False(Refused(("core.kill-switch", FlipReason)).MetPatternLimit);
        Assert.False(new Answer(new Call("", "Edit", "", null), HttpStatusCode.OK, "{}").MetPatternLimit);

        static Answer Refused(params (string Rule, string Reason)[] reasons) =>
            new(new Call("", "Edit", "", null), HttpStatusCode.OK, Dispatcher.HookOutput("PreToolUse",
                new DispatchResult(Decision.Deny, [.. reasons.Select(r => new RuleVerdict(r.Rule, Decision.Deny, r.Reason))])));
    }

    private static async Task<Answer> Post(HttpClient client, Call call)
    {
        using var response = await client.PostAsync("/hook/PreToolUse", new StringContent(call.Json, Encoding.UTF8, "application/json"));
        return new Answer(call, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Two sinks in one process share a static lock, so this proves the in-process case only: two
    /// processes writing one audit folder are not covered.
    /// </summary>
    [Fact]
    public void Audit_lines_are_whole_under_parallel_writers()
    {
        const int events = 5000;
        using var folder = new TempDir();
        var sinks = new[] { new JsonLinesAuditSink(folder.Path), new JsonLinesAuditSink(folder.Path) };
        var at = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var next = -1;
        RunTogether(_ =>
        {
            for (var n = Interlocked.Increment(ref next); n < events; n = Interlocked.Increment(ref next))
            {
                sinks[n % sinks.Length].Record(new AuditEvent(at, $"session-{n}", "PreToolUse", "Bash", "/work", new string('a', 64), n, "enforce", "ask", ["core.claims:ask"]));
            }
        });

        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(folder.Path)));

        Assert.Equal(events, lines.Length);
        var sessions = lines.Select(line =>
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.GetProperty("session").GetString();
        });
        Assert.Equal(events, sessions.Distinct().Count());
    }

    private static readonly string[] Checkouts = ["checkout-one", "checkout-two"];

    /// <summary>A call, its session, and the checkout it writes to (null for a read).</summary>
    private sealed record Call(string Json, string Tool, string Session, string? Writes);

    private sealed record Answer(Call Call, HttpStatusCode Status, string Text)
    {
        public bool Passed => Text == "{}";

        /// <summary>
        /// True when the answer is this decision for this rule's reason. A call the kill switch stops may
        /// carry the claims reason too; a reason of any other rule makes this false.
        /// </summary>
        public bool Is(string decision, string rule)
        {
            if (Status != HttpStatusCode.OK || Passed)
            {
                return false;
            }

            var (got, reasons) = Read();
            return got == decision
                && reasons.Any(r => r.Rule == rule)
                && reasons.All(r => r.Rule is "core.kill-switch" or "core.claims");
        }

        /// <summary>
        /// True when the call was refused because a pattern ran past its time limit. Another failure, or a
        /// reason of a rule that has none to give here, makes this false.
        /// </summary>
        public bool MetPatternLimit
        {
            get
            {
                if (Status != HttpStatusCode.OK || Passed)
                {
                    return false;
                }

                var reasons = Read().Reasons;
                var others = reasons.Where(r => !IsPatternLimit(r.Reason)).ToArray();
                return others.Length < reasons.Length
                    && others.All(r => r.Rule is "core.kill-switch" or "core.claims" && !r.Reason.StartsWith(RuleFailed, StringComparison.Ordinal));
            }
        }

        /// <summary>The call and its answer for a failure message, the reason whole and as the session reads it.</summary>
        public string Describe() =>
            $"{Status} {Call.Json}\n  {(Status != HttpStatusCode.OK || Passed ? Text : string.Join("\n  ", Read().Reasons.Select(r => $"[{r.Rule}] {r.Reason}")))}";

        private const string RuleFailed = "the rule itself failed";

        private static bool IsPatternLimit(string reason) =>
            reason.StartsWith($"{RuleFailed}: {nameof(RegexMatchTimeoutException)}:", StringComparison.Ordinal)
            || reason.Contains(RemoteWriteAnalyzer.FailedReason(new RegexMatchTimeoutException()).TrimEnd('.'), StringComparison.Ordinal);

        // The decision, and each rule's reason as DispatchResult.Reasons joins them.
        private (string? Decision, (string Rule, string Reason)[] Reasons) Read()
        {
            using var doc = JsonDocument.Parse(Text);
            var answer = doc.RootElement.GetProperty("hookSpecificOutput");
            var reasons = Regex.Matches(answer.GetProperty("permissionDecisionReason").GetString()!, @"(?ms)^\[([\w.-]+)\] ?(.*?)\s*(?=^\[[\w.-]+\]|\z)");
            return (answer.GetProperty("permissionDecision").GetString(), [.. reasons.Select(m => (m.Groups[1].Value, m.Groups[2].Value))]);
        }
    }

    // Four sessions of four clients. Each client's first call is an edit, and each checkout meets all
    // four sessions at once; then a file read, a commit and a shell read, and the other checkout.
    private static Call CallOf(HostFixture root, int client, int n)
    {
        var session = $"session-{client % 4}";
        var checkout = ((client / 4) + (n / 4)) % 2;
        var name = checkout == 0 ? "one" : "two";
        var (tool, input, writes) = (n % 4) switch
        {
            0 => ("Edit", new Dictionary<string, string> { ["file_path"] = root.Host("repos", name, "a.cs"), ["old_string"] = "a", ["new_string"] = "b" }, true),
            1 => ("Read", new Dictionary<string, string> { ["file_path"] = root.Host("repos", name, "a.cs") }, false),
            2 => ("Bash", new Dictionary<string, string> { ["command"] = $"git -C repos/{name} commit -m \"fix: a typo\"" }, true),
            _ => ("Bash", new Dictionary<string, string> { ["command"] = $"git -C repos/{name} log -3" }, false),
        };
        var json = JsonSerializer.Serialize(new { session_id = session, tool_name = tool, cwd = root.HostRoot, tool_input = input });
        return new Call(json, tool, session, writes ? Checkouts[checkout] : null);
    }

    private static void AssertNone(string what, IEnumerable<Answer> found)
    {
        var all = found.ToArray();
        Assert.True(all.Length == 0, $"{all.Length} times {what}:\n" + string.Join("\n", all.Take(10).Select(a => a.Describe())));
    }

    // One thread per worker, let go together. A worker's exception fails the test, and so does a worker
    // that never ends: the threads are background ones, so it does not hold the process either.
    private static void RunTogether(Action<int> work)
    {
        using var ready = new Barrier(Workers);
        var errors = new ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, Workers).Select(worker => new Thread(() =>
        {
            try
            {
                ready.SignalAndWait();
                work(worker);
            }
            catch (Exception e)
            {
                errors.Enqueue(e);
            }
        }) { IsBackground = true }).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }

        var end = Environment.TickCount64 + (long)HangLimit.TotalMilliseconds;
        var hung = threads.Count(thread => !thread.Join((int)Math.Max(0, end - Environment.TickCount64)));
        Assert.True(hung == 0, $"{hung} of {Workers} workers still ran after {HangLimit.TotalMinutes} minutes: a hang");

        if (!errors.IsEmpty)
        {
            throw new AggregateException(errors);
        }
    }
}

/// <summary>Runs <see cref="ConcurrencyTests"/> with no other test class beside it.</summary>
[CollectionDefinition("Concurrency", DisableParallelization = true)]
public sealed class ConcurrencyCollection;
