using System.Text.Json;
using Apdlc.Core.Hooks;
using Apdlc.Core.Projects;

namespace Apdlc.Tests;

/// <summary>
/// The Project of a call from every target (SEC-A04, D3 narrow reading): the cwd, a linked
/// worktree's main checkout, each <c>git -C</c>, the file of an edit. A call is refused only when a
/// target lies under a registered root whose configuration cannot be read, or when it touches two
/// Projects; outside every registered root it keeps the core rules only.
/// </summary>
public sealed class ProjectResolverTests : IDisposable
{
    private readonly HostFixture _root = new("apdlc-resolver-");

    public ProjectResolverTests()
    {
        _root.Write("proj/.agentic/project.json", """{ "project": { "id": "example" } }""");
        _root.Write("proj/repos/example/.git/HEAD", "ref: refs/heads/main\n");
        _root.Write("proj/repos/example/.git/worktrees/wt/gitdir", _root.Host("wt", ".git") + "\n");
        _root.Write("proj/repos/example/.git/worktrees/wt/commondir", "../..\n");
        _root.Write("wt/.git", "gitdir: " + _root.Host("proj", "repos", "example", ".git", "worktrees", "wt") + "\n");
        _root.Write("other/.agentic/project.json", """{ "project": { "id": "other" } }""");
        Directory.CreateDirectory(Path.Combine(_root.Local, "elsewhere"));
    }

    public void Dispose() => _root.Dispose();

    private ProjectResolver Resolver(params string[] registered) =>
        new(new ProjectLocator(_root.Paths), registered, _root.Paths);

    private static HookPayload Bash(string command, string cwd) => HookPayload.Parse(
        "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":" + JsonSerializer.Serialize(cwd) +
        ",\"tool_input\":{\"command\":" + JsonSerializer.Serialize(command) + "}}", "PreToolUse");

    private static HookPayload Tool(string tool, string field, string path, string cwd) => HookPayload.Parse(
        "{\"session_id\":\"s\",\"tool_name\":\"" + tool + "\",\"cwd\":" + JsonSerializer.Serialize(cwd) +
        ",\"tool_input\":{" + JsonSerializer.Serialize(field) + ":" + JsonSerializer.Serialize(path) + "}}", "PreToolUse");

