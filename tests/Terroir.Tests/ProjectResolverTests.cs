using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;

namespace Terroir.Tests;

/// <summary>
/// The Project of a call from every target (SEC-A04, D3 narrow reading): the cwd, a linked
/// worktree's main checkout, each <c>git -C</c>, the file of an edit. A call is refused only when a
/// target lies under a registered root whose configuration cannot be read, or when it touches two
/// Projects; outside every registered root it keeps the core rules only.
/// </summary>
public sealed class ProjectResolverTests : IDisposable
{
    private readonly HostFixture _root = new("terroir-resolver-");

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

    // ---- the Projects a call may belong to (the kill switch reads them) ----

    [Fact]
    public void A_known_Project_or_none_has_no_scope_of_its_own()
    {
        var resolver = Resolver(_root.Host("proj"), _root.Host("other"));

        Assert.Null(resolver.Look(Bash("git status", _root.Host("proj")), []).Scope);
        Assert.Null(resolver.Look(Bash("git status", _root.Host("elsewhere")), []).Scope);
    }

    // A root the service cannot list, whose project.json still opens: its id must not be ruled out.
    [Fact]
    public void An_unlistable_root_keeps_its_own_id_in_the_scope()
    {
        var root = _root.Host("proj");
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [root, _root.Host("other")], _root.Paths,
            path => HostPath.Within(HostPath.Normalise(path, null)!, HostPath.Normalise(root, null)!) ? root : null);

