using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

public class CliTests
{
    private static (int Code, string Output, string Error) Run(params string[] args) =>
        Run(new FakeHost(HostOs.Linux, "/home/someone"), args);

    private static (int Code, string Output, string Error) Run(IHostEnvironment host, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = Program.Run(args, output, error, host);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Version_prints_the_name_and_version()
    {
        var (code, output, _) = Run("version");

        Assert.Equal(Program.Ok, code);
        Assert.StartsWith($"terroir {Terroir.Core.ProductInfo.Version}", output);
    }

    [Fact]
    public void No_arguments_is_a_usage_error_with_help()
    {
        var (code, output, _) = Run();

        Assert.Equal(Program.Usage, code);
        Assert.Contains("Usage:", output);
    }

    [Theory]
    [InlineData("serve")]
    [InlineData("vectors")]
    [InlineData("compare")]
    [InlineData("kill")]
    [InlineData("control")]
    public void Help_lists_every_command(string command)
    {
        var (_, output, _) = Run();

        Assert.Contains($"terroir {command}", output);
    }

    [Fact]
    public void Secret_off_a_service_install_writes_the_store_in_the_data_root()
    {
        const string fake = "fake-secret-value-0123456789";
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });
        var output = new StringWriter();
        var error = new StringWriter();

        var set = Program.Run(["secret", "set", "FAKE_A_PAT"], new StringReader(fake + "\n"), output, error, host);
        var list = Run(host, "secret", "list");
        var shortValue = Program.Run(["secret", "set", "FAKE_B_PAT"], new StringReader("too-short\n"), new StringWriter(), error, host);
        var twoLines = Program.Run(["secret", "set", "FAKE_B_PAT"], new StringReader(fake + "\n" + fake + "\n"), new StringWriter(), error, host);
        var badName = Program.Run(["secret", "set", "lower_case"], new StringReader(fake), new StringWriter(), error, host);
        var removed = Run(host, "secret", "remove", "FAKE_A_PAT");
        var missing = Run(host, "secret", "remove", "FAKE_A_PAT");
        var empty = Run(host, "secret", "list");