    [Fact]
    public void Cwd_inside_the_Project_finds_it()
    {
        var r = Resolver().Resolve(Bash("git status", _root.Host("proj", "repos", "example")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void A_temp_worktree_finds_the_main_Project()
    {
        var r = Resolver().Resolve(Bash("git status", _root.Host("wt")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Equal(HostPath.Normalise(_root.Host("proj"), null), r.Project?.HostRoot);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void A_relative_gitdir_worktree_finds_the_main_Project()
    {
        // git worktree add --relative-paths (git 2.48): a relative gitdir: and a relative commondir.
        _root.Write("proj/repos/example/.git/worktrees/rel/commondir", "../..\n");
        _root.Write("rel/.git", "gitdir: ../proj/repos/example/.git/worktrees/rel\n");

        var r = Resolver().Resolve(Bash("git status", _root.Host("rel", "src")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Null(r.Problem);
        Assert.Equal(HostPath.Normalise(_root.Host("proj", "repos", "example"), null), ProjectResolver.MainCheckout(_root.Host("rel"), _root.Paths));
    }

    [Fact]
    public void A_main_checkout_or_a_plain_folder_has_no_main_checkout()
    {
        Assert.Null(ProjectResolver.MainCheckout(_root.Host("proj", "repos", "example"), _root.Paths));
        Assert.Null(ProjectResolver.MainCheckout(_root.Host("elsewhere"), _root.Paths));
    }

    [Fact]
    public void A_network_gitdir_gives_no_main_checkout()
    {
        _root.Write("net/.git", "gitdir: \\\\server\\share\\example\\.git\\worktrees\\net\n");

        Assert.Null(ProjectResolver.MainCheckout(_root.Host("net"), _root.Paths));
        Assert.Equal(new ProjectResolution(null, null), Resolver().Resolve(Bash("git status", _root.Host("net"))));
    }

    [Fact]
    public void Git_C_into_a_Project_finds_it()
    {
        var r = Resolver().Resolve(Bash($"git -C {_root.Host("proj", "repos", "example").Replace('\\', '/')} commit -m x", _root.Host("elsewhere")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void Git_C_relative_to_the_cwd_and_composed_finds_the_Project()
    {
        var r = Resolver().Resolve(Bash("git -C ../proj -C repos/example commit -m x", _root.Host("elsewhere")));

        Assert.Equal("example", r.Project?.Config.Id);
    }

    [Fact]
    public void A_file_target_finds_its_Project()
    {
        var r = Resolver().Resolve(Tool("Write", "file_path", _root.Host("wt", "notes.md"), _root.Host("elsewhere")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void Two_Projects_in_one_call_is_a_problem()
    {
        var r = Resolver().Resolve(Bash($"git -C {_root.Host("other").Replace('\\', '/')} commit -m x", _root.Host("proj", "repos", "example")));

        Assert.Contains("two Projects", r.Problem);
        Assert.Null(r.Project);
    }

    [Fact]
    public void An_edit_in_another_Project_is_a_problem()
    {
        var r = Resolver().Resolve(Tool("Edit", "file_path", _root.Host("other", "a.md"), _root.Host("wt")));

        Assert.Contains("two Projects", r.Problem);
    }

    [Fact]
    public void A_registered_root_without_a_project_json_is_a_problem()
    {
        _root.Write("bare/repos/x/README.md", "x");
        var cwd = _root.Host("bare", "repos", "x");

        var registered = Resolver(_root.Host("proj"), _root.Host("bare")).Resolve(Bash("git status", cwd));
        var unregistered = Resolver(_root.Host("proj")).Resolve(Bash("git status", cwd));

        Assert.Null(registered.Project);
        Assert.Contains(".agentic/project.json", registered.Problem);
        Assert.Equal(new ProjectResolution(null, null), unregistered);
    }

    [Fact]
    public void A_registered_root_does_not_take_the_id_of_a_Project_above_it()
    {
        _root.Write("proj/nested/README.md", "x");

        var r = Resolver(_root.Host("proj", "nested")).Resolve(Bash("git status", _root.Host("proj", "nested")));

        Assert.Contains(".agentic/project.json", r.Problem);
    }

    [Fact]
    public void An_unreadable_C_word_under_registered_roots_is_a_problem()
    {
        var command = "git -C \"$X\" commit -m x";

        var registered = Resolver(_root.Host("proj")).Resolve(Bash(command, _root.Host("elsewhere")));
        var none = Resolver().Resolve(Bash(command, _root.Host("elsewhere")));

        Assert.Equal(ProjectResolver.DirectoryBuiltAtRunTime, registered.Problem);
        Assert.Contains("write the directory literally", registered.Problem);
        Assert.DoesNotContain(".agentic/project.json", registered.Problem);
        Assert.Equal(new ProjectResolution(null, null), none);
    }

    [Fact]
    public void A_literal_C_directory_with_parentheses_finds_its_Project()
    {
        _root.Write("proj/repos/x (86)/README.md", "x");
        var dir = _root.Host("proj", "repos", "x (86)").Replace('\\', '/');

        var r = Resolver(_root.Host("proj")).Resolve(Bash($"git -C \"{dir}\" commit -m x", _root.Host("elsewhere")));

        Assert.Equal("example", r.Project?.Config.Id);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void A_target_in_an_unreadable_registered_root_is_skipped_but_counts_unless_it_is_the_cwd()
    {
        var unreadable = HostPath.Normalise(_root.Host("other"), null)!;
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [_root.Host("other")], _root.Paths,
            p => HostPath.Within(HostPath.Normalise(p, null)!, unreadable) ? unreadable : null);

        // The cwd there is core.project-access's to judge; another target there is a problem here.
        Assert.Equal(new ProjectResolution(null, null), resolver.Resolve(Bash("git status", _root.Host("other"))));
        Assert.NotNull(resolver.Resolve(Tool("Write", "file_path", _root.Host("other", "a.md"), _root.Host("elsewhere"))).Problem);
    }

    [Fact]
    public void Outside_every_Project_and_root_is_core_only()
    {
        Assert.Equal(new ProjectResolution(null, null), Resolver(_root.Host("proj")).Resolve(Bash("git commit -m x", _root.Host("elsewhere"))));
    }

    [Theory]
    [InlineData("git -C a commit", "bash", "a")]
    [InlineData("git -Ca commit", "bash", "a")]
    [InlineData("git -C a -C b commit", "bash", "a/b")]
    [InlineData("git -C a -C /x commit", "bash", "/x")]
    [InlineData("git -C a -C D:/x commit", "bash", "D:/x")]
    [InlineData("git -C \"D:\\x y\\z\" commit", "bash", "D:\\x y\\z")]
    [InlineData("git -C 'D:\\x' commit", "bash", "D:\\x")]
    [InlineData("git -C D:\\\\x commit", "bash", "D:\\x")]
    [InlineData("git -C D:\\x commit", "powershell", "D:\\x")]
    [InlineData("git -C \"D:\\x\" commit", "powershell", "D:\\x")]
    [InlineData("git -C \"C:/Program Files (x86)/repo\" commit", "bash", "C:/Program Files (x86)/repo")]
    [InlineData("git -C 'C:/Program Files (x86)/repo' commit", "bash", "C:/Program Files (x86)/repo")]
    [InlineData("git -C \"C:/Program Files (x86)/repo\" commit", "powershell", "C:/Program Files (x86)/repo")]
    [InlineData("git -C 'C:/Program Files (x86)/repo' commit", "powershell", "C:/Program Files (x86)/repo")]
    [InlineData("git status", "bash", null)]
    public void Git_C_gives_the_directory_as_git_composes_it(string command, string shell, string? directory)
    {
        var call = Assert.Single(Apdlc.Core.Shell.GitCallAnalysis.Calls(command, shell));

        Assert.Equal(directory, call.Directory);
        Assert.False(call.DirectoryUnreadable);
    }

    [Theory]
    [InlineData("git -C \"$X\" commit", "bash")]
    [InlineData("git -C $(pwd) commit", "bash")]
    [InlineData("git -C `pwd` commit", "bash")]
    [InlineData("git -C ok -C \"${X}\" commit", "bash")]
    [InlineData("git -C $env:X commit", "powershell")]
    [InlineData("git -C (Get-Location) commit", "powershell")]
    [InlineData("git -C \"$(Get-Location)/x\" commit", "powershell")]
    [InlineData("git -C \"$(pwd) (x86)\" commit", "bash")]
    public void A_C_word_that_cannot_be_read_is_unreadable(string command, string shell)
    {
        var call = Assert.Single(Apdlc.Core.Shell.GitCallAnalysis.Calls(command, shell));

        Assert.True(call.DirectoryUnreadable);
    }

    [Fact]
    public void A_worktree_path_maps_to_its_place_in_the_Project()
    {
        var project = new ProjectLocator(_root.Paths).Find(_root.Host("proj"))!;

        Assert.Equal("repos/example/src/a.cs", ProjectResolver.ProjectRelative(project, HostPath.Normalise(_root.Host("wt", "src", "a.cs"), null), _root.Paths));
        Assert.Equal("repos/example", ProjectResolver.ProjectRelative(project, HostPath.Normalise(_root.Host("wt"), null), _root.Paths));
        Assert.Null(ProjectResolver.ProjectRelative(project, HostPath.Normalise(_root.Host("elsewhere", "a.cs"), null), _root.Paths));
    }
}
