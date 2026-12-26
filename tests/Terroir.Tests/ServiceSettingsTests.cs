using Terroir.Core.Platform;

namespace Terroir.Tests;

public class ServiceSettingsTests
{
    private static ServiceSettings LoadText(string json)
    {
        using var dir = new TempDir();
        return ServiceSettings.Load(dir.Write("service.json", json));
    }

    [Fact]
    public void Missing_file_gives_the_defaults()
    {
        using var dir = new TempDir();

        var s = ServiceSettings.Load(Path.Combine(dir.Path, "absent.json"));

        Assert.Equal(27613, s.Port);
        Assert.Equal("shadow", s.Mode);
        Assert.Empty(s.Packs);
        Assert.Null(s.Socket);
        Assert.Empty(s.Projects);
        Assert.Equal(ServiceSettings.DefaultPort, ServiceSettings.Default.Port);
    }

    [Fact]
    public void Comments_and_trailing_commas_are_read()
    {
        Assert.Equal(30001, LoadText("{ // c\n \"port\": 30001, }").Port);
    }

    [Fact]
    public void Unknown_field_is_an_error_naming_it()
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText("{ \"prot\": 1 }"));
        Assert.Contains("prot", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    [InlineData(-1)]
    public void Port_out_of_range_is_an_error(int port)
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText($"{{ \"port\": {port} }}"));
        Assert.Contains("port", error.Message);
    }

    [Fact]
    public void Mode_other_than_shadow_or_enforce_is_an_error()
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText("{ \"mode\": \"loud\" }"));
        Assert.Contains("mode", error.Message);
        Assert.Equal("enforce", LoadText("{ \"mode\": \"enforce\" }").Mode);
    }

    [Fact]
    public void ServiceMode_reads_null_as_shadow_and_trims()
    {
        Assert.Equal(Terroir.Core.Hooks.DispatchMode.Shadow, ServiceMode.Parse(null));
        Assert.Equal(Terroir.Core.Hooks.DispatchMode.Shadow, ServiceMode.Parse(""));
        Assert.Equal(Terroir.Core.Hooks.DispatchMode.Enforce, ServiceMode.Parse(" enforce "));
    }

    [Theory]
    [InlineData("Enforce")]
    [InlineData("enforced")]
    [InlineData("shadow;")]
    public void ServiceMode_refuses_anything_else(string value)
    {
        var error = Assert.Throws<InvalidDataException>(() => ServiceMode.Parse(value));
        Assert.Equal($"TERROIR_MODE must be 'shadow' or 'enforce', not '{value}'", error.Message);
    }

    [Fact]
    public void Build_refuses_an_unknown_mode_before_listening()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_MODE"] = "enforced" });

        var error = Assert.Throws<InvalidDataException>(() =>
            Terroir.Cli.Service.Build(host, new Terroir.Cli.ServiceListen(null, "http://127.0.0.1:1"), Terroir.Cli.ServiceInstall.Manual));
        Assert.Contains("TERROIR_MODE", error.Message);
    }

    [Fact]
    public void Environment_wins_over_the_file()
    {
        var s = LoadText("{ \"port\": 30001, \"mode\": \"shadow\" }");
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            ["TERROIR_PORT"] = "30002",
            ["TERROIR_SOCKET"] = "/tmp/x.sock",
            ["TERROIR_MODE"] = "enforce",
            ["TERROIR_PACKS"] = "github, tfvc",
        });

        var merged = s.WithEnvironment(host);

        Assert.Equal(30002, merged.Port);
        Assert.Equal("/tmp/x.sock", merged.Socket);
        Assert.Equal("enforce", merged.Mode);
        Assert.Equal(["github", "tfvc"], merged.Packs);
    }

    [Fact]
    public void Unset_environment_keeps_the_file()
    {
        var s = LoadText("{ \"port\": 30001 }").WithEnvironment(new FakeHost(HostOs.Linux, "/home/someone"));

        Assert.Equal(30001, s.Port);
        Assert.Null(s.Socket);
    }

    [Fact]
    public void Invalid_environment_port_is_an_error()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_PORT"] = "abc" });

        var error = Assert.Throws<InvalidDataException>(() => ServiceSettings.Default.WithEnvironment(host));
        Assert.Contains("TERROIR_PORT", error.Message);
    }

    [Fact]
    public void Projects_are_added_once_and_removed()
    {
        var s = ServiceSettings.Default.WithProject(@"C:\Work\Example").WithProject(@"c:\work\example");

        Assert.Single(s.Projects);
        Assert.Empty(s.WithoutProject(@"C:\WORK\EXAMPLE").Projects);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "config", "service.json");
        var s = new ServiceSettings(30003, "enforce", ["github"], "/run/terroir/terroir.sock", ["/work/example"]);

        s.Save(path);
        var back = ServiceSettings.Load(path);

        Assert.Equal(s.Port, back.Port);
        Assert.Equal(s.Mode, back.Mode);
        Assert.Equal(s.Packs, back.Packs);
        Assert.Equal(s.Socket, back.Socket);
        Assert.Equal(s.Projects, back.Projects);
    }

    // ---- an install from before the rename (migrate) ---------------------------------------------

    [Theory]
    [InlineData("/run/apdlc/apdlc.sock", true)]
    [InlineData("/RUN/apdlc/apdlc.sock", false)]
    [InlineData("/srv/own.sock", false)]
    public void Import_drops_the_default_socket_and_keeps_the_rest(string socket, bool dropped)
    {
        using var dir = new TempDir();
        var file = dir.Write("old.json", "{ // c\n \"port\": 30001, \"mode\": \"enforce\", \"packs\": [\"github\"], \"socket\": \"" + socket + "\", \"projects\": [\"/work/a b\"], }");

        var (settings, was) = ServiceSettings.Import(file, ["/run/apdlc/apdlc.sock"]);

        Assert.Equal((30001, "enforce"), (settings.Port, settings.Mode));
        Assert.Equal(["github"], settings.Packs);
        Assert.Equal(["/work/a b"], settings.Projects);
        Assert.Equal(dropped ? null : socket, settings.Socket);
        Assert.Equal(dropped ? socket : null, was);
    }

    [Fact]
    public void Import_compares_a_windows_socket_as_windows_does()
    {
        using var dir = new TempDir();
        var file = dir.Write("old.json", """{ "socket": "c:/programdata/APDLC/run/apdlc.sock" }""");

        Assert.Null(ServiceSettings.Import(file, [@"C:\ProgramData\apdlc\run\apdlc.sock"]).Settings.Socket);
    }

    [Fact]
    public void Import_names_every_setting_it_does_not_know_and_a_missing_file()
    {
        using var dir = new TempDir();
        var file = dir.Write("old.json", """{ "port": 30001, "first": 1, "second": 2 }""");

        var error = Assert.Throws<InvalidDataException>(() => ServiceSettings.Import(file, []));
        Assert.Contains("first, second", error.Message);
        var pack = Assert.Throws<InvalidDataException>(() => ServiceSettings.Import(dir.Write("k.json", """{ "packs": ["nonsense"] }"""), []));
        Assert.Contains("unknown pack(s): nonsense", pack.Message);
        Assert.Throws<FileNotFoundException>(() => ServiceSettings.Import(Path.Combine(dir.Path, "absent.json"), []));
        Assert.Throws<InvalidDataException>(() => ServiceSettings.Import(dir.Write("p.json", "{ \"projects\": [\"a\\nb\"] }"), []));
    }

    [Fact]
    public void Service_config_writes_and_prints_the_settings_of_an_old_install()
    {
        using var dir = new TempDir();
        var from = dir.Write("old.json", """{ "port": 30001, "socket": "/run/apdlc/apdlc.sock", "projects": ["/work/a", "/work/b"] }""");
        var to = Path.Combine(dir.Path, "new.json");
        var output = new StringWriter { NewLine = "\n" };

        var code = Terroir.Cli.Program.Run(["service", "config", "--from", from, "--default-socket", "/run/apdlc/apdlc.sock", "--file", to], output, new StringWriter(), new FakeHost(HostOs.Linux, "/nowhere"));

        Assert.Equal(0, code);
        Assert.Equal("port 30001\nmode shadow\npacks \ndropped-socket /run/apdlc/apdlc.sock\nproject /work/a\nproject /work/b\n", output.ToString());
        Assert.Contains("\"socket\": null", File.ReadAllText(to));
        Assert.Equal(["/work/a", "/work/b"], ServiceSettings.Load(to).Projects);
    }
}