        Assert.True(set == Program.Ok, error.ToString());
        Assert.Equal(Program.Ok, list.Code);
        Assert.Equal("FAKE_A_PAT", list.Output.Trim());
        Assert.Equal(Program.Found, shortValue);
        Assert.Equal(Program.Found, twoLines);
        Assert.Equal(Program.Usage, badName);
        Assert.Equal(Program.Ok, removed.Code);
        Assert.Equal(Program.Found, missing.Code);
        Assert.Contains("no secret is registered", empty.Output);
        Assert.DoesNotContain(fake, output.ToString() + error + list.Output + removed.Output + missing.Error);
        Assert.DoesNotContain("too-short", error.ToString());
    }

    [Theory]
    [InlineData("ghp_fakevalue0123456789abcdefghijklmnop")]
    [InlineData("FAKEVALUETYPEDWHERETHENAMEGOES0123")]
    public void Secret_never_prints_a_value_typed_where_the_name_goes(string typed)
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });
        var output = new StringWriter();
        var error = new StringWriter();

        // A valid-looking all-caps value passes the name check; the short stdin is then refused.
        var set = Program.Run(["secret", "set", typed], new StringReader("short\n"), output, error, host);
        var remove = Program.Run(["secret", "remove", typed], TextReader.Null, output, error, host);

        Assert.NotEqual(Program.Ok, set);
        Assert.NotEqual(Program.Ok, remove);
        Assert.DoesNotContain(typed, output.ToString() + error);
    }

    [Fact]
    public void Secret_on_a_corrupt_store_says_what_to_do_and_does_not_crash()
    {
        using var data = new TempDir();
        var file = data.Write("secrets.json", "{ not json");
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });
        var error = new StringWriter();

        var set = Program.Run(["secret", "set", "FAKE_A_PAT"], new StringReader("fake-secret-value-0123456789\n"), new StringWriter(), error, host);
        var list = Run(host, "secret", "list");

        Assert.Equal(Program.Found, set);
        Assert.Contains("secrets.json cannot be read", error.ToString());
        Assert.Contains("removing the file", error.ToString());
        Assert.Equal(Program.Found, list.Code);
        Assert.Contains("secrets.json cannot be read", list.Error);
        Assert.Equal("{ not json", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public void Secret_set_drops_a_byte_order_mark_on_stdin(string encoding)
    {
        const string fake = "fake-secret-value-0123456789";
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });
        var enc = encoding == "utf-8" ? (System.Text.Encoding)new System.Text.UTF8Encoding(true) : new System.Text.UnicodeEncoding(false, true);
        var bytes = enc.GetPreamble().Concat(enc.GetBytes(fake + "\r\n")).ToArray();
        var error = new StringWriter();

        var code = Program.Run(["secret", "set", "FAKE_A_PAT"], Program.StdinReader(new MemoryStream(bytes)), new StringWriter(), error, host);

        Assert.True(code == Program.Ok, error.ToString());
        Assert.Equal(["FAKE_A_PAT"], new Terroir.Core.Hooks.SecretStore(data.Path).Find(fake));
        Assert.Equal(["FAKE_A_PAT"], new Terroir.Core.Hooks.SecretStore(data.Path).Find("\"" + fake + "\""));
    }

    [Fact]
    public void Secret_set_refuses_stdin_that_is_not_utf8()
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });
        var bytes = System.Text.Encoding.ASCII.GetBytes("fake-secret-value-0123456789").Concat(new byte[] { 0xFF, 0xFE, 0x41 }).ToArray();
        var error = new StringWriter();

        var code = Program.Run(["secret", "set", "FAKE_A_PAT"], Program.StdinReader(new MemoryStream(bytes)), new StringWriter(), error, host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("not UTF-8", error.ToString());
        Assert.DoesNotContain("fake-secret-value", error.ToString());
    }

    [Theory]
    [InlineData("secret")]
    [InlineData("secret", "set")]
    [InlineData("secret", "list", "extra")]
    [InlineData("secret", "rotate", "FAKE_A_PAT")]
    public void Secret_usage_errors(params string[] args)
    {
        Assert.Equal(Program.Usage, Run(args).Code);
    }

    [Fact]
    public void Unknown_command_is_a_usage_error()
    {
        var (code, _, error) = Run("deploy");

        Assert.Equal(Program.Usage, code);
        Assert.Contains("unknown command 'deploy'", error);
    }

    [Fact]
    public void Doctor_reports_the_data_root()
    {
        // Nothing answers on this port: doctor also says the hooks will fail closed (exit 1).
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            ["TERROIR_DATA"] = "/nonexistent/terroir-data",
            ["TERROIR_PORT"] = ServiceTestKit.FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        var (_, output, _) = Run(host, "doctor");

        Assert.Contains("data root  /nonexistent/terroir-data (not created yet)", output);
    }

    private const string NoRegistryNote = "note: no Project registry here, the Project id was not checked";

    [Fact]
    public void A_revoke_of_a_mistyped_pack_is_refused_and_changes_nothing()
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_DATA"] = data.Path });

        var (code, output, error) = Run(host, "revoke", "githb", "--project", "example");

        Assert.Equal(Program.Found, code);
        Assert.Contains("githb is not a pack (azure-devops, tfvc, github, gitlab) or mcp:<server>.", error);
        Assert.DoesNotContain("done", output);
        Assert.False(File.Exists(Path.Combine(data.Path, "control.json")), "the refused revoke wrote the control state");
    }

    [Fact]
    public void A_restore_of_dotnet_is_refused()
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_DATA"] = data.Path });

        var (code, _, error) = Run(host, "restore", "dotnet", "--project", "example");

        Assert.Equal(Program.Found, code);
        Assert.Contains("dotnet brings no remote-write check: revoking it would stop nothing.", error);
    }

    [Fact]
    public void Without_a_Project_registry_the_id_is_not_checked_and_the_command_says_so()
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_DATA"] = data.Path });

        var (code, output, error) = Run(host, "revoke", "GitHub", "--project", "example");

        Assert.True(code == Program.Ok, error);
        Assert.Contains(NoRegistryNote, output);
        Assert.Contains("revoked: github for example", output);
        var (killCode, killOutput, _) = Run(host, "kill", "--project", "example");
        Assert.Equal(Program.Ok, killCode);
        Assert.Contains(NoRegistryNote, killOutput);
    }

    [Fact]
    public void A_kill_of_everything_needs_no_registry_and_prints_no_note()
    {
        using var data = new TempDir();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_DATA"] = data.Path });

        var (code, output, _) = Run(host, "kill");

        Assert.Equal(Program.Ok, code);
        Assert.DoesNotContain(NoRegistryNote, output);
    }

    [Fact]
    public void Doctor_says_macos_is_untested()
    {
        var (_, output, _) = Run(new FakeHost(HostOs.MacOS, "/Users/someone"), "doctor");

        Assert.Contains("macOS is untested", output);
    }

    [Fact]
    public void Check_names_reports_where_without_saying_which_name()
    {
        using var project = new TempDir();
        project.Write(".agentic/project.json", "// names\n{ \"private_names\": [\"Contoso\"] }\n");
        using var repo = new TempDir();
        repo.Write("docs/leak.md", "intro\nworking for Contoso\n");

        var (code, output, _) = Run("check-names", "--repo", repo.Path, "--project", project.Path);

        Assert.Equal(Program.Found, code);
        Assert.Contains("docs/leak.md:2: a private name", output);
        Assert.DoesNotContain("Contoso", output);
    }

    [Fact]
    public void Check_names_with_files_from_skips_files_not_listed()
    {
        using var project = new TempDir();
        project.Write(".agentic/project.json", "{ \"private_names\": [\"Contoso\"] }\n");
        using var repo = new TempDir();
        repo.Write("README.md", "generic text\n");
        repo.Write(".agentic/project.json", "{ \"root\": \"D:/clients/contoso\" }\n"); // git-ignored, never committed

        var (code, output, _) = RunWithInput("README.md\n", "check-names", "--repo", repo.Path, "--project", project.Path, "--files-from", "-");

        Assert.Equal(Program.Ok, code);
        Assert.Contains("clean: 1 private name(s) checked in 1 file(s)", output);
    }

    [Fact]
    public void Check_names_with_files_from_still_finds_a_listed_file()
    {
        using var project = new TempDir();
        project.Write(".agentic/project.json", "{ \"private_names\": [\"Contoso\"] }\n");
        using var repo = new TempDir();
        repo.Write("docs/leak.md", "working for Contoso\n");

        var (code, output, _) = RunWithInput("docs/leak.md\r\ndocs/deleted.md\n\n", "check-names", "--repo", repo.Path, "--project", project.Path, "--files-from", "-");

        Assert.Equal(Program.Found, code);
        Assert.Contains("docs/leak.md:1: a private name", output);
    }

    [Theory]
    [InlineData("../outside.md")]
    [InlineData("/etc/passwd")]
    public void Check_names_refuses_a_listed_path_outside_the_repository(string listed)
    {
        using var project = new TempDir();
        project.Write(".agentic/project.json", "{ \"private_names\": [\"Contoso\"] }\n");
        using var repo = new TempDir();

        var (code, _, error) = RunWithInput(listed + "\n", "check-names", "--repo", repo.Path, "--project", project.Path, "--files-from", "-");

        Assert.Equal(Program.Usage, code);
        Assert.Contains("outside the repository", error);
    }

    private static (int Code, string Output, string Error) RunWithInput(string input, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = Program.Run(args, new StringReader(input), output, error, new FakeHost(HostOs.Linux, "/home/someone"));
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Check_names_on_a_clean_repository_passes()
    {
        using var project = new TempDir();
        project.Write(".agentic/project.json", "{ \"private_names\": [\"Contoso\", \"Fabrikam\",], }\n");
        using var repo = new TempDir();
        repo.Write("README.md", "generic text\n");

        var (code, output, _) = Run("check-names", "--repo", repo.Path, "--project", project.Path);

        Assert.Equal(Program.Ok, code);
        Assert.Contains("clean: 2 private name(s) checked", output);
    }

    [Fact]
    public void Check_names_without_a_project_config_is_a_usage_error()
    {
        using var project = new TempDir();
        using var repo = new TempDir();

        var (code, _, error) = Run("check-names", "--repo", repo.Path, "--project", project.Path);

        Assert.Equal(Program.Usage, code);
        Assert.Contains("no .agentic/project.json", error);
    }
}
