using System.Text.Json;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// CTRL-02: one deeply nested command must not end the service in a stack overflow. The count runs in
/// the dispatcher before any rule; the parser has its own bound for text it reads later (a script on
/// disk, an eval text). A stack overflow kills the test host, so run this class alone while it is red.
/// </summary>
public sealed class ShellNestingTests : IDisposable
{
    private readonly HostFixture _fixture = new("terroir-nesting-");
    private readonly TempDir _data = new();

    public void Dispose()
    {
        _fixture.Dispose();
        _data.Dispose();
    }

    private Dispatcher Service()
    {
        var control = new ControlStore(_data.Path);
        return new Dispatcher(
            ServiceRules.Build(control.Read, new ProjectAccessRule([], _fixture.Paths), RemoteWritePolicy.FromList(""),
                _ => new FileClaimStore(Path.Combine(_data.Path, "claims"))),
            new NullAuditSink())
        {
            // These tests judge verdicts, not speed: on a loaded CI runner the 4 s wall-clock
            // deadline turned an allowed long command into a refusal (CI of #75).
            Budget = TimeSpan.FromMinutes(2),
        };
    }

    private HookContext Context(string tool, string command, string? cwd = null)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = tool,
            ["cwd"] = cwd ?? _fixture.HostRoot,
            ["tool_input"] = new Dictionary<string, string> { ["command"] = command },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), _fixture.Paths,
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }

    [Fact]
    public void Deep_command_is_refused_without_crashing()
    {
        var command = "echo " + string.Concat(Enumerable.Repeat("$(", 20_000)) + "hi" + new string(')', 20_000);

        var result = Service().Evaluate(Context("Bash", command));

        Assert.Equal(Decision.Deny, result.Decision);
        Assert.Contains(result.Verdicts, v => v.RuleId == "core.nesting" && v.Decision == Decision.Deny);
    }

    [Theory]
    [InlineData("Bash", "$(")]
    [InlineData("Bash", "(")]
    [InlineData("Bash", "{ ")]
    [InlineData("PowerShell", "$(")]
    [InlineData("PowerShell", "(")]
    [InlineData("PowerShell", "{")]
    [InlineData("PowerShell", "@(")]
    public void Every_kind_of_opening_is_bounded(string tool, string opening)
    {
        var command = "echo " + string.Concat(Enumerable.Repeat(opening, 20_000));

        var result = Service().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, result.Decision);
        Assert.Contains(result.Verdicts, v => v.RuleId == "core.nesting");
    }

    [Fact]
    public void A_deep_text_inside_bash_c_or_eval_is_refused_too()
    {
        var deep = string.Concat(Enumerable.Repeat("$(", 5_000)) + "hi" + new string(')', 5_000);

        Assert.Equal(Decision.Deny, Service().Evaluate(Context("Bash", $"bash -c 'echo {deep}'")).Decision);
        Assert.Equal(Decision.Deny, Service().Evaluate(Context("Bash", $"eval \"echo {deep}\"")).Decision);
        Assert.Equal(Decision.Deny, Service().Evaluate(Context("Bash", $"cat <<EOF | bash\necho {deep}\nEOF")).Decision);
    }

    [Fact]
    public void Shallow_nesting_is_judged_normally()
    {
        var result = Service().Evaluate(Context("Bash", "echo $(echo $(echo hi))"));

        Assert.Equal(Decision.None, result.Decision);
    }

    [Fact]
    public void Ordinary_long_commands_with_many_balanced_parentheses_pass()
    {
        var line = "echo $(echo a) $(echo b) (x) { y; }\n";
        var command = string.Concat(Enumerable.Repeat(line, 5_000));

        Assert.False(ShellNesting.Exceeds(command));
        Assert.False(ShellNesting.Exceeds(string.Concat(Enumerable.Repeat("$(echo ", 64)) + "hi" + new string(')', 64)));
        Assert.True(ShellNesting.Exceeds(string.Concat(Enumerable.Repeat("$(echo ", 65)) + "hi" + new string(')', 65)));
        Assert.Equal(Decision.None, Service().Evaluate(Context("Bash", command)).Decision);
    }

    [Fact]
    public void Parser_throws_beyond_the_limit()
    {
        var text = "echo " + string.Concat(Enumerable.Repeat("$(", ShellParser.MaxNesting + 1)) + "hi" + new string(')', ShellParser.MaxNesting + 1);

        Assert.Throws<ShellNestingException>(() => ShellParser.Split(text, bash: true));
        var ok = "echo " + string.Concat(Enumerable.Repeat("$(", ShellParser.MaxNesting)) + "hi" + new string(')', ShellParser.MaxNesting);
        Assert.NotEmpty(ShellParser.Split(ok, bash: true));
    }

    [Theory]
    [InlineData("deep.sh", "$(", "bash ./deep.sh")]
    [InlineData("deep.sh", "(", "bash ./deep.sh")]
    [InlineData("deep.sh", "{ ", "bash ./deep.sh")]
    [InlineData("deep.ps1", "(", "./deep.ps1")]
    [InlineData("deep.ps1", "$(", "./deep.ps1")]
    [InlineData("deep.ps1", "@(", "./deep.ps1")]
    [InlineData("deep.ps1", "{", "./deep.ps1")]
    public void Deep_script_on_disk_refuses(string name, string opening, string command)
    {
        // The file is deep, the command that runs it is not: only the reader of the script meets it.
        _fixture.Write(name, "echo " + string.Concat(Enumerable.Repeat(opening, 200)) + "hi\n");
        var tool = name.EndsWith(".ps1", StringComparison.Ordinal) ? "PowerShell" : "Bash";

        var result = Service().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, result.Decision);
    }

    [Fact]
    public void A_deep_script_file_is_refused_with_thousands_of_levels()
    {
        _fixture.Write("deeper.sh", "echo " + string.Concat(Enumerable.Repeat("$(", 20_000)) + "hi\n");

        Assert.Equal(Decision.Deny, Service().Evaluate(Context("Bash", "bash ./deeper.sh")).Decision);
    }
}
