using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>
/// The autonomy rule asks whether a text holds a call with a cheaper pattern than the one that says
/// where the call starts. The two must agree on every text: a call only one of them finds is a
/// refusal lost, or a false one.
/// </summary>
public sealed class AutonomyPatternTests
{
    private static readonly (string What, string Pattern, string Test)[] Rows = [.. AutonomyRule.DeploysStrict, .. AutonomyRule.RestrictedStrict];

    [Fact]
    public void No_row_looks_for_a_path_at_every_position()
    {
        Assert.Equal(23, Rows.Count(r => r.Pattern != r.Test));
        Assert.DoesNotContain(Rows, r => r.Test.Contains(@"[\\/])?(?:", StringComparison.Ordinal));
    }

    // Each call after everything that can stand before a program's name.
    [Theory]
    [InlineData("terraform apply")]
    [InlineData("pulumi.exe up")]
    [InlineData("kubectl -n x delete pod y")]
    [InlineData("helm upgrade a b")]
    [InlineData("az webapp deploy")]
    [InlineData("az group delete")]
    [InlineData("az role assignment create")]
    [InlineData("func azure functionapp publish x")]
    [InlineData("aws ecs update-service")]
    [InlineData("aws s3 rb x")]
    [InlineData("aws iam create-role")]
    [InlineData("sam deploy")]
    [InlineData("cdk deploy")]
    [InlineData("sls remove")]
    [InlineData("gcloud run deploy")]
    [InlineData("gcloud projects delete")]
    [InlineData("gcloud projects set-iam-policy")]
    [InlineData("fly deploy")]
    [InlineData("wrangler publish")]
    [InlineData("cf push")]
    [InlineData("docker stack deploy")]
    [InlineData("psql -c \"DROP TABLE t\"")]
    [InlineData("dotnet ef database drop")]
    public void Both_patterns_of_a_row_find_the_same_calls(string call)
    {
        string[] parts = ["", " ", "a", "a.", "-", "é", "/", "\\", "./", "a/", "a b/", "C:\\x y\\", "\"", "'", ";", "&", "|", "=", ":", ",", "(", "$", "`", "\n", "\u212A"];
        var found = 0;
        foreach (var first in parts)
        {
            foreach (var second in parts)
            {
                foreach (var third in parts)
                {
                    var text = first + second + third + call;
                    foreach (var (what, pattern, test) in Rows)
                    {
                        var expected = Ps.Match(text, pattern);
                        Assert.True(expected == Ps.Match(text, test), $"{what}: {text}");
                        found += expected ? 1 : 0;
                    }
                }
            }
        }

        Assert.True(found > 0, $"no row finds {call}");
    }
}
