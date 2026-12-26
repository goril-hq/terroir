using System.Text.Json;

namespace Terroir.Tests;

/// <summary>
/// Every vector file in tests/vectors is well formed (format apdlc-vectors/1), and none was lost or
/// truncated. The rules themselves are tested against these vectors from I1 on.
/// </summary>
public class VectorFileTests
{
    // Built from its code: the character is test data here, never written literally (UR-07).
    private const char EmDash = (char)0x2014;

    // Counts at extraction (2026-11-28). A change here must be deliberate: regenerated or added vectors.
    private static readonly Dictionary<string, int> ExpectedCounts = new()
    {
        ["core/app-tools.json"] = 383,
        ["core/approval-marker.json"] = 9,
        ["core/autonomy-levels.json"] = 53,
        ["core/deploy.json"] = 353,
        ["core/repository-scope.json"] = 37,
        ["core/restricted.json"] = 106,
        ["core/restricted-extensions.json"] = 50,
        ["core/commit-forbidden.json"] = 9,
        ["core/commit-message.json"] = 25,
        ["core/destructive-local.json"] = 30,
        ["core/egress.json"] = 29,
        ["core/em-dash-documents.json"] = 36,
        ["core/em-dash-text.json"] = 39,
        ["core/egress-local-socket.json"] = 17,
        ["core/forbidden-r8.json"] = 11,
        ["core/gate-false-blocks.json"] = 107,
        ["core/guard-parity.json"] = 102,
        ["core/guard-files.json"] = 430,
        ["core/guard-links.json"] = 195,
        ["core/git-config.json"] = 330,
        ["core/indirect-programs.json"] = 432,
        ["core/hardening.json"] = 38,
        ["core/here-strings.json"] = 172,
        ["core/network-paths.json"] = 38,
        ["core/posix-shell.json"] = 83,
        ["core/project-scope.json"] = 25,
        ["core/r8-calls.json"] = 62,
        ["core/remote-writes.json"] = 68,
        ["core/replay-regressions.json"] = 43,
        ["core/secret-leak.json"] = 31,
        ["core/secret-write.json"] = 10,
        ["core/self-protection.json"] = 74,
        ["core/self-protection-service.json"] = 283,
        ["core/shell-writes.json"] = 51,
        ["core/spliced-programs.json"] = 22,
        ["core/tools.json"] = 111,
        ["core/unreadable-scripts.json"] = 95,
        ["core/written-text.json"] = 15,
        ["packs/azure-devops/cli.json"] = 18,
        ["packs/azure-devops/guard-parity.json"] = 19,
        ["packs/azure-devops/mcp.json"] = 31,
        ["packs/azure-devops/remote-writes.json"] = 287,
        ["packs/azure-devops/repository-scope.json"] = 24,
        ["packs/github/pr-flow.json"] = 12,
        ["packs/github/remote-writes.json"] = 173,
        ["packs/gitlab/remote-writes.json"] = 150,
        ["packs/tfvc/remote-writes.json"] = 26,
        ["packs/tfvc/server.json"] = 12,
    };

    private static string VectorsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output"), "tests", "vectors");
    }

    private static IReadOnlyList<string> FileList()
    {
        var root = VectorsRoot();
        return Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var relative in FileList())
        {
            data.Add(relative);
        }

        return data;
    }

    [Fact]
    public void Every_expected_file_is_present_and_no_other()
    {
        Assert.Equal(ExpectedCounts.Keys.Order(StringComparer.Ordinal), FileList());
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void File_is_well_formed(string relative)
    {
        var path = Path.Combine(VectorsRoot(), relative);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        Assert.Equal("apdlc-vectors/1", root.GetProperty("schema").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("rule").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("source").GetString()));

        var layer = root.GetProperty("layer").GetString();
        var expectedLayer = relative.StartsWith("packs/", StringComparison.Ordinal)
            ? "pack:" + relative.Split('/')[1]
            : "core";
        Assert.Equal(expectedLayer, layer);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var vectors = root.GetProperty("vectors").EnumerateArray().ToArray();
        foreach (var vector in vectors)
        {
            var id = vector.GetProperty("id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.True(ids.Add(id!), $"duplicate id {id} in {relative}");
            Assert.False(string.IsNullOrWhiteSpace(vector.GetProperty("name").GetString()), $"{id} has no name");
            Assert.False(string.IsNullOrWhiteSpace(vector.GetProperty("kind").GetString()), $"{id} has no kind");
            Assert.Equal(JsonValueKind.Object, vector.GetProperty("input").ValueKind);
            Assert.True(vector.TryGetProperty("expect", out var expect) && expect.ValueKind != JsonValueKind.Null, $"{id} has no expect");
        }

        Assert.Equal(ExpectedCounts[relative], vectors.Length);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void File_holds_no_literal_em_dash(string relative)
    {
        var text = File.ReadAllText(Path.Combine(VectorsRoot(), relative));

        Assert.DoesNotContain(EmDash, text);
    }
}
