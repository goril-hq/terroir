using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The files <c>check-names</c> and <c>vectors</c> read belong to a repository or a Project, where a
/// program can put a pipe in place of one. Such a file is said not to be read, and is a failure: it is
/// never waited for, and never taken for a clean or a passing one.
/// </summary>
public sealed class CommandFileReadsTests : IDisposable
{
    private const string Vectors = """{ "rule": "written-text", "vectors": [ { "id": "v1", "name": "v1", "kind": "dispatch", "input": { "Json": "{" }, "expect": "2" } ] }""";

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private readonly TempDir _dir = new();

    public CommandFileReadsTests()
    {
        _dir.Write("project/.agentic/project.json", """{ "project": { "id": "example" }, "private_names": ["Contoso"] }""");
        _dir.Write("repo/a.md", "nothing\n");
        _dir.Write("vectors/a.json", Vectors);
    }

    public void Dispose() => _dir.Dispose();

    private string At(string relative) => Path.Combine([_dir.Path, .. relative.Split('/')]);

    private static async Task<(int Code, string Output)> Run(string input, params string[] args)
    {
        var output = new StringWriter();
        var host = new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, Path.GetTempPath(), new());
        var code = await Task.Run(() => Program.Run(args, new StringReader(input), output, new StringWriter(), host)).WaitAsync(Soon);
        return (code, output.ToString());
    }

    private Task<(int Code, string Output)> CheckNames() => Run("", "check-names", "--repo", At("repo"), "--project", At("project"));

    private Task<(int Code, string Output)> CheckListed(string files) =>
        Run(files, "check-names", "--repo", At("repo"), "--project", At("project"), "--files-from", "-");

    private Task<(int Code, string Output)> Replay(string input) => Run("", "vectors", "--project", At("project"), At(input));

    private static void MakePipe(string path)
    {
        using var make = System.Diagnostics.Process.Start("mkfifo", [path]);
        make.WaitForExit();
        Assert.Equal(0, make.ExitCode);
    }

    private static void AssertNotChecked((int Code, string Output) result, string file)
    {
        Assert.Equal(Program.Found, result.Code);
        Assert.Contains($"{file}: not checked, ", result.Output);
        Assert.DoesNotContain("clean", result.Output);
    }

    private static void AssertNotRun((int Code, string Output) result, string file)
    {
        Assert.Equal(Program.Found, result.Code);
        Assert.Contains($"{file}: not run, ", result.Output);
    }

    [Fact]
    public async Task A_clean_repository_and_passing_vectors_are_told_so()
    {
        var names = await CheckNames();
        Assert.Equal(Program.Ok, names.Code);
        Assert.StartsWith("clean: 1 private name(s) checked in 1 file(s)", names.Output);

        var vectors = await Replay("vectors");
        Assert.Equal(Program.Ok, vectors.Code);
        Assert.Contains("total: 1 of 1 match", vectors.Output);
    }

    [Fact]
    public async Task A_file_another_program_holds_is_not_clean_and_the_others_are_still_checked()
    {
        using var held = new FileStream(_dir.Write("repo/held.md", "nothing\n"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _dir.Write("repo/z.md", "one\nContoso\n");

        var tree = await CheckNames();
        AssertNotChecked(tree, "held.md");
        Assert.Contains("z.md:2: a private name", tree.Output);
        AssertNotChecked(await CheckListed("a.md\nheld.md\n"), "held.md");
    }

    [Fact]
    public async Task Vectors_another_program_holds_do_not_pass_and_the_others_still_run()
    {
        using var held = new FileStream(_dir.Write("vectors/held.json", Vectors), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var folder = await Replay("vectors");
        AssertNotRun(folder, "held.json");
        Assert.Contains("a.json: 1 of 1 match", folder.Output);
        AssertNotRun(await Replay("vectors/held.json"), "held.json");
    }

    // The limit is for a configuration: a repository can hold a longer text, and its end is checked too.
    [Fact]
    public async Task A_long_text_is_checked_to_its_end()
    {
        const string line = "a plain line of text\n";
        var lines = PlainFile.MaxBytes / line.Length + 1;
        _dir.Write("repo/long.txt", string.Concat(Enumerable.Repeat(line, lines)) + "contoso\n");

        var result = await CheckNames();

        Assert.Equal(Program.Found, result.Code);
        Assert.Contains($"long.txt:{lines + 1}: a private name", result.Output);
    }

    [Fact]
    public async Task Vectors_over_the_limit_are_not_run()
    {
        const string item = "\"a plain line of text\",\n";
        _dir.Write("vectors/big.json", "{ \"pad\": [" + string.Concat(Enumerable.Repeat(item, PlainFile.MaxBytes / item.Length + 1)) + "0]," + Vectors.TrimStart()[1..]);

        AssertNotRun(await Replay("vectors/big.json"), "big.json");
    }

    [PosixFact]
    public async Task A_pipe_in_the_repository_is_not_waited_for()
    {
        MakePipe(At("repo/pipe.md"));

        AssertNotChecked(await CheckNames(), "pipe.md");
        AssertNotChecked(await CheckListed("a.md\npipe.md\n"), "pipe.md");
    }

    [PosixTheory]
    [InlineData("pipe")]
    [InlineData("device")]
    public async Task Vectors_that_never_end_are_not_waited_for(string kind)
    {
        if (kind == "pipe")
        {
            MakePipe(At("vectors/endless.json"));
        }
        else
        {
            File.CreateSymbolicLink(At("vectors/endless.json"), "/dev/zero");
        }

        AssertNotRun(await Replay("vectors"), "endless.json");
        AssertNotRun(await Replay("vectors/endless.json"), "endless.json");
    }
}
