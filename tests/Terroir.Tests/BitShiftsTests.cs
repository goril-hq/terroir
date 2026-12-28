using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>The limits of <see cref="BitShifts"/>; what it reads is proved by the vectors (ip-532 on).</summary>
public sealed class BitShiftsTests
{
    [Fact]
    public void Past_its_reading_limit_every_shift_mark_is_a_shift()
    {
        // Each opener reads to the end and closes nothing: the limit is met well before the last one.
        var text = string.Concat(Enumerable.Repeat("$[ ", 4000)) + "cat <<EOF";
        var shifts = new BitShifts(text);
        var mark = text.IndexOf("<<", StringComparison.Ordinal);
        Assert.False(shifts.Holds(mark));

        for (var i = 0; i < mark; i++)
        {
            shifts.Open(i);
        }

        Assert.True(shifts.Holds(mark));
    }

    [Theory]
    [InlineData("b[1<<k]=1")]
    [InlineData("((i=1<<k))")]
    public void The_join_reads_the_lines_after_a_shift_as_commands(string shift)
    {
        // In a heredoc's body the pair would be removed; in single quotes it stays.
        var text = shift + "\nx='a\\\nb'";

        Assert.Equal(text, ShellParser.JoinContinuations(text));
    }

    [Theory]
    [InlineData("cat <<E'O'F\n$(ls)\nEOF", false)]
    [InlineData("cat <<E\\OF\n$(ls)\nEOF", false)]
    [InlineData("cat <<E.x\n$(ls)\nE.x", true)]
    public void A_body_runs_its_substitutions_unless_the_delimiter_is_quoted_anywhere(string text, bool opaque) =>
        Assert.Equal(opaque, ShellParser.AllPipelines(ShellParser.Split(text, bash: true)).Any(p => p.Opaque));

    [Fact]
    public void Past_the_nesting_limit_every_shift_mark_is_a_shift()
    {
        var text = "((" + string.Concat(Enumerable.Repeat("${", 100_000)) + "1<<k";
        var shifts = new BitShifts(text);

        shifts.Open(0);

        Assert.True(shifts.Holds(text.IndexOf("<<", StringComparison.Ordinal)));
    }
}
