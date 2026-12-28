using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// The claims rule leaves out the text a command only carries, heredoc bodies first. The lines after
/// a bit shift, a here-string or a heredoc that closed are commands and stay (2026-12-28). The commit
/// message rule reads heredocs the same way: core/commit-message.json, cm-026 on.
/// </summary>
public sealed class CarriedHeredocsTests
{
    private const string Commit = "git commit -m x";

    [Theory]
    [InlineData("n=$((1 << bits))")]
    [InlineData("b[1<<k]=1")]
    [InlineData("cat > n.md <<END-OF\ntext\nEND-OF")]
    [InlineData("cat > n.md <<E'O'F\ntext\nEOF")]
    [InlineData("grep -c x <<<word")]
    [InlineData("grep -n '<<EOF' run.sh")]
    [InlineData("sed -i '/^<<<<<<< HEAD$/d' a.txt")]
    public void The_claims_rule_reads_the_commit_after(string before) =>
        Assert.Contains("git commit", ClaimsAnalysis.RemoveProseText(before + "\n" + Commit), StringComparison.Ordinal);

    [Theory]
    [InlineData("cat > n.md <<EOF\n" + Commit + "\nEOF")]
    [InlineData("cat > n.md <<END-OF\n" + Commit + "\nEND-OF")]
    [InlineData("n=$((1 << bits))\ncat > n.md <<'EOF'\n" + Commit + "\nEOF")]
    public void A_commit_written_in_a_note_is_no_commit(string command) =>
        Assert.DoesNotContain("git commit", ClaimsAnalysis.RemoveProseText(command), StringComparison.Ordinal);

    [Theory]
    [InlineData("cat <<EOF > n.md\nx\nEOF\nls", "cat <<EOF > n.md\nls")]
    [InlineData("cat <<EOF\ngit status", "cat <<EOF")]
    public void Only_the_body_and_its_closing_line_go(string command, string kept) =>
        Assert.Equal(kept, ClaimsAnalysis.RemoveProseText(command));

    [Theory]
    [InlineData("git commit -F - <<EOF\na\nb\nEOF\nls", "a\nb\n")]
    [InlineData("git commit -F - <<EOF\na\nb", "a\nb")]
    public void The_message_is_the_body_without_its_closing_line(string command, string message) =>
        Assert.Equal([message], CommitAnalysis.MessageText(command, _ => null));

    [Fact]
    public void A_quoted_delimiter_inside_a_message_leaves_its_quotes_paired() =>
        Assert.Equal("git commit -m '' -- a.md", ClaimsAnalysis.RemoveProseText("git commit -m \"$(cat <<\"EOF\"\nx\nEOF\n)\" -- a.md").Replace("  ", " ", StringComparison.Ordinal));
}
