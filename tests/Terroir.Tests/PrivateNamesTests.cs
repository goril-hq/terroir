using Terroir.Core.Privacy;

namespace Terroir.Tests;

// Synthetic names only: this repository never holds a real client name (UR-06).
public class PrivateNamesTests
{
    [Fact]
    public void Reads_the_list_with_comments_and_drops_duplicates()
    {
        const string json = """
            // project configuration
            {
              "project": { "id": "example" },
              "private_names": ["Contoso", "Fabrikam Ltd", "Northwind", "contoso"],   // never in the system repo
            }
            """;

        Assert.Equal(["Contoso", "Fabrikam Ltd", "Northwind"], PrivateNames.ParseProjectJson(json));
    }

    [Fact]
    public void No_key_means_no_names()
    {
        Assert.Empty(PrivateNames.ParseProjectJson("{ \"project\": { \"id\": \"example\" } }"));
    }

    [Fact]
    public void A_list_of_something_else_is_refused()
    {
        var error = Assert.Throws<FormatException>(() => PrivateNames.ParseProjectJson("{ \"private_names\": [1] }"));
        Assert.Contains("private_names", error.Message);
    }

    [Fact]
    public void Scanner_finds_names_case_insensitively_and_skips_build_and_binary_files()
    {
        using var dir = new TempDir();
        dir.Write("docs/a.md", "line one\nsee contoso here\n");
        dir.Write("docs/b.md", "nothing\n");
        dir.Write("src/bin/Debug/c.txt", "Contoso in a build folder\n");
        File.WriteAllBytes(Path.Combine(dir.Path, "image.bin"), [0x43, 0x6F, 0x00, 0x6E, 0x74, 0x6F, 0x73, 0x6F]);
        dir.Write(".env", "TERROIR_PROJECTS_HOST=D:\\contoso\n");   // local-only, git-ignored

        var findings = PrivateNameScanner.Scan(dir.Path, ["Contoso"]);

        var finding = Assert.Single(findings);
        Assert.Equal("docs/a.md", finding.RelativePath);
        Assert.Equal(2, finding.Line);
    }

    [Fact]
    public void Scanner_skips_the_git_pointer_file_of_a_linked_worktree()
    {
        // A worktree's .git file holds the main clone's path, which may hold a private name; a
        // nested folder's .git file (a submodule) is skipped the same way. A .gitignore is scanned.
        using var dir = new TempDir();
        dir.Write(".git", "gitdir: D:/contoso/example/.git/worktrees/w\n");
        dir.Write("sub/.git", "gitdir: ../.git/modules/contoso\n");
        dir.Write(".gitignore", "contoso/\n");

        var finding = Assert.Single(PrivateNameScanner.Scan(dir.Path, ["Contoso"]));
        Assert.Equal(".gitignore", finding.RelativePath);
    }

    [Fact]
    public void Scanner_with_no_names_finds_nothing()
    {
        using var dir = new TempDir();
        dir.Write("a.md", "Contoso\n");

        Assert.Empty(PrivateNameScanner.Scan(dir.Path, []));
    }
}
