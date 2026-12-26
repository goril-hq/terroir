using System.Diagnostics;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// A variable left from before the rename (<c>APDLC_*</c>) stops the program with its name and its
/// replacement: ignored in silence, it would leave the user on a mode or a data root they did not set.
/// </summary>
public sealed class LegacyNamesTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static string? Refusal(Dictionary<string, string> variables) =>
        LegacyNames.Refusal(new FakeHost(HostOs.Linux, "/home/someone", variables));

    [Fact]
    public void A_clean_host_is_not_refused() =>
        Assert.Null(Refusal(new() { ["TERROIR_PORT"] = "1", ["PATH"] = "/usr/bin" }));

    [Fact]
    public void A_leftover_variable_is_named_with_its_replacement()
    {
        var refusal = Refusal(new() { ["APDLC_PORT"] = "1" });

        Assert.Contains("APDLC_PORT (now TERROIR_PORT)", refusal);
    }

    [Fact]
    public void The_name_is_matched_in_any_case()
    {
        var refusal = Refusal(new() { ["apdlc_mode"] = "shadow" });

        Assert.Contains("apdlc_mode (now TERROIR_MODE)", refusal);
    }

    [Fact]
    public void The_new_name_beside_the_old_one_does_not_excuse_it()
    {
        var refusal = Refusal(new() { ["APDLC_SOCKET"] = "/a", ["TERROIR_SOCKET"] = "/a" });

        Assert.Contains("APDLC_SOCKET (now TERROIR_SOCKET)", refusal);
    }

    // The hook's shell cannot list such a name, so the hook leaves it to the program (send.sh).
    [Fact]
    public void A_name_a_shell_cannot_hold_is_refused_too() =>
        Assert.Contains("APDLC_A.B (now TERROIR_A.B)", Refusal(new() { ["APDLC_A.B"] = "1" }));

    [Fact]
    public void An_empty_variable_is_still_set() =>
        Assert.Contains("APDLC_PACKS", Refusal(new() { ["APDLC_PACKS"] = "" }));

    [Fact]
    public void Every_name_is_listed_in_one_order_and_no_value_is()
    {
        var one = Refusal(new() { ["APDLC_SOCKET"] = "secret-a", ["APDLC_DATA"] = "secret-b", ["APDLC_MODE"] = "secret-c" });
        var other = Refusal(new() { ["APDLC_MODE"] = "secret-c", ["APDLC_SOCKET"] = "secret-a", ["APDLC_DATA"] = "secret-b" });

        Assert.Contains("APDLC_DATA (now TERROIR_DATA), APDLC_MODE (now TERROIR_MODE), APDLC_SOCKET (now TERROIR_SOCKET)", one);
        Assert.Equal(one, other);
        Assert.DoesNotContain("secret-", one);
    }

    [Theory]
    [InlineData("MY_APDLC_PORT")]
    [InlineData("APDLCX")]
    [InlineData("APDLC")]
    public void A_name_that_only_resembles_the_prefix_is_not_refused(string name) =>
        Assert.Null(Refusal(new() { [name] = "APDLC_PORT=1" }));

    // Every host variable but the leftover one leads the command to a quick failure of its own, on an
    // install layout and a socket under the test's folder: a build without the refusal fails here
    // without starting a service or reaching the machine's own.
    [Theory]
    [InlineData]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("version")]
    [InlineData("doctor")]
    [InlineData("check-names")]
    [InlineData("serve")]
    [InlineData("serve", "--service")]
    [InlineData("service")]
    [InlineData("service", "script", "install")]
    [InlineData("health")]
    [InlineData("backup")]
    [InlineData("uninstall-hint")]
    [InlineData("vectors")]
    [InlineData("kill")]
    [InlineData("resume")]
    [InlineData("revoke")]
    [InlineData("restore")]
    [InlineData("control")]
    [InlineData("status")]
    [InlineData("door")]
    [InlineData("secret")]
    [InlineData("compare")]
    [InlineData("no-such-command")]
    public void Every_command_refuses_before_it_does_anything(params string[] args)
    {
        var host = new FakeHost(HostOs.Windows, _dir.Path, new()
        {
            ["APDLC_DATA"] = "value-never-printed",
            ["ProgramData"] = Path.Combine(_dir.Path, "pd"),
            ["ProgramFiles"] = Path.Combine(_dir.Path, "pf"),
            [Program.ServiceConfigVariable] = Path.Combine(_dir.Path, "missing", "service.json"),
            ["TERROIR_SOCKET"] = Path.Combine(_dir.Path, "missing.sock"),
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data"),
            [Service.ModeVariable] = "not-a-mode",
        });
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(args, output, error, host);

        Assert.Equal(Program.Usage, code);
        Assert.StartsWith("terroir: ", error.ToString());
        Assert.Contains("APDLC_DATA (now TERROIR_DATA)", error.ToString());
        Assert.Single(error.ToString().Trim().Split('\n'));
        Assert.DoesNotContain("value-never-printed", error.ToString());
        Assert.Empty(output.ToString());
    }

    // The real program with a real environment: the names come from the machine, not from a fake host.
    [Fact]
    public async Task The_doctor_process_exits_2_and_names_the_variable_on_stderr()
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "terroir.dll"));
        start.ArgumentList.Add("doctor");
        ChildEnvironment.RemoveLegacyNames(start);
        start.Environment["APDLC_DATA"] = "value-never-printed";

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("terroir doctor did not finish in 60 s");
        }

        Assert.Equal(Program.Usage, process.ExitCode);
        Assert.Contains("APDLC_DATA (now TERROIR_DATA)", await stderr);
        Assert.DoesNotContain("value-never-printed", await stderr);
        Assert.Empty(await stdout);
    }
}
