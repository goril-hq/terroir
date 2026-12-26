using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// The bash text as bash reads it, line continuations joined (ShellParser.JoinContinuations): where
/// a pair is removed and where it stays. The vectors judge whole commands; these pin the join itself,
/// where a reader that joins more (the git call reader) would hide a mistake.
/// </summary>
public class JoinContinuationsTests
{
    public static TheoryData<string, bool, string> Cases() => new()
    {
        { "gi\\\nt push", false, "git push" },
        { "gi\\\r\nt push", false, "git push" },
        { "echo \"a\\\nb\"", false, "echo \"ab\"" },
        { "echo 'a\\\nb'\ngi\\\nt", false, "echo 'a\\\nb'\ngit" },
        // A comment keeps its pair and holds no quote or heredoc opener.
        { "echo hi # c \\\ngit push", false, "echo hi # c \\\ngit push" },
        { "# don't\ngi\\\nt", false, "# don't\ngit" },
        { "# <<'EOF'\ngi\\\nt", false, "# <<'EOF'\ngit" },
        { "echo ${#x}\\\ny", false, "echo ${#x}y" },
        { "echo ${x:- #} ; gi\\\nt", false, "echo ${x:- #} ; git" },
        { "echo ${x/ #/} ; gi\\\nt", false, "echo ${x/ #/} ; git" },
        { "echo `true #` ; gi\\\nt", false, "echo `true #` ; git" },
        // A shift in arithmetic opens no heredoc.
        { "echo $((x<<'y'))\ngi\\\nt", false, "echo $((x<<'y'))\ngit" },
        { "((x<<'y'))\ngi\\\nt", false, "((x<<'y'))\ngit" },
        // Heredoc bodies: an unquoted one joins, a quoted one only when asked.
        { "cat <<E\ngi\\\nt\nE\ngi\\\nt", false, "cat <<E\ngit\nE\ngit" },
        { "cat <<'E'\ngi\\\nt\nE\ngi\\\nt", false, "cat <<'E'\ngi\\\nt\nE\ngit" },
        { "bash <<'E'\ngi\\\nt\nE\ngi\\\nt", true, "bash <<'E'\ngit\nE\ngit" },
        // Any delimiter word: escaped, quoted, dotted; the body ends at the whole delimiter.
        { "cat <<\\E\nit's\nE\ngi\\\nt", false, "cat <<\\E\nit's\nE\ngit" },
        { "cat <<'E.x'\nit's\nE.x\ngi\\\nt", false, "cat <<'E.x'\nit's\nE.x\ngit" },
        { "cat <<E.x\nE\na\\\nb\nE.x\ngi\\\nt", false, "cat <<E.x\nE\nab\nE.x\ngit" },
        { "cat <<\"E x\"\na\\\nb\nE x\ngi\\\nt", false, "cat <<\"E x\"\na\\\nb\nE x\ngit" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Joins_where_bash_joins(string text, bool quotedHeredocs, string expected) =>
        Assert.Equal(expected, ShellParser.JoinContinuations(text, quotedHeredocs));

    // The join rests on models (comments, quotes, heredoc openers): the text with every pair removed is read
    // too, whenever it differs from the join.
    public static TheoryData<string, string[]> JoiningCases() => new()
    {
        { "ls # don't", ["ls # don't"] },
        { "git log \\\n --oneline # it's fine", ["git log  --oneline # it's fine"] },
        { "echo ${x:- #} ; gi\\\nt push", ["echo ${x:- #} ; git push"] },
        { "echo `true #` ; gi\\\nt push", ["echo `true #` ; git push"] },
        { "ls # it's\necho ${x:- #} ; gi\\\nt push", ["ls # it's\necho ${x:- #} ; git push"] },
        { "echo 'a\\\nb' # c", ["echo 'a\\\nb' # c", "echo 'ab' # c"] },
        { "echo a # c \\\ngit push", ["echo a # c \\\ngit push", "echo a # c git push"] },
        // No # needed: a model the text defeats elsewhere (a quote nested in a substitution).
        { "echo \"$(echo \"'\")\" ; gi\\\nt", ["echo \"$(echo \"'\")\" ; gi\\\nt", "echo \"$(echo \"'\")\" ; git"] },
        { "'gi\\\nt' push", ["'gi\\\nt' push", "'git' push"] },
    };

    [Theory]
    [MemberData(nameof(JoiningCases))]
    public void Reads_the_text_with_every_pair_removed_when_it_differs(string text, string[] expected) =>
        Assert.Equal(expected, ShellParser.Joinings(text));

    // The git call reader serves rules of its own (git configuration, R8): it reads both readings
    // itself, not only through remote-writes' second judgement. Only the text with every pair
    // removed reads a call here (the pair is in single quotes): what that reading adds is seen.
    [Theory]
    [InlineData("'gi\\\nt' push origin main # c")]
    [InlineData("'gi\\\nt' push origin main # it's")]
    public void The_git_call_reader_reads_the_text_with_every_pair_removed(string text) =>
        Assert.Contains(GitCallAnalysis.Calls(new string(text.AsSpan()), "bash"), c => c.Verb == "push");
}
