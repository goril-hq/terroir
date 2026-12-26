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
}