        foreach (var cwd in new[] { _root.Host("proj"), _root.Host("wt") })
        {
            var scope = resolver.Look(Bash("git status", cwd), []).Scope!;
            Assert.True(scope.MayBe("example"));
            Assert.False(scope.MayBe("other"));
        }
    }

    // A registered root without its configuration, under a Project of its own: the one above is
    // touched, and the root's own id is unknown.
    [Fact]
    public void A_root_that_lost_its_configuration_under_another_Project_may_be_a_third()
    {
        var scope = Resolver(_root.Host("proj"), _root.Host("proj", "inner")).Look(Bash("git status", _root.Host("proj", "inner")), []).Scope!;

        Assert.NotNull(scope.Touched("example"));
        Assert.True(scope.MayBe("lost"));
    }

    // The checkout is in a folder no root registers, its configuration broken: its id is unknown.
    [Fact]
    public void A_worktree_in_a_Project_whose_checkout_is_in_a_broken_one_has_an_unknown_Project()
    {
        _root.Write("proj/.agentic/project.json", "{ broken");
        _root.Write("other/wt/.git", "gitdir: " + _root.Host("proj", "repos", "example", ".git", "worktrees", "wt") + "\n");

        var r = Resolver(_root.Host("other")).Look(Bash("git status", _root.Host("other", "wt")), []);

        Assert.Null(r.Failure);
        Assert.Equal("other", r.Project?.Config.Id);
        Assert.True(r.Scope!.MayBe("example"));
    }

    // The folder is in a Project that can be read, the checkout in one that cannot be listed.
    [Fact]
    public void A_worktree_whose_checkout_cannot_be_listed_still_touches_the_Project_of_its_folder()
    {
        _root.Write("other/wt/.git", "gitdir: " + _root.Host("proj", "repos", "example", ".git", "worktrees", "wt") + "\n");
        var root = HostPath.Normalise(_root.Host("proj"), null)!;
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [root, _root.Host("other")], _root.Paths,
            path => HostPath.Within(HostPath.Normalise(path, null)!, root) ? root : null);

        var scope = resolver.Look(Bash("git status", _root.Host("other", "wt")), []).Scope!;

        Assert.NotNull(scope.Touched("other"));
        Assert.True(scope.MayBe("example"));
    }

    // Unread git calls widen the scope of the kill switch only: core.project-scope judges as before.
    [Fact]
    public void A_git_call_that_cannot_be_read_gives_no_problem()
    {
        var r = Resolver(_root.Host("proj")).Look(Bash("git $OPTS push", _root.Host("proj")), []);

        Assert.Null(r.Problem);
        Assert.Equal("example", r.Project?.Config.Id);
        Assert.True(r.Scope!.MayBe("other"));
    }

    // Shadow may block nothing but the kill: an access check that fails is a failure kept, not thrown.
    [Fact]
    public void An_access_check_that_fails_does_not_throw()
    {
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [_root.Host("proj")], _root.Paths, _ => throw new InvalidOperationException("x"));

        var r = resolver.Look(Bash("git status", _root.Host("proj")), []);

        Assert.IsType<InvalidOperationException>(r.Failure);
        Assert.True(r.Scope!.MayBe("example"));
    }

    // Targets that cannot be read to the end: the call may be anywhere, and the failure is kept.
    [Fact]
    public void Targets_that_cannot_be_read_may_be_anywhere()
    {
        using var passed = Deadline.Start(TimeSpan.Zero);
        var r = Resolver(_root.Host("proj")).Look(Bash("git -C x status && git push", _root.Host("proj")), []);

        Assert.NotNull(r.Failure);
        Assert.True(r.Scope!.MayBe("example"));
    }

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
        Assert.Equal((null, null), (none.Project, none.Problem));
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
        var here = resolver.Resolve(Bash("git status", _root.Host("other")));
        Assert.Equal((null, null), (here.Project, here.Problem));
        Assert.NotNull(resolver.Resolve(Tool("Write", "file_path", _root.Host("other", "a.md"), _root.Host("elsewhere"))).Problem);
    }

    [Fact]
    public void A_worktree_whose_main_checkout_lies_in_an_unreadable_registered_root_is_a_problem()
    {
        // From the main checkout the call is core.project-access's; from a worktree outside the root
        // nothing else sees the root, so the resolver says so.
        var unreadable = HostPath.Normalise(_root.Host("proj"), null)!;
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [_root.Host("proj")], _root.Paths,
            p => HostPath.Within(HostPath.Normalise(p, null)!, unreadable) ? unreadable : null);

        var r = resolver.Resolve(Bash("git commit -m x", _root.Host("wt")));

        Assert.Null(r.Project);
        Assert.Equal(ProjectResolver.Unconfigured, r.Problem);
    }

    [Fact]
    public void A_worktree_inside_another_Project_still_checks_its_main_checkout()
    {
        // The worktree's own folder finds a Project; its main checkout lies in an unreadable root.
        _root.Write("proj/repos/example/.git/worktrees/w3/commondir", "../..\n");
        _root.Write("other/w3/.git", "gitdir: " + _root.Host("proj", "repos", "example", ".git", "worktrees", "w3") + "\n");
        var unreadable = HostPath.Normalise(_root.Host("proj"), null)!;
        var resolver = new ProjectResolver(new ProjectLocator(_root.Paths), [_root.Host("proj")], _root.Paths,
            p => HostPath.Within(HostPath.Normalise(p, null)!, unreadable) ? unreadable : null);

        Assert.Equal(ProjectResolver.Unconfigured, resolver.Resolve(Bash("git commit -m x", _root.Host("other", "w3"))).Problem);
    }

    [Fact]
    public void A_worktree_whose_main_checkout_lies_in_a_registered_root_without_project_json_is_a_problem()
    {
        _root.Write("bare/repos/y/.git/HEAD", "ref: refs/heads/main\n");
        _root.Write("bare/repos/y/.git/worktrees/w2/commondir", "../..\n");
        _root.Write("bare/repos/y/.git/worktrees/w2/gitdir", _root.Host("w2", ".git") + "\n");
        _root.Write("w2/.git", "gitdir: " + _root.Host("bare", "repos", "y", ".git", "worktrees", "w2") + "\n");

        var registered = Resolver(_root.Host("proj"), _root.Host("bare")).Resolve(Bash("git commit -m x", _root.Host("w2")));
        var unregistered = Resolver(_root.Host("proj")).Resolve(Bash("git commit -m x", _root.Host("w2")));

        Assert.Null(registered.Project);
        Assert.Equal(ProjectResolver.Unconfigured, registered.Problem);
        Assert.Equal(new ProjectResolution(null, null), unregistered);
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
        var call = Assert.Single(Terroir.Core.Shell.GitCallAnalysis.Calls(command, shell));

        Assert.Equal(directory, call.Directory);
        Assert.False(call.DirectoryUnreadable);
    }

    // git takes an empty -C as "stay here": the word is its value, never the verb.
    [Theory]
    [InlineData("git -C \"\" push origin main", "bash", "push")]
    [InlineData("git -C '' commit -m x", "bash", "commit")]
    [InlineData("git -C \"\" -C a push", "bash", "push")]
    [InlineData("git -c \"\" push", "bash", "push")]
    [InlineData("git --git-dir \"\" push", "bash", "push")]
    [InlineData("git --work-tree '' push", "bash", "push")]
    [InlineData("git -C \"\" push origin main", "powershell", "push")]
    [InlineData("git -C '' commit -m x", "powershell", "commit")]
    public void An_empty_option_value_is_not_the_verb(string command, string shell, string verb)
    {
        var call = Assert.Single(Terroir.Core.Shell.GitCallAnalysis.Calls(command, shell));

        Assert.Equal(verb, call.Verb);
        Assert.Equal(command.Contains("-C \"\" -C a", StringComparison.Ordinal) ? "a" : null, call.Directory);
        Assert.False(call.DirectoryUnreadable);
    }

    // After the verb an empty word is still dropped, as before: only global options keep theirs.
    [Theory]
    [InlineData("git commit -c \"\" -m x", "bash")]
    [InlineData("git commit -c '' -m x", "powershell")]
    public void An_empty_word_after_the_verb_is_dropped(string command, string shell)
    {
        var call = Assert.Single(Terroir.Core.Shell.GitCallAnalysis.Calls(command, shell));

        Assert.Equal("commit", call.Verb);
        Assert.Equal(["-c", "-m", "x"], call.Args);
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
        var call = Assert.Single(Terroir.Core.Shell.GitCallAnalysis.Calls(command, shell));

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

    [Fact]
    public void A_worktree_inside_the_Project_root_maps_to_its_main_checkout()
    {
        _root.Write("proj/repos/example/.git/worktrees/x/commondir", "../..\n");
        _root.Write("proj/repos/example/.worktrees/x/.git", "gitdir: " + _root.Host("proj", "repos", "example", ".git", "worktrees", "x") + "\n");
        var project = new ProjectLocator(_root.Paths).Find(_root.Host("proj"))!;

        Assert.Equal("repos/example/sheets/a.md",
            ProjectResolver.ProjectRelative(project, HostPath.Normalise(_root.Host("proj", "repos", "example", ".worktrees", "x", "sheets", "a.md"), null), _root.Paths));
        Assert.Equal("repos/example/src/a.cs", ProjectResolver.ProjectRelative(project, HostPath.Normalise(_root.Host("proj", "repos", "example", "src", "a.cs"), null), _root.Paths));
    }

    // A resolver that records what it is asked to place, or fails.
    private sealed class RecordingPaths(IPathResolver inner) : IPathResolver
    {
        public List<string> Asked { get; } = [];

        public Exception? Error { get; set; }

        public string? Resolve(string hostPath, string? baseHostDirectory)
        {
            Asked.Add(HostPath.Normalise(hostPath, null) ?? hostPath);
            return Error is null ? inner.Resolve(hostPath, baseHostDirectory) : throw Error;
        }
    }

    // The hook route is the hot path: a slow or absent root must cost the start, never a call.
    [Fact]
    public void The_mode_of_a_call_looks_up_its_own_targets_and_never_the_roots()
    {
        var paths = new RecordingPaths(_root.Paths);
        string[] roots = [_root.Host("proj"), _root.Host("other")];
        var normal = roots.Select(r => HostPath.Normalise(r, null)!).ToArray();
        var modes = new ProjectModes(DispatchMode.Shadow, roots, new Dictionary<string, string> { [roots[0]] = "enforce" }, paths);
        Assert.Equal(normal.Order(), paths.Asked.Order()); // once each, at the start

        paths.Asked.Clear();
        var target = HostPath.Normalise(_root.Host("elsewhere"), null)!;
        Assert.Equal(DispatchMode.Shadow, modes.Of([new CallTarget(target, true, _root.Paths), new CallTarget(target, false, _root.Paths)]));
        Assert.Single(paths.Asked, target); // two targets at one place: one look-up
        Assert.Empty(paths.Asked.Intersect(normal));

        paths.Asked.Clear();
        _ = new ProjectModes(DispatchMode.Shadow, roots, null, paths).Of([new CallTarget(target, true, _root.Paths)]);
        Assert.Empty(paths.Asked); // one mode everywhere
    }

    [Fact]
    public void A_deadline_that_passes_while_a_target_is_looked_up_stops_the_call()
    {
        var paths = new RecordingPaths(_root.Paths);
        var root = _root.Host("proj");
        var modes = new ProjectModes(DispatchMode.Shadow, [root], new Dictionary<string, string> { [root] = "enforce" }, paths);
        CallTarget[] targets = [new(HostPath.Normalise(_root.Host("elsewhere"), null), true, _root.Paths)];

        paths.Error = new IOException("not there");
        Assert.Equal(DispatchMode.Shadow, modes.Of(targets));
        paths.Error = new DeadlineExceededException();
        Assert.Throws<DeadlineExceededException>(() => modes.Of(targets));
    }

    // Its disk was not there when the service started: the text of the root still counts.
    [Fact]
    public void A_root_that_cannot_be_looked_up_at_the_start_is_matched_by_its_text()
    {
        var paths = new RecordingPaths(_root.Paths) { Error = new IOException("not there") };
        var root = _root.Host("proj");
        var modes = new ProjectModes(DispatchMode.Shadow, [root], new Dictionary<string, string> { [root] = "enforce" }, paths);

        Assert.Equal(DispatchMode.Enforce, modes.Of([new CallTarget(HostPath.Normalise(_root.Host("proj", "a.md"), null), false, _root.Paths)]));
    }
}
