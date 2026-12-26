using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// A pattern that runs out of time inside the remote-writes analysis (a busy machine, or a command
/// padded to megabytes) refuses the command: it was swallowed as "nothing found", so a push hidden
/// behind an alias or a variable passed. The eval-words test is given a one-tick time limit, which
/// stands for the load; it runs alone, since the limit is process-wide while it holds.
/// </summary>
[Collection(nameof(AnalyzerTimeoutTests))]
public class AnalyzerTimeoutTests
{
    [Theory]
    [InlineData("alias g=git\ng push origin main")]
    [InlineData("shopt -s expand_aliases\nalias g=git\ng push origin main")]
    [InlineData("x=git; $x push origin main")]
    public void A_pattern_timeout_inside_the_analysis_refuses_the_command(string command)
    {
        var dispatcher = new Dispatcher([new RemoteWritesRule(RemoteWritePolicy.Core)], new NullAuditSink());
        var timeouts = 0;
        void Count(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is RegexMatchTimeoutException t && t.Pattern == ShellPatterns.EvalWords)
            {
                Interlocked.Increment(ref timeouts);
            }
        }

        DispatchResult result;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            using (Ps.WithTimeout(ShellPatterns.EvalWords, true, TimeSpan.FromTicks(1)))
            {
                result = dispatcher.Evaluate(Context(command));
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.True(timeouts > 0, "the eval-words pattern did not run out of time: the test forced nothing");
        Assert.Equal(Decision.Deny, result.Decision);
    }

    // Each entry point on its own: the rule calls them in turn, so one that fails open would be
    // hidden by the next one refusing.
    [Fact]
    public void Each_entry_point_of_the_analysis_refuses_on_a_pattern_timeout()
    {
        const string command = "x=git; $x push origin main";
        Assert.True(new RemoteWriteAnalyzer(p => p).IsStrictlyReadOnly("git show HEAD", "bash"));
        using (Ps.WithTimeout(ShellPatterns.EvalWords, true, TimeSpan.FromTicks(1)))
        {
            Assert.Contains("could not be read", new RemoteWriteAnalyzer(p => p).UnreadableRunReason(command, "bash"));
            Assert.Contains("could not be read", new RemoteWriteAnalyzer(p => p).PosixRuns(command).Unreadable);
            Assert.Throws<RegexMatchTimeoutException>(() => new RemoteWriteAnalyzer(p => p).ScriptRuns(command, "bash"));
            Assert.False(new RemoteWriteAnalyzer(p => p).IsStrictlyReadOnly("git show HEAD", "bash"));
        }
    }

    // A timed-out eval test is kept for the command: the readers after the first do not run it again.
    [Fact]
    public void A_failed_eval_test_is_kept_and_the_next_reader_refuses_without_running_it_again()
    {
        const string command = "x=git; $x push origin main";
        var analyser = new RemoteWriteAnalyzer(p => p);
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        void Count(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is RegexMatchTimeoutException)
            {
                lock (seen)
                {
                    seen.Add(e.Exception);
                }
            }
        }

        using (Ps.WithTimeout(ShellPatterns.EvalWords, true, TimeSpan.FromTicks(1)))
        {
            AppDomain.CurrentDomain.FirstChanceException += Count;
            try
            {
                Assert.Contains("Split it into shorter commands", analyser.UnreadableRunReason(command, "bash"));
                int afterFirst;
                lock (seen)
                {
                    afterFirst = seen.Count;
                }

                Assert.Contains("could not be read", analyser.PosixRuns(command).Unreadable);
                lock (seen)
                {
                    Assert.Equal(afterFirst, seen.Count);
                }
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= Count;
            }
        }
    }

    // A command holding none of the words the eval test looks for never runs its pattern: a long
    // command of plain text costs no pattern over its whole length there.
    [Fact]
    public void A_command_without_eval_words_never_runs_the_eval_pattern()
    {
        var dispatcher = new Dispatcher([new RemoteWritesRule(RemoteWritePolicy.Core)], new NullAuditSink());
        using (Ps.WithTimeout(ShellPatterns.EvalWords, true, TimeSpan.FromTicks(1)))
        {
            Assert.Equal(Decision.None, dispatcher.Evaluate(Context("git status && git diff")).Decision);
        }
    }

    private static HookContext Context(string command)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = "Bash",
            ["cwd"] = Path.GetTempPath(),
            ["tool_input"] = new Dictionary<string, string> { ["command"] = command },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }
}

/// <summary>Runs <see cref="AnalyzerTimeoutTests"/> with no other test class beside it.</summary>
[CollectionDefinition(nameof(AnalyzerTimeoutTests), DisableParallelization = true)]
public sealed class AnalyzerTimeoutCollection;
