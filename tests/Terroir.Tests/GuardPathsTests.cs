using System.Diagnostics;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// Writes through a link (slice b): <see cref="GuardPaths.Resolve"/> walks a path from its root and
/// replaces each link with its target, so a junction on a parent folder, or a file not yet created
/// under one, is judged where it really writes; <see cref="GuardPaths.IsGuardOrAbove"/> says whether a
/// link may point at a guard path or a folder above one. On real temp folders: a Windows junction
/// needs no privilege, a symbolic link does (skipped, with the reason, where the runner lacks it).
/// </summary>
public sealed class GuardPathsTests : IDisposable
{
    private readonly HostFixture _fixture = new("terroir-links-");
    private readonly List<string> _links = [];

    public void Dispose()
    {
        // The links first, never through them: a recursive delete must not reach their targets.
        foreach (var link in _links.AsEnumerable().Reverse())
        {
            RemoveLink(link);
        }

        _fixture.Dispose();
    }

    private string Local(string relative) => Path.Combine([_fixture.Local, .. relative.Split('/')]);

    private string Folder(string relative) => Directory.CreateDirectory(Local(relative)).FullName;

    // A folder link: a junction on Windows (no privilege needed), a symbolic link elsewhere.
    private string DirLink(string relative, string target)
    {
        var link = Local(relative);
        if (OperatingSystem.IsWindows())
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, $"mklink /J failed: {p.StandardError.ReadToEnd()}");
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        _links.Add(link);
        return link;
    }

    private static void RemoveLink(string link)
    {
        try
        {
            if (Directory.Exists(link) || new DirectoryInfo(link).LinkTarget is not null)
            {
                Directory.Delete(link);
            }
            else
            {
                File.Delete(link);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A leftover link under the temp folder: the fixture's own delete removes links without following them.
        }
    }

    [Fact]
    public void A_junction_above_the_settings_is_replaced_by_its_target()
    {
        var real = Folder("real/.claude");
        File.WriteAllText(Path.Combine(real, "settings.json"), "{}");
        var x = DirLink("x", Local("real"));

        var resolved = GuardPaths.Resolve(Path.Combine(x, ".claude", "settings.json"));

        Assert.Equal(Path.Combine(real, "settings.json"), resolved, ignoreCase: true);
    }

    [Fact]
    public void A_file_not_yet_created_under_a_junction_resolves_through_it()
    {
        var real = Folder("real/.claude");
        var x = DirLink("x", real);

        Assert.Equal(Path.Combine(real, "hooks", "new.sh"), GuardPaths.Resolve(Path.Combine(x, "hooks", "new.sh")), ignoreCase: true);
    }

    [Fact]
    public void A_chain_of_links_is_followed_to_its_end()
    {
        var real = Folder("real/.claude");
        var y = DirLink("y", real);
        var x = DirLink("x", y);

        Assert.Equal(Path.Combine(real, "settings.json"), GuardPaths.Resolve(Path.Combine(x, "settings.json")), ignoreCase: true);
        Assert.Equal(Decision.Ask, Write("x/settings.json"));
    }

    [Fact]
    public void A_missing_component_leaves_the_rest_as_written()
    {
        var path = Path.Combine(_fixture.Local, "missing", "x", ".claude", "settings.json");

        Assert.Equal(path, GuardPaths.Resolve(path));
    }

    [Fact]
    public void A_component_that_cannot_be_read_leaves_the_rest_as_written()
    {
        // A name the file system refuses to read stands for any component it cannot read.
        var path = Path.Combine(_fixture.Local, "bad<name", "settings.json");

        Assert.Equal(path, GuardPaths.Resolve(path));
    }

    [Fact]
    public void A_path_with_no_link_is_unchanged()
    {
        Folder("plain/sub");
        var path = Path.Combine(Local("plain/sub"), "file.txt");

        Assert.Equal(path, GuardPaths.Resolve(path));
    }

    [Fact]
    public void A_relative_or_network_path_is_never_walked()
    {
        Assert.Equal(@"relative\x", GuardPaths.Resolve(@"relative\x"));
        Assert.Equal(@"\\host\share\.claude\settings.json", GuardPaths.Resolve(@"\\host\share\.claude\settings.json"));
    }

    [SymlinkFact]
    public void A_symbolic_link_to_a_file_is_replaced_by_its_target()
    {
        var real = Folder("real/.claude");
        var target = Path.Combine(real, "settings.json");
        File.WriteAllText(target, "{}");
        var link = Local("notes.json");
        File.CreateSymbolicLink(link, target);
        _links.Add(link);

        Assert.Equal(target, GuardPaths.Resolve(link), ignoreCase: true);
    }

    [SymlinkFact]
    public void A_relative_symbolic_link_resolves_against_its_folder()
    {
        var real = Folder("a/.claude");
        Folder("b");
        var link = Local("b/up");
        Directory.CreateSymbolicLink(link, Path.Combine("..", "a", ".claude"));
        _links.Add(link);

        Assert.Equal(Path.Combine(real, "settings.json"), GuardPaths.Resolve(Path.Combine(link, "settings.json")), ignoreCase: true);
    }

    [Fact]
    public void A_link_cycle_ends_the_walk()
    {
        var c1 = Local("c1");
        var c2 = Local("c2");
        DirLink("c1", c2);
        DirLink("c2", c1);

        Assert.NotEmpty(GuardPaths.Walk(Path.Combine(c1, "settings.json")).Unsure);
    }

    [ShortNameFact]
    public void A_short_name_is_expanded_to_the_long_name()
    {
        // The real volume: Windows resolves the short name, GetLongPathNameW gives the long one.
        var real = Folder("longfoldername");
        Assert.True(Directory.Exists(Path.Combine(_fixture.Local, "LONGFO~1")));

        Assert.Equal(Path.Combine(real, "x.txt"), GuardPaths.Resolve(Path.Combine(_fixture.Local, "LONGFO~1", "x.txt")), ignoreCase: true);
    }

    [Fact]
    public void A_short_name_that_cannot_be_expanded_is_unsure()
    {
        // After a component that cannot be read (or anywhere off Windows), a short name stays unexpanded.
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "bad<name", "CLAUDE~1", "settings.json"));

        Assert.Contains(resolution.Parts.ToList().IndexOf("CLAUDE~1"), resolution.Unsure);
        Assert.EndsWith(Path.Combine(".claude", "settings.json"), resolution.With(resolution.Parts.ToList().IndexOf("CLAUDE~1"), ".claude"));
    }

    [Fact]
    public void A_short_name_is_expanded_by_the_long_name_reader()
    {
        // Volume-independent: a folder whose own name has the short shape stands for a short name the
        // reader expands; the walk then goes on under the long name.
        Folder("CLAUDE~1");
        var real = Folder(".claude");
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "CLAUDE~1", "settings.json"),
            p => p.EndsWith("CLAUDE~1", StringComparison.Ordinal) ? real : p);

        Assert.Equal(Path.Combine(real, "settings.json"), resolution.Path);
        Assert.Empty(resolution.Unsure);
    }

    [Fact]
    public void A_short_name_that_exists_but_does_not_expand_is_unsure()
    {
        Folder("CLAUDE~1");
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "CLAUDE~1", "settings.json"), _ => null);

        Assert.Contains(resolution.Parts.ToList().IndexOf("CLAUDE~1"), resolution.Unsure);
    }

    [Fact]
    public void A_missing_short_name_in_a_readable_folder_is_unsure_when_a_guard_name_could_own_it()
    {
        // A command may create .claude and then write through CLAUDE~1 before the folder exists for the
        // guard: a missing short name whose first letters start a guard name is unsure, on every platform.
        var guardLike = GuardPaths.Walk(Path.Combine(_fixture.Local, "CLAUDE~1", "settings.json"));
        var hooks = GuardPaths.Walk(Path.Combine(_fixture.Local, "HOOKS~1", "pre.sh"));
        var plain = GuardPaths.Walk(Path.Combine(_fixture.Local, "NOTES~1.MD"));

        Assert.Contains(guardLike.Parts.ToList().IndexOf("CLAUDE~1"), guardLike.Unsure);
        Assert.Contains(hooks.Parts.ToList().IndexOf("HOOKS~1"), hooks.Unsure);
        Assert.Empty(plain.Unsure);
    }

    [Theory]
    [InlineData("CLAUDE~1.")]
    [InlineData("CLAUDE~1 ")]
    [InlineData("MCP~1.JSO.")]
    [InlineData("MCP~1.JSO::$DATA")]
    [InlineData("CLAUDE~1::$INDEX_ALLOCATION")]
    public void A_short_name_with_what_Windows_strips_is_still_a_short_name(string component) =>
        Assert.NotEmpty(GuardPaths.Walk(Path.Combine(_fixture.Local, "bad<name", component)).Unsure);

    // A reader that expands the short names of the fixture's guard entries, as GetLongPathNameW does
    // on a volume with 8.3 names, and leaves any other path as its own long name.
    private Func<string, string?> GuardLongNames(string folder, string file) => p =>
        p.EndsWith(Path.DirectorySeparatorChar + "CLAUDE~1", StringComparison.OrdinalIgnoreCase) ? folder :
        p.EndsWith(Path.DirectorySeparatorChar + "MCP~1.JSO", StringComparison.OrdinalIgnoreCase) ? file : p;

    [Theory]
    [InlineData("CLAUDE~1.", "settings.json")]
    [InlineData("CLAUDE~1 ", "settings.json")]
    [InlineData("CLAUDE~1::$INDEX_ALLOCATION", "settings.json")]
    [InlineData("CLAUDE~1:$I30:$INDEX_ALLOCATION", "settings.json")]
    [InlineData("MCP~1.JSO.", null)]
    [InlineData("MCP~1.JSO::$DATA", null)]
    [InlineData("MCP~1.JSO:x", null)]
    public void An_existing_short_name_with_what_Windows_strips_expands_to_the_guard_entry(string component, string? leaf)
    {
        // Readable and existing (the entries stand for the short names, as in the reader tests): the
        // name is expanded without its stream and trailing dots or spaces, then judged as the long name.
        Folder("CLAUDE~1");
        File.WriteAllText(Local("MCP~1.JSO"), "{}");
        var folder = Folder(".claude");
        var file = Local(".mcp.json");
        File.WriteAllText(file, "{}");
        var path = leaf is null ? Path.Combine(_fixture.Local, component) : Path.Combine(_fixture.Local, component, leaf);

        var resolution = GuardPaths.Walk(path, GuardLongNames(folder, file));
        var spelled = GuardPaths.Spell(resolution.Path, null);

        Assert.True(resolution.Unsure.Count > 0 || spelled.EndsWith(leaf is null ? ".mcp.json" : Path.Combine(".claude", leaf), StringComparison.OrdinalIgnoreCase),
            $"{path} walked to {resolution.Path}, unsure [{string.Join(",", resolution.Unsure)}]");
    }

    [NtfsFact]
    public void A_folder_named_with_the_short_shape_and_a_stream_is_not_unsure_when_it_is_its_own_long_name()
    {
        // GetLongPathNameW on the stripped name gives the same name back: a plain folder, no question.
        Folder("backup~1");
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "backup~1::$INDEX_ALLOCATION", "notes.txt"));

        Assert.Empty(resolution.Unsure);
    }

    [ShortNameFact]
    public void A_real_short_name_with_a_stream_expands_to_the_guard_file()
    {
        // The real volume: the short name of .mcp.json with a stream reaches .mcp.json.
        File.WriteAllText(Local(".mcp.json"), "{}");
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "MCP~1.JSO::$DATA"));

        Assert.True(resolution.Unsure.Count > 0 || GuardPaths.Spell(resolution.Path, null).EndsWith(".mcp.json", StringComparison.OrdinalIgnoreCase), resolution.Path);
    }

    [Fact]
    public void Only_the_8_3_shape_is_a_short_name()
    {
        Assert.Empty(GuardPaths.Walk(Path.Combine(_fixture.Local, "bad<name", "x.~1~")).Unsure);
        Assert.Empty(GuardPaths.Walk(Path.Combine(_fixture.Local, "bad<name", "notes~1~old.md")).Unsure);
        Assert.NotEmpty(GuardPaths.Walk(Path.Combine(_fixture.Local, "bad<name", "SETTIN~1.JSO")).Unsure);
    }

    [Fact]
    public void A_short_leaf_is_read_as_the_guard_files_it_might_be()
    {
        var readings = GuardPaths.ShortNameReadings(@"C:\Users\someone\.claude\SETTIN~1.JSO").ToList();

        Assert.Contains(@"C:\Users\someone\.claude\settings.json", readings);
        Assert.Contains(@"C:\Users\someone\.claude\settings.local.json", readings);
        Assert.Contains("~/.claude/settings.json", GuardPaths.ShortNameReadings("~/CLAUDE~1/settings.json"));
        Assert.Contains("~/.claude/settings.json", GuardPaths.ShortNameReadings("~/CLAUDE~1/SETTIN~1.JSO"));
    }

    [Theory]
    [InlineData("~/.cl\\aude/x", "bash", "~/.claude/x")]
    [InlineData("~/.cl''aude/x", "bash", "~/.claude/x")]
    [InlineData("'a\\b'", "bash", "a\\b")]
    [InlineData("\"a\\\"b\"", "bash", "a\"b")]
    [InlineData(".cl^aude", "bash", ".cl^aude")]
    [InlineData(".cl^aude", "cmd", ".claude")]
    [InlineData("C:\\x\\.c`laude", "powershell", "C:\\x\\.claude")]
    [InlineData("C:\\x\\a`tb", "powershell", "C:\\x\\a`tb")]
    [InlineData("'it''s'", "powershell", "it's")]
    public void A_word_is_joined_as_its_shell_joins_it(string word, string shell, string joined) =>
        Assert.Equal(joined, GuardPaths.Joined(word, shell));

    [Theory]
    [InlineData("echo \\'a @\"\n'; Set-Content .mcp.json y1\n\"@\"")]
    [InlineData("# it's\n$a = @\"\nhe said \"hi\n\"@\nSet-Content .mcp.json x")]
    [InlineData("<# don't #>\necho x > .mcp.json")]
    public void A_masked_reading_is_added_to_the_text_as_written_never_put_in_its_place(string command)
    {
        // R16d: a mask (comments, here-string bodies) that misreads a command can reveal a statement,
        // never hide one, because the text as written is always read too.
        foreach (var powershell in new[] { false, true })
        {
            var texts = Terroir.Core.Shell.ShellWrites.TextsOf(command, powershell);
            Assert.Contains(command, texts);
        }

        var readings = Terroir.Core.Shell.ShellWrites.ReadingsOf(command, heredocs: false);
        Assert.Contains(readings, r => r.Escape == '\\' && r.Text == command);
        Assert.Contains(readings, r => r.Escape == '`' && r.Text == command);
    }

    [Fact]
    public void A_folder_whose_long_name_has_the_short_shape_is_not_unsure()
    {
        // GetLongPathNameW confirms the name is its own long name (off Windows, an existing name is literal).
        Folder("backup~1");
        var resolution = GuardPaths.Walk(Path.Combine(_fixture.Local, "backup~1", "notes.txt"));

        Assert.Empty(resolution.Unsure);
    }

    [Fact]
    public void A_short_name_that_cannot_be_read_makes_a_link_target_guard_or_above() =>
        Assert.True(GuardPaths.IsGuardOrAbove(Path.Combine(_fixture.Local, "bad<name", "CLAUDE~1")));

    [Fact]
    public void A_network_target_is_guard_or_above_and_never_read()
    {
        Assert.True(GuardPaths.IsGuardOrAbove(@"\\host\share"));
        Assert.True(GuardPaths.IsGuardOrAbove("x", null, _ => @"\\host\share\x", null, null));
    }

    [Fact]
    public void A_link_cycle_as_a_link_target_is_guard_or_above()
    {
        DirLink("c1", Local("c2"));
        DirLink("c2", Local("c1"));
        Assert.True(GuardPaths.IsGuardOrAbove(Local("c1")));
    }

    [Fact]
    public void A_path_of_many_components_is_resolved_unchanged()
    {
        var deep = Folder(string.Join('/', Enumerable.Repeat("d", 60)));
        var path = Path.Combine([deep, .. Enumerable.Repeat("missing", 2000)]);
        Assert.Equal(path, GuardPaths.Resolve(path));
    }

    [Theory]
    [InlineData("~/.claude")]
    [InlineData("~/.claude/settings.json")]
    [InlineData(@"C:\Users\someone\.claude")]
    [InlineData(@"C:\Users\someone\.claude\hooks")]
    [InlineData("$HOME/.git")]
    [InlineData("~")]
    [InlineData("$HOME")]
    [InlineData("${HOME}")]
    [InlineData("%USERPROFILE%")]
    [InlineData("$env:USERPROFILE")]
    [InlineData(@"C:\Users\someone")]
    [InlineData("/home/someone")]
    [InlineData("/Users/someone")]
    [InlineData("/c/Users/someone")]
    [InlineData(@"C:\Users")]
    [InlineData("/home")]
    [InlineData(@"C:\")]
    [InlineData("C:")]
    [InlineData("/")]
    [InlineData("$x")]
    [InlineData("$HOME/$x")]
    [InlineData("%APPDATA%")]
    [InlineData(@"D:\work\example\.agentic")]
    [InlineData(@"D:\work\example\.mcp.json")]
    public void A_guard_path_a_folder_above_one_or_a_variable_is_guard_or_above(string path) =>
        Assert.True(GuardPaths.IsGuardOrAbove(path), path);

    [Theory]
    [InlineData("~/Documents")]
    [InlineData("$HOME/Documents")]
    [InlineData(@"C:\Users\someone\Documents")]
    [InlineData("/usr/lib/libfoo.so")]
    [InlineData(@"D:\work\example\src")]
    [InlineData("notes.txt")]
    public void A_plain_folder_is_not_guard_or_above(string path) =>
        Assert.False(GuardPaths.IsGuardOrAbove(path), path);

    [Fact]
    public void A_readable_folder_holding_a_guard_entry_is_above_one()
    {
        Folder("project/.agentic");
        Folder("profile/.claude");
        Folder("repo/.git");
        File.WriteAllText(Local("servers.json"), "{}");
        Folder("mcp");
        File.WriteAllText(Local("mcp/.mcp.json"), "{}");
        Folder("plain/src");

        Assert.True(GuardPaths.IsGuardOrAbove(Local("project")));
        Assert.True(GuardPaths.IsGuardOrAbove(Local("profile")));
        Assert.True(GuardPaths.IsGuardOrAbove(Local("repo")));
        Assert.True(GuardPaths.IsGuardOrAbove(Local("mcp")));
        Assert.False(GuardPaths.IsGuardOrAbove(Local("plain")));
        Assert.False(GuardPaths.IsGuardOrAbove(Local("plain/src")));
    }

    [Fact]
    public void A_link_to_a_folder_above_a_guard_path_is_guard_or_above()
    {
        Folder("profile/.claude");
        var x = DirLink("x", Local("profile"));

        Assert.True(GuardPaths.IsGuardOrAbove(x));
    }

    // Through the rule, on a Project folder: the payload carries host paths, read through the resolver.
    private Decision Judge(string tool, Dictionary<string, string> input)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "links",
            ["tool_name"] = tool,
            ["cwd"] = _fixture.HostRoot,
            ["tool_input"] = input,
        }, RwJson.Default.DictionaryStringObject);
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), _fixture.Paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
        return new SelfProtectionRule().Evaluate(context).Decision;
    }

    private Decision Write(string relative) => Judge("Write", new() { ["file_path"] = _fixture.Host(relative), ["content"] = "x" });

    private Decision Bash(string command) => Judge("Bash", new() { ["command"] = command });

    [Fact]
    public void A_write_through_a_junction_onto_a_guard_folder_is_asked()
    {
        var real = Folder("real/.claude");
        DirLink("x", real);
        Folder("plain");
        DirLink("y", Local("plain"));

        Assert.Equal(Decision.Ask, Write("x/settings.json"));
        Assert.Equal(Decision.Ask, Write("x/hooks/new.sh"));
        Assert.Equal(Decision.Ask, Judge("Edit", new() { ["file_path"] = _fixture.Host("x/settings.local.json"), ["old_string"] = "a", ["new_string"] = "b" }));
        Assert.Equal(Decision.None, Write("y/notes.txt"));
        Assert.Equal(Decision.None, Write("plain/notes.txt"));
    }

    [Fact]
    public void A_write_through_a_junction_onto_the_data_root_is_refused()
    {
        var data = Folder("apdlc/data");
        DirLink("x", data);
        DirLink("y", Folder(".local/share/terroir/data"));

        Assert.Equal(Decision.Deny, Write("x/audit.jsonl"));
        Assert.Equal(Decision.Deny, Write("y/audit.jsonl"));
    }

    [Fact]
    public void A_shell_write_through_a_junction_onto_a_guard_folder_is_asked()
    {
        var real = Folder("real/.claude");
        DirLink("x", real);
        Folder("plain");
        DirLink("y", Local("plain"));

        Assert.Equal(Decision.Ask, Bash("echo '{}' > x/settings.json"));
        Assert.Equal(Decision.Ask, Bash("cp notes.txt x/hooks/a.sh"));
        Assert.Equal(Decision.Ask, Bash("rm -rf x"));
        Assert.Equal(Decision.Ask, Bash("cd x && echo a > settings.json"));
        Assert.Equal(Decision.None, Bash("echo a > y/notes.txt"));
        Assert.Equal(Decision.None, Bash("cp notes.txt y/a.txt"));
    }

    [Fact]
    public void A_write_through_a_link_cycle_onto_a_guard_file_name_is_asked()
    {
        DirLink("c1", Local("c2"));
        DirLink("c2", Local("c1"));

        Assert.Equal(Decision.Ask, Write("c1/settings.json"));
        Assert.Equal(Decision.Ask, Bash("echo a > c1/hooks/x.sh"));
        // Read as .agentic, where every file is asked, any file under it could be a guard file: no
        // write through a cycle succeeds anyway, so the question costs nothing.
        Assert.Equal(Decision.Ask, Write("c1/notes.txt"));
        Assert.Equal(Decision.None, Write("notes.txt"));
    }

    [Fact]
    public void A_link_onto_a_readable_folder_above_a_guard_path_is_asked()
    {
        Folder("profile/.claude");
        Folder("docs");
        DirLink("p", Local("profile"));

        Assert.Equal(Decision.Ask, Bash("ln -s profile x"));
        Assert.Equal(Decision.Ask, Bash("ln -s p x"));
        Assert.Equal(Decision.Ask, Bash($"cmd /c mklink /J x {_fixture.Host("profile")}"));
        Assert.Equal(Decision.Ask, Judge("PowerShell", new() { ["command"] = $"New-Item -ItemType Junction -Path x -Target {_fixture.Host("p")}" }));
        Assert.Equal(Decision.None, Bash("ln -s docs x"));
        Assert.Equal(Decision.None, Judge("PowerShell", new() { ["command"] = $"New-Item -ItemType Junction -Path x -Target {_fixture.Host("docs")}" }));
    }

    [Fact]
    public void A_link_onto_the_project_root_is_asked()
    {
        Folder(".agentic");
        Folder("sub");

        Assert.Equal(Decision.Ask, Bash($"ln -s {_fixture.HostRoot.Replace('\\', '/')} sub/x"));
        Assert.Equal(Decision.Ask, Bash("cd sub && ln -s .. x"));
    }

    [Fact]
    public void A_short_name_where_the_walk_stops_past_its_step_limit_is_unsure()
    {
        // The walk reads 256 components: a short name at the one it stops at was never expanded.
        var root = Path.GetPathRoot(_fixture.Local)!;
        var depth = 256 - _fixture.Local[root.Length..].Split('\\', '/').Count(p => p is not ("" or "."));
        var deep = Path.Combine([_fixture.Local, .. Enumerable.Repeat("a", depth)]);
        Directory.CreateDirectory(deep);
        var resolution = GuardPaths.Walk(Path.Combine(deep, "CLAUDE~1", "settings.json"));

        Assert.Equal(256, resolution.Parts.ToList().IndexOf("CLAUDE~1"));
        Assert.Contains(256, resolution.Unsure);
    }

    [Fact]
    public void A_short_name_after_a_link_cycle_is_unsure()
    {
        // The hop limit stops the walk on a link: the short name after it was never expanded.
        DirLink("c1", Local("c2"));
        DirLink("c2", Local("c1"));
        var resolution = GuardPaths.Walk(Path.Combine(Local("c1"), "CLAUDE~1", "settings.json"));

        Assert.Contains(resolution.Parts.ToList().IndexOf("CLAUDE~1"), resolution.Unsure);
    }

    // A resolver that places nothing: the working folder and every path are unreadable to the service.
    private sealed class NoPaths : IPathResolver
    {
        public string? Resolve(string hostPath, string? baseHostDirectory) => null;
    }

    // A resolver that counts what it is asked to place.
    private sealed class CountingPaths(IPathResolver inner) : IPathResolver
    {
        public int Calls { get; private set; }

        public string? Resolve(string hostPath, string? baseHostDirectory)
        {
            Calls++;
            return inner.Resolve(hostPath, baseHostDirectory);
        }
    }

    private static HookContext Context(string tool, Dictionary<string, string> input, string cwd, IPathResolver paths)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "links",
            ["tool_name"] = tool,
            ["cwd"] = cwd,
            ["tool_input"] = input,
        }, RwJson.Default.DictionaryStringObject);
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions());
    }

    [Fact]
    public void An_edit_through_a_short_name_under_a_working_folder_the_service_cannot_read_is_asked()
    {
        var edit = new Dictionary<string, string> { ["file_path"] = @"CLAUDE~1\settings.json", ["old_string"] = "a", ["new_string"] = "b" };
        var plain = new Dictionary<string, string> { ["file_path"] = @"docs\notes.md", ["old_string"] = "a", ["new_string"] = "b" };

        Assert.Equal(Decision.Ask, new SelfProtectionRule().Evaluate(Context("Edit", edit, @"C:\Users\someone\example", new NoPaths())).Decision);
        Assert.Equal(Decision.None, new SelfProtectionRule().Evaluate(Context("Edit", plain, @"C:\Users\someone\example", new NoPaths())).Decision);
    }

    [Fact]
    public void The_files_a_repository_includes_are_read_once_per_call()
    {
        _fixture.Write(".git/config", "[include]\n\tpath = ../inc.cfg\n");
        var paths = new CountingPaths(_fixture.Paths);
        var context = Context("Write", new() { ["file_path"] = _fixture.Host("x.txt"), ["content"] = "x" }, _fixture.HostRoot, paths);

        var first = GitRunConfig.IncludedFor(context, _fixture.HostRoot);
        var calls = paths.Calls;
        var second = GitRunConfig.IncludedFor(context, _fixture.HostRoot);

        Assert.Single(first);
        Assert.Equal(first, second);
        Assert.Equal(calls, paths.Calls);
    }

    [Fact]
    public void Include_sections_are_read_whatever_their_case()
    {
        // git reads section names without regard to case: [IncludeIf ...] and [INCLUDE] include too.
        var config = _fixture.Write(".git/config", "[IncludeIf \"gitdir:~/work/\"]\n\tpath = ../a.cfg\n[INCLUDE]\n\tpath = ../b.cfg\n");

        var found = GitRunConfig.IncludedFiles(_fixture.Host(".git/config"), p => _fixture.Paths.Resolve(p, null));

        Assert.Equal(2, found.Count);
        Assert.NotNull(config);
    }
}

/// <summary>A fact that creates symbolic links: skipped where the runner may not (Windows without Developer Mode or elevation).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        var dir = Directory.CreateTempSubdirectory("terroir-symlink-probe-").FullName;
        try
        {
            File.CreateSymbolicLink(Path.Combine(dir, "probe"), Path.Combine(dir, "target"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Skip = "creating a symbolic link needs a privilege this runner lacks (Windows: Developer Mode or elevation); junctions cover links here";
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>A Windows fact on a volume that keeps 8.3 short names: skipped elsewhere.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ShortNameFactAttribute : FactAttribute
{
    public ShortNameFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "8.3 short names exist on Windows volumes only";
            return;
        }

        var dir = Directory.CreateTempSubdirectory("terroir-shortname-probe-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "longfoldername"));
            if (!Directory.Exists(Path.Combine(dir, "LONGFO~1")))
            {
                Skip = "the temp volume does not create 8.3 short names (fsutil 8dot3name), so none can be expanded here";
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>A fact about NTFS stream suffixes (<c>::$DATA</c>): Windows only, elsewhere a colon is part of a name.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NtfsFactAttribute : FactAttribute
{
    public NtfsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "NTFS stream suffixes exist on Windows only";
        }
    }
}
