using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// A deploy refused only because its dry-run flag was not credited says so, with the way to write it
/// so the guard can read it.
/// </summary>
public class AutonomyDryRunReasonTests
{
    [Theory]
    [InlineData("Bash", "kubectl apply -f \"$f\" --dry-run=client", "kubectl apply --dry-run=client -f ...")]
    [InlineData("Bash", "kubectl apply -f a.yaml $(echo --field-manager) --dry-run", "kubectl apply --dry-run=client -f ...")]
    [InlineData("PowerShell", "New-AzResourceGroupDeployment -ResourceGroupName rg -TemplateFile (Get-Item t.json) -WhatIf", "New-AzResourceGroupDeployment -WhatIf -ResourceGroupName ...")]
    public void An_uncredited_dry_run_flag_is_named_with_the_fix(string tool, string command, string example)
    {
        var v = new AutonomyRule().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, v.Decision);
        Assert.Contains("The dry-run flag could not be read for certain: put ", v.Reason, StringComparison.Ordinal);
        Assert.Contains(example, v.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Bash", "terraform apply -auto-approve")]
    [InlineData("Bash", "kubectl apply -f x.yaml --dry-run=false")]
    public void A_deploy_without_a_dry_run_flag_to_credit_gets_no_such_advice(string tool, string command)
    {
        var v = new AutonomyRule().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, v.Decision);
        Assert.DoesNotContain("could not be read for certain", v.Reason, StringComparison.Ordinal);
    }

    // The advice names the cause when the word before the flag is not it (final review fix wave, D5).
    [Theory]
    [InlineData("Bash", "kubectl apply -f - <<'EOF'\n# --dry-run=server\nEOF", "counts only on the command line")]
    [InlineData("Bash", "kubectl apply --dry-run=server -f x.yaml; bash <<'EOF'\nkubectl apply -f y.yaml\nEOF", "counts only on the command line")]
    [InlineData("Bash", "terraform apply -auto-approve # --dry-run", "in a comment is no dry run")]
    [InlineData("Bash", "kubectl apply --dry-run=client -f x.yaml; echo `date`", "backtick substitution")]
    public void An_uncredited_dry_run_flag_names_its_cause(string tool, string command, string cause)
    {
        var v = new AutonomyRule().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, v.Decision);
        Assert.Contains(cause, v.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("put it right after the subcommand", v.Reason, StringComparison.Ordinal);
    }

    // A database statement the guard cannot read is a restricted action it cannot read (row R11, with a
    // route: ask, then the marker), never a deploy with no route (final review fix wave, 3d and D5).
    [Theory]
    [InlineData("Bash", "psql -c \"$SQL\"")]
    [InlineData("Bash", "pg_dump src | psql dst")]
    public void An_unread_database_statement_points_to_the_restricted_row(string tool, string command)
    {
        var v = new AutonomyRule().Evaluate(Context(tool, command));

        Assert.Equal(Decision.Deny, v.Decision);
        Assert.Contains("row R11", v.Reason, StringComparison.Ordinal);
        Assert.Contains("approval marker", v.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("deploy", v.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static HookContext Context(string tool, string command)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "s",
            ["tool_name"] = tool,
            ["cwd"] = @"C:\work",
            ["tool_input"] = new Dictionary<string, string> { ["command"] = command },
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), new DefaultPathResolver(PathMap.Parse(null), HostOs.Windows),
            new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }
}
