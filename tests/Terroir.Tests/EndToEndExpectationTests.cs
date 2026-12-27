using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The files <c>.github/scripts/e2e-verdicts.sh</c> compares the published binary with (tests/e2e),
/// checked against the service in process so they cannot drift from the rules, and what that script
/// refuses before it calls anything: it engages a kill switch, so it must never reach a service that
/// is not its own (audit TEST-01).
/// </summary>
public sealed class EndToEndExpectationTests : IDisposable
{
    private const string Script = ".github/scripts/e2e-verdicts.sh";

    // Judged by the script without an expected file: an exit code, and an answer that holds a date.
    private static readonly string[] WithoutExpectedFile = ["malformed", "write"];

    private static readonly string Folder = Path.Combine(CiScripts.RepoRoot(), "tests", "e2e");

    private readonly TempDir _data = new();

    public void Dispose() => _data.Dispose();

    public static TheoryData<string, string> CasesAndModes()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in Cases())
        {
            data.Add(name, "shadow");
            data.Add(name, "enforce");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CasesAndModes))]
    public async Task Expected_files_match_the_in_process_service(string name, string mode)
    {
        await using var app = await Start(mode);

        var (status, answer) = await Post(app, name);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(File.ReadAllText(Path.Combine(Folder, $"{name}.{mode}.json")), answer);
    }

    // The set is only worth running if it holds every answer a hook can get.
    [Fact]
    public void The_expected_files_cover_allow_ask_deny_and_block()
    {
        var enforced = Cases().Select(c => File.ReadAllText(Path.Combine(Folder, c + ".enforce.json"))).ToList();

        Assert.Contains("{}", enforced);
        Assert.Contains(enforced, a => a.Contains("\"permissionDecision\":\"ask\"", StringComparison.Ordinal));
        Assert.Contains(enforced, a => a.Contains("\"permissionDecision\":\"deny\"", StringComparison.Ordinal));
        Assert.Contains(enforced, a => a.StartsWith("{\"decision\":\"block\"", StringComparison.Ordinal));
        Assert.DoesNotContain(enforced, a => a.Contains(FakeToken(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("shadow")]
    [InlineData("enforce")]
    public async Task The_kill_switch_and_a_malformed_payload_answer_what_the_script_expects(string mode)
    {
        await using var app = await Start(mode);
        var control = new ControlStore(_data.Path);

        Assert.Equal((HttpStatusCode.OK, "{}"), await Post(app, "write"));
        control.Change("kill", null, null, "ci", "e2e");
        var (_, killed) = await Post(app, "write");
        control.Change("resume", null, null, "ci", "");

        Assert.StartsWith("{\"hookSpecificOutput\":{\"hookEventName\":\"PreToolUse\",\"permissionDecision\":\"deny\",\"permissionDecisionReason\":\"[core.kill-switch] The kill switch is on (by ci,", killed, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, "{}"), await Post(app, "write"));
        // curl -f turns the 400 into a failure, and send.sh into exit 2.
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(app, "malformed")).Status);
    }

    [ScriptFact]
    public void The_script_runs_every_case_that_has_expected_files()
    {
        var line = File.ReadAllLines(Path.Combine(CiScripts.RepoRoot(), Script)).Single(l => l.StartsWith("cases=", StringComparison.Ordinal));

        Assert.Equal(Cases().Order(StringComparer.Ordinal), line["cases=".Length..].Trim('"').Split(' ').Order(StringComparer.Ordinal));
    }

    [ScriptFact]
    public void The_script_prints_the_fake_token_of_the_leak_payload()
    {
        // Without ProgramData, as on Linux: nothing may look for an install before the options are read.
        var (exit, output) = CiScripts.Run("-c", null, "unset PROGRAMDATA ProgramData; exec bash " + Script + " --fake-token");

        Assert.Equal(0, exit);
        Assert.Equal(FakeToken(), output.TrimEnd('\r', '\n'));
    }

    [ScriptTheory]
    [InlineData("--runtime 'other' is not supported", "--runtime", "other", "enforce", "no-such-binary")]
    [InlineData("usage:", "observe", "no-such-binary")]
    [InlineData("usage:", "enforce")]
    public void The_script_refuses_what_it_does_not_know(string expected, params string[] args)
    {
        var (exit, output) = CiScripts.Run(Script, Scratch(), args);

        Assert.Equal(2, exit);
        Assert.Contains(expected, output);
    }

    // Each of these could send the calls, or the kill switch, to a service that is not the script's.
    [ScriptTheory]
    [InlineData("TERROIR_PORT", "")]
    [InlineData("TERROIR_DATA", "")]
    [InlineData("TERROIR_SOCKET", "/tmp/other.sock")]
    [InlineData("TERROIR_LISTEN", "http://127.0.0.1:1")]
    [InlineData("TERROIR_SERVICE_CONFIG", "/tmp/service.json")]
    public void The_script_refuses_an_environment_that_may_name_another_service(string variable, string value)
    {
        var env = Scratch();
        env[variable] = value;

        var (exit, output) = CiScripts.Run(Script, env, "enforce", "no-such-binary");

        Assert.Equal(2, exit);
        Assert.Contains(variable, output);
    }

    // Windows only: elsewhere the install's service.json has a fixed path a test cannot move.
    [WindowsFact]
    public void The_script_refuses_a_machine_with_a_service_install_unless_told()
    {
        var env = Scratch();
        _data.Write("programdata/terroir/config/service.json", "{}");

        var (exit, output) = CiScripts.Run(Script, env, "enforce", "no-such-binary");

        Assert.Equal(2, exit);
        Assert.Contains("a service install is on this machine", output);
    }

    [WindowsFact]
    public void The_script_refuses_the_installed_flag_without_an_install()
    {
        var (exit, output) = CiScripts.Run(Script, Scratch(), "--installed", "enforce", "no-such-binary");

        Assert.Equal(2, exit);
        Assert.Contains("no service install", output);
    }

    // The cases with expected files: every payload but the two judged otherwise.
    private static IEnumerable<string> Cases() =>
        Directory.GetFiles(Folder, "*.payload.json")
            .Select(f => Path.GetFileName(f)[..^".payload.json".Length])
            .Except(WithoutExpectedFile);

    // The value is written once, in the leak payload.
    private static string FakeToken()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "leak.payload.json")));
        return doc.RootElement.GetProperty("tool_response").GetProperty("stdout").GetString()!;
    }

    // An environment the script accepts, with no install of the machine in sight (on Windows).
    private Dictionary<string, string> Scratch() => new()
    {
        ["TERROIR_PORT"] = "1",
        ["TERROIR_DATA"] = Path.Combine(_data.Path, "data"),
        ["TERROIR_SOCKET"] = "",
        ["TERROIR_LISTEN"] = "",
        ["TERROIR_SERVICE_CONFIG"] = "",
        ["ProgramData"] = Path.Combine(_data.Path, "programdata"),
    };

    private async Task<WebApplication> Start(string mode)
    {
        new SecretStore(_data.Path).Set("CI_TOKEN", FakeToken());
        // This machine's own OS, as the published binary sees it.
        var os = OperatingSystem.IsWindows() ? HostOs.Windows : OperatingSystem.IsMacOS() ? HostOs.MacOS : HostOs.Linux;
        var host = new FakeHost(os, "/home/someone", new() { [DataRoot.OverrideVariable] = _data.Path, [Service.ModeVariable] = mode });
        var app = Service.Build(host, $"http://127.0.0.1:{ServiceTestKit.FreePort()}");
        await app.StartAsync();
        return app;
    }

    private static async Task<(HttpStatusCode Status, string Answer)> Post(WebApplication app, string name)
    {
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        using var payload = new StringContent(File.ReadAllText(Path.Combine(Folder, name + ".payload.json")), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/hook/" + (name == "leak" ? "PostToolUse" : "PreToolUse"), payload);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
