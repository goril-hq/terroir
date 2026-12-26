using System.Text;
using System.Text.Json;

namespace Terroir.Tests;

/// <summary>
/// The Project templates say what the code reads (SPEC-03): every key of the four templates is read,
/// or its line carries <c>// reserved: I&lt;n&gt;</c>, the roadmap increment that will read it.
/// </summary>
public sealed class TemplateKeysTests
{
    private static readonly string[] Templates = ["project.json", "client.json", "autonomy-policy.json", "economic-policy.json"];

    // The key paths the code reads (ProjectConfig, AutonomyPolicy, RestrictedActions, doctor's client
    // check). Granularity: a key path is the chain of object keys from the root, joined by dots, at
    // every depth (an array's object elements add their keys to the array's path: repositories.name).
    // A key under a read or reserved key is covered by it (everything under matrix and rules is read
    // when matrix and rules are; everything under a reserved section waits with it), and a key that
    // holds a read key (project, client) is a container, not a value.
    private static readonly string[] Read =
    [
        "project.id", "project.root", "packs", "private_names", "mcp_servers", "app_tools", "repositories", "rules", "matrix",
        "restricted_actions", "client.id",
    ];

    [Fact]
    public void Every_template_key_is_read_or_marked()
    {
        var missing = new List<string>();
        foreach (var name in Templates)
        {
            var text = File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), "templates", ".agentic", name));
            var lines = text.Split('\n');
            var keys = Keys(text);
            var reserved = keys.Where(k => Reserved(lines[k.Line])).Select(k => k.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var (path, line) in keys)
            {
                var covered = Read.Any(r => path == r || path.StartsWith(r + ".", StringComparison.Ordinal))
                    || Read.Any(r => r.StartsWith(path + ".", StringComparison.Ordinal))
                    || reserved.Contains(path) || Ancestors(path).Any(reserved.Contains);
                if (!covered)
                {
                    missing.Add($"{name}: {path} (line {line + 1})");
                }
            }
        }

        Assert.True(missing.Count == 0, "keys neither read nor marked // reserved: I<n>:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void A_reserved_mark_names_an_increment_of_the_roadmap()
    {
        foreach (var name in Templates)
        {
            var text = File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), "templates", ".agentic", name));
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"reserved: I(\d+)"))
            {
                Assert.InRange(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 2, 9);
            }
        }
    }

    private static bool Reserved(string line) => System.Text.RegularExpressions.Regex.IsMatch(line, @"// reserved: I\d+\b");

    private static IEnumerable<string> Ancestors(string path)
    {
        for (var i = path.LastIndexOf('.'); i > 0; i = path.LastIndexOf('.', i - 1))
        {
            yield return path[..i];
        }
    }

    // Every object key with its path and its 0-based line, comments skipped.
    private static List<(string Path, int Line)> Keys(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var keys = new List<(string, int)>();
        var stack = new Stack<string>();
        string? pending = null;
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    var path = stack.Count > 0 && stack.Peek().Length > 0 ? stack.Peek() + "." + reader.GetString() : reader.GetString()!;
                    keys.Add((path, bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n')));
                    pending = path;
                    break;
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    // An array keeps its key's path for its elements; an element object keeps it too.
                    stack.Push(pending ?? (stack.Count > 0 ? stack.Peek() : ""));
                    pending = null;
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    stack.Pop();
                    break;
                default:
                    pending = null;
                    break;
            }
        }

        return keys;
    }
}
