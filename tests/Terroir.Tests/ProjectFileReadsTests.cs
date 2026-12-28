using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Terroir.Cli;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// A Project's own files are read by the service on every call there. A program run in the Project can
/// put a pipe, or a link to a device that never ends, in their place: the file is then unreadable,
/// which refuses changes, and nothing waits for it.
/// </summary>
public sealed class ProjectFileReadsTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private readonly HostFixture _root = new("terroir-reads-");

    public void Dispose() => _root.Dispose();

    private string Agentic(string file) => Path.Combine(_root.Local, "proj", ".agentic", file);

    private static void Plant(string kind, string path)
    {
        File.Delete(path);
        if (kind == "device")
        {
            File.CreateSymbolicLink(path, "/dev/zero");
            return;
        }

        using var make = System.Diagnostics.Process.Start("mkfifo", [path]);
        make.WaitForExit();
        Assert.Equal(0, make.ExitCode);
    }

    private HookContext Context(string command, ProjectContext? project) => new(
        HookPayload.Parse("{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":" + JsonSerializer.Serialize(_root.Host("proj")) +
            ",\"tool_input\":{\"command\":" + JsonSerializer.Serialize(command) + "}}", "PreToolUse"),
        _root.Paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), project);

    [Fact]
    public void A_text_reads_as_the_framework_reads_it()
    {
        var path = Path.Combine(_root.Local, "text");
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            File.WriteAllText(path, "{ \"id\": \"é\" }" + new string('x', 40_000), encoding);
            Assert.Equal(File.ReadAllText(path), PlainFile.ReadText(path));
        }

        File.WriteAllText(path, "");
        Assert.Equal("", PlainFile.ReadText(path));
    }

    [Fact]
    public void A_text_is_read_up_to_the_limit_and_not_past_it()
    {
        var path = Path.Combine(_root.Local, "big");
        using (var file = File.Create(path))
        {
            file.SetLength(PlainFile.MaxBytes);
        }

        Assert.Equal(PlainFile.MaxBytes, PlainFile.ReadText(path).Length);

        using (var file = File.OpenWrite(path))
        {
            file.SetLength(PlainFile.MaxBytes + 1L);
        }

        Assert.Contains("too big", Assert.Throws<IOException>(() => PlainFile.ReadText(path)).Message);
    }

    // Missing is not unreadable: a caller that tells them apart still can.
    [Fact]
    public void A_missing_file_is_told_apart() =>
        Assert.Throws<FileNotFoundException>(() => PlainFile.ReadText(Path.Combine(_root.Local, "none")));

    [PosixFact]
    public void A_configuration_behind_a_link_still_reads()
    {
        _root.Write("shared/project.json", """{ "project": { "id": "example" } }""");
        Directory.CreateDirectory(Path.GetDirectoryName(Agentic("project.json"))!);
        File.CreateSymbolicLink(Agentic("project.json"), Path.Combine(_root.Local, "shared", "project.json"));

        Assert.Equal("example", new ProjectLocator(_root.Paths).Find(_root.Host("proj"))?.Config.Id);
    }

    [PosixTheory]
    [InlineData("pipe")]
    [InlineData("device")]
    public async Task A_configuration_that_never_ends_is_a_failure_at_once(string kind)
    {
        _root.Write("proj/.agentic/project.json", """{ "project": { "id": "example" } }""");
        Plant(kind, Agentic("project.json"));
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [_root.Host("proj")], _root.Paths);

        var found = await Task.Run(() => resolver.Look(Context("git commit -m x", null).Payload, [])).WaitAsync(Soon);

        Assert.IsAssignableFrom<IOException>(found.Failure);
        Assert.NotNull(found.Scope);
    }

    [PosixTheory]
    [InlineData("pipe")]
    [InlineData("device")]
    public async Task A_policy_that_never_ends_is_unreadable(string kind)
    {
        _root.Write("proj/.agentic/project.json", """{ "project": { "id": "example" } }""");
        _root.Write("proj/.agentic/autonomy-policy.json", """{ "matrix": { "R8_merge": "AUTONOMOUS" } }""");
        var context = Context("git push origin feature", new ProjectLocator(_root.Paths).Find(_root.Host("proj")));
        Assert.Equal(AutonomyPolicy.Autonomous, AutonomyPolicy.Level(context, "R8", AutonomyPolicy.Forbidden));
        Plant(kind, Agentic("autonomy-policy.json"));

        var level = await Task.Run(() => AutonomyPolicy.Level(context, "R8", AutonomyPolicy.Forbidden)).WaitAsync(Soon);
        var restricted = await Task.Run(() => RestrictedActions.For(context)).WaitAsync(Soon);

        Assert.Equal(AutonomyPolicy.Forbidden, level);
        Assert.Contains("autonomy-policy.json", restricted.Unreadable);
    }

    // A local commit is free by default: a policy that is there and cannot be read must not give that
    // default, whatever core.project-access has read before.
    [Theory]
    [InlineData("big")]
    [InlineData("broken")]
    public void An_unreadable_policy_gives_the_strictest_level_and_a_missing_one_the_default(string kind)
    {
        _root.Write("proj/.agentic/project.json", """{ "project": { "id": "example" } }""");
        var context = Context("git commit -m x", new ProjectLocator(_root.Paths).Find(_root.Host("proj")));
        string Level(string row, string? part) => MatrixRows.Level(context, row, part);
        Assert.Equal(AutonomyPolicy.Autonomous, Level("R7", "local"));

        if (kind == "big")
        {
            using var file = File.Create(Agentic("autonomy-policy.json"));
            file.SetLength(PlainFile.MaxBytes + 1L);
        }
        else
        {
            File.WriteAllText(Agentic("autonomy-policy.json"), "{ not json");
        }

        Assert.Equal(AutonomyPolicy.Approval, Level("R7", "local"));
        Assert.Equal(AutonomyPolicy.Approval, Level("R7", "push"));
        Assert.Equal(AutonomyPolicy.Forbidden, Level("R8", null));
    }

    [Fact]
    public void Doctor_reports_a_policy_it_cannot_read()
    {
        _root.Write("proj/.agentic/project.json", """{ "project": { "id": "example" } }""");
        using (var file = File.Create(Agentic("client.json")))
        {
            file.SetLength(PlainFile.MaxBytes + 1L);
        }

        Assert.StartsWith("ERROR restricted_actions: client.json cannot be read", Assert.Single(Doctor.ProjectFindings([_root.Host("proj")], _root.Paths)));
    }

    // Through the service: a kill of everything, and one of another Project, while a Project's file is a pipe.
    [PosixFact]
    public async Task A_kill_is_not_held_by_a_Projects_file()
    {
        using var data = new TempDir();
        Directory.CreateDirectory(Path.Combine(data.Path, "good", ".agentic"));
        Directory.CreateDirectory(Path.Combine(data.Path, "held", ".agentic"));
        File.WriteAllText(Path.Combine(data.Path, "good", ".agentic", "project.json"), """{ "project": { "id": "good" } }""");
        Plant("pipe", Path.Combine(data.Path, "held", ".agentic", "project.json"));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        listener.Stop();
        var vars = new Dictionary<string, string> { [DataRoot.OverrideVariable] = Path.Combine(data.Path, "data") };
        await using var app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", vars), new ServiceListen(null, url), ServiceInstall.Manual,
            [Path.Combine(data.Path, "held"), Path.Combine(data.Path, "good")]);
        await app.StartAsync();
        using var client = new HttpClient { Timeout = Soon };

        foreach (var body in new[] { """{"project":"good"}""", "{}" })
        {
            using var answer = await client.PostAsync(url + "/control/kill", new StringContent(body));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        await app.StopAsync();
    }
}
