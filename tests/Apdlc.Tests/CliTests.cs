using Apdlc.Cli;
using Apdlc.Core.Platform;

namespace Apdlc.Tests;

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
        Assert.StartsWith($"apdlc {Apdlc.Core.ProductInfo.Version}", output);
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

        Assert.Contains($"apdlc {command}", output);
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
            ["APDLC_DATA"] = "/nonexistent/apdlc-data",
            ["APDLC_PORT"] = ServiceTestKit.FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        var (_, output, _) = Run(host, "doctor");

        Assert.Contains("data root  /nonexistent/apdlc-data (not created yet)", output);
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
