using System.Security.AccessControl;
using System.Security.Principal;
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

    // ---- the mode of one Project ----------------------------------------------------------------

    private const string Registered = "\"projects\": [\"C:\\\\Work\\\\Example\", \"/work/other\"]";

    [Fact]
    public void Project_modes_round_trip()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "service.json");
        var s = LoadText("{ " + Registered + ", \"projectModes\": { \"c:\\\\work\\\\example\": \"enforce\" } }")
            .WithProjectMode("/work/other", "shadow");

        s.Save(path);
        var back = ServiceSettings.Load(path);

        // The key is the root as registered, whatever its case in the file.
        Assert.Equal(new Dictionary<string, string> { [@"C:\Work\Example"] = "enforce", ["/work/other"] = "shadow" }, back.ProjectModes);
        Assert.Equal("shadow", back.Mode);
    }

    [Theory]
    [InlineData("{ \"/work/absent\": \"enforce\" }", "/work/absent")]
    [InlineData("{ \"/WORK/other\": \"enforce\" }", "/WORK/other")]
    public void A_mode_for_an_unregistered_root_is_refused(string modes, string named)
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText("{ " + Registered + ", \"projectModes\": " + modes + " }"));
        Assert.Contains(named, error.Message);

        Assert.Throws<InvalidDataException>(() => ServiceSettings.Default.WithProjectMode("/work/absent", "enforce"));
        Assert.Throws<InvalidDataException>(() => ServiceSettings.Default.WithProjectMode("/work/absent", null));
    }

    [Fact]
    public void Two_modes_for_one_root_are_refused()
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText(
            "{ " + Registered + ", \"projectModes\": { \"C:\\\\Work\\\\Example\": \"enforce\", \"c:\\\\work\\\\example\": \"shadow\" } }"));
        Assert.Contains("two modes", error.Message);
    }

    // The reader alone would keep the last one, in silence.
    [Fact]
    public void One_root_named_twice_in_the_same_spelling_is_refused()
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText(
            "{ " + Registered + ", \"projectModes\": { /* c */ \"/work/other\": \"enforce\", \"/work/other\": \"shadow\", } }"));
        Assert.Contains("two modes", error.Message);

        Assert.Equal(2, LoadText("{ \"port\": 1, \"port\": 2 }").Port); // the rest of the file loads as before
    }

    [Theory]
    [InlineData("{ \"/work/other\": \"enforce\" }", "{ \"/work/other\": \"shadow\" }")]
    [InlineData("{ \"/work/other\": \"enforce\" }", "{ \"/work/example\": \"enforce\" }")]
    [InlineData("{ \"/work/other\": \"enforce\" }", "null")]
    public void The_modes_written_twice_are_refused(string first, string second)
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText(
            "{ " + Registered + ", \"projectModes\": " + first + ", \"projectModes\": " + second + " }"));
        Assert.Contains("projectModes is written twice", error.Message);
    }

    // Such a root holds no path a call can name, so its mode would act on nothing.
    [Theory]
    [InlineData("work/example")]
    [InlineData("~/example")]
    public void A_mode_for_a_root_that_is_not_a_full_path_is_refused(string root)
    {
        var s = ServiceSettings.Default.WithProject(root);

        Assert.Contains("full path", Assert.Throws<InvalidDataException>(() => s.WithProjectMode(root, "enforce")).Message);
        Assert.Null(s.WithProjectMode(root, null).ProjectModes);
    }

    // The grant and revoke scripts show this line: a mode never changes without a word.
    [Fact]
    public void Service_config_says_the_modes_when_the_list_of_Projects_changes_them()
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ " + Registered + ", \"projectModes\": { \"/work/other\": \"enforce\" } }");

        Assert.Contains("mode shadow, 1 Project(s) with a mode of their own", Config(file, HostOs.Linux, "--add-project", "/work/new").Output);
        Assert.Contains("mode shadow, 0 Project(s) with a mode of their own", Config(file, HostOs.Linux, "--remove-project", "/work/other").Output);
        Assert.DoesNotContain("mode", Config(file, HostOs.Linux, "--add-project", "/work/other").Output);
    }

    [Theory]
    [InlineData("\"loud\"")]
    [InlineData("\"Enforce\"")]
    [InlineData("\" enforce\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    public void A_bad_mode_value_is_refused(string value)
    {
        var error = Assert.Throws<InvalidDataException>(() => LoadText("{ " + Registered + ", \"projectModes\": { \"/work/other\": " + value + " } }"));
        Assert.Contains("'shadow' or 'enforce'", error.Message);
    }

    [Fact]
    public void Removing_a_Project_drops_its_mode()
    {
        var s = LoadText("{ " + Registered + ", \"projectModes\": { \"/work/other\": \"enforce\", \"C:\\\\Work\\\\Example\": \"shadow\" } }");

        Assert.Equal(new Dictionary<string, string> { ["/work/other"] = "enforce" }, s.WithoutProject(@"c:\work\EXAMPLE").ProjectModes);
    }

    // v0.4.0 refuses a field it does not know: a service that never used the feature can go back to it.
    [Fact]
    public void Without_a_Project_mode_the_file_does_not_name_the_field()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "service.json");
        var s = LoadText("{ " + Registered + ", \"projectModes\": {} }");

        s.Save(path);
        Assert.DoesNotContain("projectModes", File.ReadAllText(path));
        s.WithProjectMode("/work/other", "enforce").Save(path);
        Assert.Contains("projectModes", File.ReadAllText(path));
        ServiceSettings.Load(path).WithProjectMode("/work/other", null).Save(path);
        Assert.DoesNotContain("projectModes", File.ReadAllText(path));
    }

    [Fact]
    public void Terroir_mode_replaces_the_global_mode_only()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_MODE"] = "shadow" });

        var s = LoadText("{ \"mode\": \"enforce\", " + Registered + ", \"projectModes\": { \"/work/other\": \"enforce\" } }").WithEnvironment(host);

        Assert.Equal("shadow", s.Mode);
        Assert.Equal("enforce", s.ProjectModes?["/work/other"]);
    }

    private static (int Code, string Output, string Error) Config(string file, HostOs os, params string[] flags)
    {
        var (output, error) = (new StringWriter { NewLine = "\n" }, new StringWriter { NewLine = "\n" });
        var code = Terroir.Cli.Program.Run(["service", "config", "--file", file, .. flags], output, error, new FakeHost(os, "/nowhere"));
        return (code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData(HostOs.Windows, "Restart-Service terroir")]
    [InlineData(HostOs.Linux, "sudo systemctl restart terroir")]
    [InlineData(HostOs.MacOS, "sudo launchctl kickstart -k system/terroir")]
    public void Service_config_switches_one_Project_and_says_when_it_takes_effect(HostOs os, string restart)
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ " + Registered + " }");

        var (code, output, _) = Config(file, os, "--enforce-project", "/work/other");

        Assert.Equal(0, code);
        Assert.Contains("mode shadow, 1 Project(s) with a mode of their own", output);
        Assert.Contains("next restart", output);
        Assert.Contains(restart, output);
        Assert.Equal("enforce", ServiceSettings.Load(file).ProjectModes?["/work/other"]);
    }

    [Fact]
    public void Service_config_applies_its_flags_in_order()
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ " + Registered + " }");

        Assert.Equal(0, Config(file, HostOs.Linux, "--mode", "enforce", "--add-project", "/work/new", "--enforce-project", "/work/new", "--shadow-project", "/work/new",
            "--enforce-project", "/work/other", "--default-project", "/work/other").Code);
        var s = ServiceSettings.Load(file);
        Assert.Equal("enforce", s.Mode);
        Assert.Equal(new Dictionary<string, string> { ["/work/new"] = "shadow" }, s.ProjectModes);

        // Removed, then registered again: the mode it had is gone.
        Assert.Equal(0, Config(file, HostOs.Linux, "--remove-project", "/work/new", "--add-project", "/work/new").Code);
        Assert.Null(ServiceSettings.Load(file).ProjectModes);
    }

    [Theory]
    [InlineData(1, "/work/late", "--enforce-project", "/work/late", "--add-project", "/work/late")]
    [InlineData(1, "/work/absent", "--mode", "enforce", "--shadow-project", "/work/absent")]
    [InlineData(1, "/work/absent", "--default-project", "/work/absent")]
    [InlineData(2, "--mode", "--mode", "Enforce")]
    public void Service_config_refuses_and_writes_nothing(int code, string named, params string[] flags)
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ " + Registered + " }");

        var result = Config(file, HostOs.Linux, flags);

        Assert.Equal(code, result.Code);
        Assert.Contains(named, result.Error);
        Assert.Equal("{ " + Registered + " }", File.ReadAllText(file));
    }

    // Undoing a migration reads the settings of terroir itself this way.
    [Fact]
    public void Import_keeps_the_Project_modes()
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ " + Registered + ", \"projectModes\": { \"/work/other\": \"enforce\" } }");

        Assert.Equal("enforce", ServiceSettings.Import(file, []).Settings.ProjectModes?["/work/other"]);
    }

    // ---- the file's access survives a write -------------------------------------------------------

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Save_keeps_the_owner_and_the_access_list_of_the_file()
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{}");
        var security = new FileInfo(file).GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new FileInfo(file).SetAccessControl(security);
        var before = Sddl();

        ServiceSettings.Default.WithProject("/work/other").Save(file);

        Assert.Contains(";BU)", before);
        Assert.Equal(before, Sddl());
        Assert.Single(ServiceSettings.Load(file).Projects);

        string Sddl() => new FileInfo(file).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);
    }

    // The case the ruling is for: the caller's token makes new files its own, the file is Administrators'.
    [WindowsElevatedFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Save_gives_the_new_file_the_owner_of_the_old_one()
    {
        var administrators = new SecurityIdentifier("S-1-5-32-544");
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{}");
        var security = new FileInfo(file).GetAccessControl();
        security.SetOwner(administrators);
        new FileInfo(file).SetAccessControl(security);

        ServiceSettings.Default.Save(file);

        Assert.Equal(administrators, new FileInfo(file).GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }

    [PosixTheory]
    [InlineData("644")]
    [InlineData("640")]
    [InlineData("666")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Save_keeps_the_mode_of_the_file(string mode)
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{}");
        File.SetUnixFileMode(file, (UnixFileMode)Convert.ToInt32(mode, 8));

        ServiceSettings.Default.WithProject("/work/other").Save(file);

        Assert.Equal((UnixFileMode)Convert.ToInt32(mode, 8), File.GetUnixFileMode(file));
        Assert.Single(ServiceSettings.Load(file).Projects);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))] // Windows: an owner this account may not give
    public void A_file_whose_access_cannot_be_kept_is_not_written(Type failure)
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ }");

        var error = Assert.Throws<IOException>(() => ServiceSettings.Default.WithProject("/work/other")
            .Save(file, (_, _) => throw (Exception)Activator.CreateInstance(failure, "no right")!));

        Assert.Contains("nothing was written", error.Message);
        Assert.Contains("no right", error.Message);
        Assert.Equal("{ }", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void The_access_is_carried_before_the_content_is_written()
    {
        using var dir = new TempDir();
        var file = dir.Write("service.json", "{ }");
        long? length = null;

        ServiceSettings.Default.WithProject("/work/other").Save(file, (_, to) => length = new FileInfo(to).Length);

        Assert.Equal(0, length);
    }

    [Fact]
    public void A_new_file_has_no_access_to_keep()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "service.json");

        ServiceSettings.Default.Save(file, (_, _) => throw new UnauthorizedAccessException());

        Assert.True(File.Exists(file));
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
