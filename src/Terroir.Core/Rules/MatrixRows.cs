using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// The rows of the autonomy matrix the guard reads (spec 3.0 §6.2), each with its default for a new
/// Project and the levels it allows, and the calls each row covers. A level the row does not allow
/// gives its default. NOTIFY passes nothing yet: nobody can be notified before the approval channel
/// exists (I2), so it is held as APPROVAL.
/// </summary>
public static class MatrixRows
{
    private const string F = AutonomyPolicy.Forbidden, A = AutonomyPolicy.Approval, N = AutonomyPolicy.Notify, Au = AutonomyPolicy.Autonomous;

    /// <summary>
    /// The configured level of a row the guard reads (R7 by part: <c>push</c> or <c>local</c>). A row
    /// the Project's <c>restricted_actions</c> hold (R11, <see cref="RestrictedActions"/>) is at
    /// APPROVAL at most: the list only makes a level stricter, never looser (D2).
    /// </summary>
    public static string Level(HookContext context, string row, string? part = null)
    {
        var level = (row, part) switch
        {
            ("R2", _) or ("R3", _) => AutonomyPolicy.Level(context, row, A, null, [A, N, Au]),
            ("R7", "local") => AutonomyPolicy.Level(context, row, Au, "local", [A, Au]),
            ("R7", _) => AutonomyPolicy.Level(context, row, A, "push", [A, N, Au]),
            ("R8", _) or ("R9", _) or ("R10", _) => AutonomyPolicy.Level(context, row, F, null, [F, A, Au]),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "a row the guard does not read"),
        };

        var held = RestrictedActions.For(context).Holds(row, row == "R7" ? part ?? "push" : null);
        return held ? AutonomyPolicy.Stricter(level, A) : level;
    }

    // One stage of a command: the program at the start of a stage (after optional environment
    // assignments), then words that are quoted strings with no substitution or bare words with no
    // shell operator, joined as the shell joins them (/comment:"x" is one word), up to the end of the
    // stage. A stage holding a substitution or a redirection does not match, so it stays judged.
    private const string Words = @"(?:\s+(?:""[^""$`\r\n]*""|'[^'\r\n]*'|[^\s;&|$`<>()""'])+)*";

    private static string Stage(string program) =>
        @"(?i)(?<=(?:^|[;&|(\r\n])\s*)(?:\w+=[^\s;&|$`""']*\s+)*(?:" + program + ")" + Words + @"(?=\s*(?:[;&|\r\n)]|$))";

    // What R7 at AUTONOMOUS does not cover: a force, a deletion, a mirror, every branch or tag.
    private const string NotPlainPush =
        @"(?i)\s(-f|--force(-with-lease|-if-includes)?(=\S*)?|--mirror|--delete|-d|--prune|--all|--tags|--follow-tags)(?=\s|$)|\s['""]?[+:]\S";

    private static readonly (string Row, string? Part, string Pattern, Func<string, bool>? Covers)[] ShellRows =
    [
        ("R7", "push", Stage(@"git(?:\.exe)?\s+push\b"), m => !Ps.Match(m, NotPlainPush)),
        ("R7", "push", Stage(@"gh(?:\.exe)?\s+pr\s+create\b|glab(?:\.exe)?\s+mr\s+create\b|az(?:\.cmd)?\s+repos\s+pr\s+create\b"), null),
        ("R2", null, Stage(@"gh(?:\.exe)?\s+issue\s+create\b|glab(?:\.exe)?\s+issue\s+create\b|az(?:\.cmd)?\s+boards\s+work-item\s+create\b"), null),
        ("R3", null, Stage(@"gh(?:\.exe)?\s+issue\s+(?:edit|close|reopen)\b|glab(?:\.exe)?\s+issue\s+(?:update|close|reopen)\b|az(?:\.cmd)?\s+boards\s+work-item\s+update\b"), null),
        ("R8", null, Stage(@"gh(?:\.exe)?\s+pr\s+merge\b|glab(?:\.exe)?\s+mr\s+(?:merge|accept)\b|tf(?:\.exe)?\s+(?:vc\s+)?checkin\b"), null),
        ("R8", null, Stage(@"az(?:\.cmd)?\s+repos\s+pr\s+update\b"), m => Ps.Match(m, @"--status\s+['""]?completed\b")),
    ];

    // MCP tools by "tool:action" (the Azure DevOps server; action-based tools carry the action).
    private static readonly (string Row, string? Part, string Pattern)[] McpRows =
    [
        ("R2", null, @"(?i)^wit_create_work_item:|^wit_work_items?:create$"),
        ("R3", null, @"(?i)^wit_update_work_items?:|^wit_work_items?:update$"),
        ("R7", "push", @"(?i)^repo_create_pull_request:|^repo_pull_requests?:create$"),
    ];

    /// <summary>
    /// The command with every stage a row at AUTONOMOUS covers replaced by <c>true</c>; the command
    /// itself when no row is AUTONOMOUS or there is no Project. R7 and R8 act on repositories: they
    /// pass only when every repository the command writes to is authorized (B01).
    /// </summary>
    public static string WithoutAutonomous(HookContext context, string command, string shell, Func<string, bool> isWrite)
    {
        if (context.Project is null)
        {
            return command;
        }

        bool? inside = null;
        var result = command;
        foreach (var (row, part, pattern, covers) in ShellRows)
        {
            if (!Ps.Match(result, pattern) || Level(context, row, part) != Au)
            {
                continue;
            }

            if (row is "R7" or "R8" && !(inside ??= RepositoryScope.AllInside(context, command, shell, isWrite)))
            {
                continue;
            }

            result = Ps.Rx(pattern, true).Replace(result, m => covers is null || covers(m.Value) ? "true" : m.Value);
        }

        return result;
    }

    /// <summary>True when an MCP write is one a row at AUTONOMOUS covers.</summary>
    public static bool McpAutonomous(HookContext context, string toolName, Func<string, string> input)
    {
        if (context.Project is null || McpTool.Split(toolName) is not var (_, tool))
        {
            return false;
        }

        var key = tool + ":" + input("action");
        foreach (var (row, part, pattern) in McpRows)
        {
            if (Regex.IsMatch(key, pattern))
            {
                return Level(context, row, part) == Au &&
                    (row != "R7" || RepositoryScope.McpInside(context, input("repositoryId") is { Length: > 0 } id ? id : input("repository")));
            }
        }

        return false;
    }
}
