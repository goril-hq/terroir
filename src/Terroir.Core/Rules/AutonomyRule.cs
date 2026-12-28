using System.Text;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// The rows of the autonomy matrix that are not remote writes (core.autonomy, spec 3.0 §6.2, AT-10):
/// a deploy (R9, R10; the environment cannot be told from a command, so the stricter row holds), a
/// restricted action (R11: irreversible data deletion, a destructive data change, a security policy
/// change), and, when the Project sets R7 local to APPROVAL, a commit or a new branch. FORBIDDEN is
/// denied with no route; APPROVAL is denied, or asked when the command carries the approval marker;
/// AUTONOMOUS passes. R11 is APPROVAL only.
/// </summary>
public sealed class AutonomyRule : IRule
{
    // A program, by path or not, then options (one value each, at most), then the verb.
    private const string Opts = @"(?:\s+-{1,2}[\w.:-]+(?:=\S+|\s+(?!-)[^\s;&|""']+)?)*\s+";

    // Where a program's name can start: at the start of a word, or after the path it is called by.
    private const string ByPath = @"(?i)(?<![\w.\\/-])(?:[^\s""';&|]*[\\/])?";

    // The same place read from the name back: a name after a path separator, or that no word runs into.
    // Every path starts somewhere ByPath accepts, so a text matches both ways or neither; only where the
    // match starts differs. ByPath tries a path at every position of the text (50 ms on 1 MB, quadratic
    // in a word such as "a,a,a,"), this looks for the name.
    private const string AtName = @"(?i)(?<![\w.-])";

    // The dry-run test runs only where the program matched: placed before it, it rescanned the stage
    // at every position of a long command.
    private static string Cmd(string program, string verbs) =>
        ByPath + "(?:" + program + @")(?:\.exe|\.cmd)?(?![^;&|\r\n]*(?:--dry-run(?!=none)|\s-WhatIf\b))" +
        Opts + "(?:" + verbs + @")(?=[\s;&|)""']|$)";

    // One linear pass over the text before the patterns of a list: most commands name none of these
    // programs, and a 1 MB command must be judged within the hook's time (GuardPerformanceTests).
    private const string DeployGate =
        @"(?i)\b(?:terraform|tofu|terragrunt|pulumi|kubectl|oc|helm|az|func|Publish-AzWebApp|New-Az\w*Deployment|Switch-AzWebAppSlot|msdeploy|aws|sam|eb|cdk|serverless|sls|gcloud|firebase|netlify|fly|flyctl|vercel|wrangler|cf|docker)\b";

    // The literal each gate needs, searched first (the gates' own words, by their common stems).
    private static readonly System.Buffers.SearchValues<string> DeployWords = Ps.Words(
        "terraform", "tofu", "terragrunt", "pulumi", "kubectl", "oc", "helm", "az", "func", "Publish-AzWebApp", "New-Az",
        "Switch-AzWebAppSlot", "msdeploy", "aws", "sam", "eb", "cdk", "serverless", "sls", "gcloud", "firebase", "netlify", "fly",
        "vercel", "wrangler", "cf", "docker");

    private static readonly System.Buffers.SearchValues<string> RestrictedWords = Ps.Words(
        "sqlcmd", "osql", "psql", "mysql", "mariadb", "sqlite3", "duckdb", "Invoke-Sqlcmd", "dotnet", "az", "aws", "gcloud",
        "Remove-Az", "New-AzRole", "Set-AzKeyVaultAccessPolicy");

    private const string RestrictedGate =
        @"(?i)\b(?:sqlcmd|osql|psql|mysql|mariadb|sqlite3|duckdb|Invoke-Sqlcmd|dotnet|az|aws|gcloud|Remove-Az\w+|New-AzRole\w+|Set-AzKeyVaultAccessPolicy)\b";

    private static readonly (string What, string Pattern)[] Deploys =
    [
        ("terraform apply or destroy", Cmd("terraform|tofu|terragrunt", "apply|destroy")),
        ("pulumi up or destroy", Cmd("pulumi", "up|update|destroy")),
        ("a kubectl write to a cluster", Cmd("kubectl|oc",
            @"apply|create|replace|delete|patch|edit|scale|autoscale|annotate|label|drain|cordon|uncordon|taint|expose|run|rollout\s+(?:restart|undo|resume|pause)|set\s+\w+")),
        ("a helm release change", Cmd("helm", "install|upgrade|uninstall|delete|rollback")),
        ("an Azure deploy", Cmd("az",
            @"(?:webapp|functionapp)\s+(?:deploy|up|deployment\s+source\s+config-zip|deployment\s+slot\s+swap)|deployment\s+(?:group|sub|mg|tenant)\s+create|containerapp\s+(?:up|update|create)|staticwebapp\s+deploy")),
        ("an Azure Functions publish", Cmd("func", @"azure\s+functionapp\s+publish")),
        ("an Azure deploy", @"(?i)(?<![\w-])(?:Publish-AzWebApp|New-AzResourceGroupDeployment|New-AzDeployment|New-AzSubscriptionDeployment|New-AzManagementGroupDeployment|Switch-AzWebAppSlot)\b(?![^;|\r\n]*\s-WhatIf\b)"),
        ("a Web Deploy sync", @"(?i)(?<![\w.-])msdeploy(?:\.exe)?\b[^;&|\r\n]*-verb:sync"),
        ("an AWS deploy", Cmd("aws",
            @"cloudformation\s+(?:deploy|create-stack|update-stack|delete-stack|execute-change-set)|ecs\s+update-service|lambda\s+(?:update-function-code|update-function-configuration|publish-version)|elasticbeanstalk\s+update-environment|deploy\s+create-deployment")),
        ("a serverless deploy", Cmd("sam|eb", "deploy")),
        ("a CDK deploy", Cmd("cdk", "deploy|destroy")),
        ("a serverless deploy", Cmd("serverless|sls", "deploy|remove")),
        ("a Google Cloud deploy", Cmd("gcloud",
            @"(?:app|run|functions)\s+deploy|run\s+services\s+(?:update|replace|delete)|deployment-manager\s+deployments\s+(?:create|update|delete)")),
        ("a hosting deploy", Cmd("firebase|netlify|fly|flyctl|vercel", "deploy")),
        ("a hosting deploy", @"(?i)(?<![\w.\\/-])vercel(?:\.cmd)?\b[^;&|\r\n]*\s--prod\b"),
        ("a Workers deploy", Cmd("wrangler", "deploy|publish")),
        ("a Cloud Foundry push", Cmd("cf", "push")),
        ("a Docker swarm deploy", Cmd("docker", @"stack\s+deploy|service\s+(?:update|create|rm)")),
    ];

    private const string SqlProgram = ByPath + @"(?:sqlcmd|osql|psql|mysql|mariadb|sqlite3|duckdb|Invoke-Sqlcmd)(?:\.exe)?\b";

    private const string SqlStatement =
        @"\b(?:DROP\s+(?:TABLE|DATABASE|SCHEMA|VIEW|INDEX|USER|ROLE|LOGIN)\b|TRUNCATE\s+(?:TABLE\s+)?[\w.\[\]""`]+|DELETE\s+FROM\s+[\w.\[\]`]+\s*(?:;|[""']|$)|ALTER\s+TABLE\s+\S+\s+DROP\b|GRANT\s|REVOKE\s)";

    private static readonly (string What, string Pattern)[] Restricted =
    [
        ("a SQL statement that deletes data or changes permissions", SqlProgram + @"[^&|\r\n]*?" + SqlStatement),
        ("dotnet ef database drop", Cmd("dotnet", @"ef\s+database\s+drop")),
        ("an Azure resource deleted or purged", Cmd("az", @"(?!(?:boards|repos|pipelines|artifacts|devops)\b)[\w-]+(?:\s+[\w-]+){0,3}?\s+(?:delete|purge)")),
        ("an AWS resource deleted", Cmd("aws", @"s3\s+(?:rb|rm)|[\w-]+\s+(?:delete-[\w-]+|terminate-instances|purge-queue)")),
        ("a Google Cloud resource deleted", Cmd("gcloud", @"(?:[\w-]+\s+){1,4}?delete")),
        ("an Azure resource removed", @"(?i)(?<![\w-])Remove-Az(?!Context\b|Account\b)\w+\b"),
        ("an Azure security policy change", Cmd("az",
            @"role\s+(?:assignment|definition)\s+(?:create|update)|keyvault\s+(?:set-policy|delete-policy)|network\s+nsg\s+rule\s+(?:create|update)|ad\s+(?:app|sp)\s+credential\s+reset|policy\s+(?:assignment|definition)\s+(?:create|update)")),
        ("an AWS IAM change", Cmd("aws", @"iam\s+(?:create|put|attach|detach|delete|update|add|remove)-[\w-]+")),
        ("a Google Cloud IAM change", Cmd("gcloud", @"(?:[\w-]+\s+){1,4}?(?:add-iam-policy-binding|remove-iam-policy-binding|set-iam-policy)")),
        ("an Azure security policy change", @"(?i)(?<![\w-])(?:New-AzRoleAssignment|Remove-AzRoleAssignment|Set-AzKeyVaultAccessPolicy|New-AzRoleDefinition)\b"),
    ];

    // The text the deploy and restricted rows are matched on: line continuations joined, comments
    // removed, and the quotes that only glue a word together dropped, so a comment, a quote pair or a
    // continuation cannot hide a verb ("terraform 'apply'", "terra\<nl>form apply") or smuggle a
    // dry-run flag in ("... # --dry-run"). A quoted text with a blank or an operator in it is an
    // argument, not a word: it keeps its quotes, so Find still tells a commit message or an echo from
    // a command. One linear pass, no pattern built from the command. Fail closed: if it cannot run,
    // the rows judge the text as it was.
    internal static string Normalised(string text, string shell)
    {
        try
        {
            return NormalisedCore(text, shell == "powershell");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return text;
        }
    }

    private const string PsPlainEscapes = "0abefnrtuv";

    private static string NormalisedCore(string text, bool ps)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var s = text;
        if (ps)
        {
            if (s.Contains('`'))
            {
                s = s.Replace("`\r\n", "", StringComparison.Ordinal).Replace("`\n", "", StringComparison.Ordinal);
            }
        }
        else
        {
            s = ShellParser.JoinContinuations(s);
        }

        var esc = ps ? '`' : '\\';
        var n = s.Length;
        var sb = new StringBuilder(n);
        var i = 0;
        var tick = false; // Bash: inside backticks
        var noBlockEnd = false; // PowerShell: no #> is left in the text
        while (i < n)
        {
            var c = s[i];

            // Text the shell does not read as code is copied as it is: a parameter expansion, an ANSI-C
            // string, a PowerShell here-string.
            if (!ps && c == '$' && i + 1 < n && s[i + 1] == '{')
            {
                var close = s.IndexOf('}', i + 2);
                var stop = close < 0 ? n : close + 1;
                sb.Append(s, i, stop - i);
                i = stop;
                continue;
            }

            if (!ps && c == '$' && i + 1 < n && s[i + 1] == '\'')
            {
                var j = i + 2;
                while (j < n && s[j] != '\'')
                {
                    j += s[j] == '\\' ? 2 : 1;
                }

                var stop = Math.Min(n, j + 1);
                sb.Append(s, i, stop - i);
                i = stop;
                continue;
            }

            if (ps && c == '@' && i + 1 < n && s[i + 1] is '\'' or '"' && HereStringEnd(s, i) is var hereEnd and >= 0)
            {
                sb.Append(s, i, hereEnd - i);
                i = hereEnd;
                continue;
            }

            if (!ps && c == '`')
            {
                tick = !tick;
            }

            var wordStart = i == 0 || char.IsWhiteSpace(s[i - 1]) || s[i - 1] is ';' or '&' or '|' or '(';
            if (c == '#' && wordStart && !tick)
            {
                var eol = s.IndexOf('\n', i);
                i = eol < 0 ? n : eol; // the newline stays: it parts commands
                continue;
            }

            if (ps && !noBlockEnd && c == '<' && i + 1 < n && s[i + 1] == '#')
            {
                var end = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    noBlockEnd = true; // none later either: look once, not at every <#
                }
                else
                {
                    sb.Append(' ');
                    i = end + 2;
                    continue;
                }
            }

            if (c is '\'' or '"')
            {
                var close = ClosingQuote(s, i, esc);
                if (close < 0)
                {
                    sb.Append(s, i, n - i); // unterminated: left as it is
                    break;
                }

                var inner = s.AsSpan(i + 1, close - i - 1);
                var before = i > 0 ? s[i - 1] : ' ';
                var after = close + 1 < n ? s[close + 1] : ' ';
                var glued = !IsBreak(before) || !IsBreak(after);
                var other = inner.IndexOfAny(ps ? "'\"" : "'\"`") >= 0; // a quote inside: dropping the pair would leave a lone one
                var word = inner.IndexOfAny(" \t\r\n;&|<>") < 0;
                // The quoted value of a text option, with a blank in it (--title="fix: kubectl apply"),
                // is an argument, as a quoted text standing alone is: it keeps its quotes (final review
                // fix wave, N2). Any other option's value still joins: script --command="...",
                // env --split-string="..." and their kin run it. A NAME="..." assignment joins too.
                if (!word && before == '=' && TextOptionBefore(s, i - 1))
                {
                    glued = false;
                }

                if (other || !(word || glued))
                {
                    sb.Append(s, i, close - i + 1);
                }
                else if (ps && c == '"')
                {
                    AppendPsWord(sb, inner);
                }
                else
                {
                    sb.Append(inner);
                }

                i = close + 1;
                continue;
            }

            if (c == esc && i + 1 < n)
            {
                var next = s[i + 1];
                if (ps && char.IsAsciiLetter(next) && PsPlainEscapes.IndexOf(next) < 0)
                {
                    i++; // `t is a tab, `x is just x
                    continue;
                }

                sb.Append(c).Append(next);
                i += 2;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static bool IsBreak(char c) => char.IsWhiteSpace(c) || c is ';' or '&' or '|' or '<' or '>' or '(' or ')';

    // The options whose value is text for people (a title, a body, a message), never a command run.
    private static readonly HashSet<string> TextOptions = new(
        ["--title", "--body", "--message", "--description", "--subject", "--notes", "--comment", "--summary", "-t", "-b", "-m"], StringComparer.OrdinalIgnoreCase);

    // Whether the word that ends at `eq` (the = before a quote) is a text option (TextOptions), read
    // back to the previous break. Linear in the word's length.
    private static bool TextOptionBefore(string s, int eq)
    {
        var start = eq;
        while (start > 0 && !IsBreak(s[start - 1]) && eq - start < 16)
        {
            start--;
        }

        return (start == 0 || IsBreak(s[start - 1])) && TextOptions.Contains(s[start..eq]);
    }

    // The end of a PowerShell here-string opened at `at` (@' or @" then a line end), through its closing
    // '@ or "@ at a line start; the end of the text when unclosed. -1 when no here-string opens there.
    private static int HereStringEnd(string s, int at)
    {
        var j = at + 2;
        while (j < s.Length && s[j] is ' ' or '\t')
        {
            j++;
        }

        if (j >= s.Length || s[j] is not ('\n' or '\r'))
        {
            return -1;
        }

        var close = s.IndexOf("\n" + s[at + 1] + "@", j, StringComparison.Ordinal);
        return close < 0 ? s.Length : close + 3;
    }

    // The quote closing the one at `open`, or -1. Double quotes honour the shell's escape; single quotes
    // do not (a doubled '' in PowerShell reads as two adjacent pairs, which join the same way).
    private static int ClosingQuote(string s, int open, char esc)
    {
        var q = s[open];
        for (var j = open + 1; j < s.Length; j++)
        {
            if (q == '"' && s[j] == esc && j + 1 < s.Length)
            {
                j++;
            }
            else if (s[j] == q)
            {
                return j;
            }
        }

        return -1;
    }

    private static void AppendPsWord(StringBuilder sb, ReadOnlySpan<char> inner)
    {
        for (var k = 0; k < inner.Length; k++)
        {
            if (inner[k] == '`' && k + 1 < inner.Length)
            {
                var next = inner[k + 1];
                if (!(char.IsAsciiLetter(next) && PsPlainEscapes.IndexOf(next) < 0))
                {
                    sb.Append('`').Append(next);
                }

                k++;
                continue;
            }

            sb.Append(inner[k]);
        }
    }

    public string Id => "core.autonomy";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        // A here-string written to a file is data, not code (task 5c).
        var command = PsIndirection.CommandAsCode(context);
        if (command == "")
        {
            return RuleVerdict.None(Id);
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        // Read both ways, the raw text and the normalised one: the rule is never weaker than the raw reading
        // (a normalising slip cannot hide what the raw text shows), and the normalised one sees what a
        // comment, quotes or a continuation hid.
        var raw = RemoteWriteAnalyzer.RuleTextFor(context, command, shell);
        var norm = Normalised(raw, shell);
        var marked = Ps.Match(command, RemoteWritesRule.LegacyMarker);
        var verdicts = new List<RuleVerdict>();

        // The command as its own indirections resolve it, and what of it cannot be read (task 4c).
        var (others, unread, sqlOnly) = Indirections(context, command, shell);
        var unreadAdvice = unread is null ? "" : " Why it cannot be read: " + unread;

        // A statement a database client reads that the guard cannot read is a restricted action that
        // cannot be read (row R11, which has a route), never a deploy (final review fix wave, 3d): the
        // deploy rows still read the rest of the command.
        var deploy = Judge(raw, norm, shell, DeployWords, DeployGate, DeploysStrict, false) ??
            Through(others, sqlOnly ? null : unread, shell, DeployWords, DeployGate, DeploysStrict, false);
        var deployAdvice = FlagAdvice(raw, norm, shell, DeploysStrict);
        if (deploy is null && unread is not null && !sqlOnly)
        {
            deploy = "a call the guard cannot read, which may be a deploy";
            deployAdvice = unreadAdvice;
        }

        if (deploy is not null)
        {
            var level = AutonomyPolicy.Stricter(MatrixRows.Level(context, "R9"), MatrixRows.Level(context, "R10"));
            if (level == AutonomyPolicy.Forbidden)
            {
                verdicts.Add(new RuleVerdict(Id, Decision.Deny,
                    $"{deploy}: deploying is FORBIDDEN for this Project (rows R9 and R10 of its autonomy policy; prod and non-prod cannot be told apart " +
                    "from a command, so the stricter row holds). There is no route for it here, the approval marker included. The user deploys, or changes the policy." +
                    deployAdvice));
            }
            else if (level != AutonomyPolicy.Autonomous)
            {
                verdicts.Add(Gated(deploy, "R9 and R10", marked, deployAdvice));
            }
        }

        if ((Judge(raw, norm, shell, RestrictedWords, RestrictedGate, RestrictedStrict, true) ??
             Through(others, unread, shell, RestrictedWords, RestrictedGate, RestrictedStrict, true)) is { } restricted)
        {
            verdicts.Add(Gated(restricted, "R11, restricted actions", marked, FlagAdvice(raw, norm, shell, RestrictedStrict)));
        }
        else if (unread is not null)
        {
            verdicts.Add(Gated("a call the guard cannot read, which may be a restricted action", "R11, restricted actions", marked, unreadAdvice));
        }

        // The raw command: the rule text leaves local git stages such as commit out.
        if (MatrixRows.Level(context, "R7", "local") == AutonomyPolicy.Approval && LocalWrite(command, shell) is { } local)
        {
            verdicts.Add(Gated(local, "R7, local branches and commits", marked));
        }

        return verdicts.FirstOrDefault(v => v.Decision == Decision.Deny) ?? verdicts.FirstOrDefault() ?? RuleVerdict.None(Id);
    }

    // The words that can make a bash command run a program the text does not name as written: a
    // variable, a substitution, an alias, xargs, eval, trap. A command with none is read as written.
    private static readonly System.Buffers.SearchValues<string> PosixIndirectionWords = Ps.Words("$", "`", "alias", "xargs", "eval", "trap");

    // The readings of a command through its own indirections (task 4c), each judged by the rows like
    // the command itself, and the reason a call in it cannot be read, or null. Bash: the calls as they
    // will run, through the variables and aliases the command sets (RemoteWriteAnalyzer.PosixRuns).
    // PowerShell: the command as its aliases, call operators and variables resolve it, the call site
    // (PsIndirection.CallSiteReading) and the processes it starts (PsIndirection.StartedCalls). A
    // call of a row program with a word the guard cannot read where a row's verb may stand cannot be
    // read (UnreadCall). An analysis that fails cannot be read (fail closed).
    // SqlOnly: every call that cannot be read is a database client's statement (UnreadCall's
    // SqlUnreadable, SqlStdin), so only the restricted row applies to what cannot be read.
    private static (List<(string Text, bool CallSite)> Readings, string? Unread, bool SqlOnly) Indirections(HookContext context, string command, string shell)
    {
        var (readings, unread, sqlOnly) = IndirectionsCore(context, command, shell);
        try
        {
            var (statements, sqlUnread) = SqlStdin(command, shell != "powershell");
            if (statements.Count > 0)
            {
                readings.Add((string.Join("\n", statements), false));
            }

            return (readings, unread ?? sqlUnread, unread is null ? sqlUnread is not null : sqlOnly);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return (readings, unread ?? RemoteWriteAnalyzer.FailedReason(e), false);
        }
    }

    private static (List<(string Text, bool CallSite)> Readings, string? Unread, bool SqlOnly) IndirectionsCore(HookContext context, string command, string shell)
    {
        var readings = new List<(string, bool)>();
        try
        {

            if (shell != "powershell")
            {
                if (!Ps.HoldsAny(command, PosixIndirectionWords))
                {
                    return (readings, null, false);
                }

                var analyser = new RemoteWriteAnalyzer(p => context.Paths.Resolve(p, context.Payload.Cwd));
                var (_, resolved, unreadable) = analyser.PosixRuns(command);
                var calls = resolved.Concat(analyser.ProgramCalls).ToList();
                if (calls.Count > 0)
                {
                    readings.Add((string.Join("\n", calls), false));
                }

                var callUnread = analyser.ProgramCallWords.Select(c => UnreadCall(c, BashUnread, BashSingle, BashMayVanish)).Where(r => r is not null);
                var first = unreadable ?? analyser.ProgramUnread ?? callUnread.FirstOrDefault();
                return (readings, first, unreadable is null && analyser.ProgramUnread is null && first is not null && callUnread.All(SqlUnreadable));
            }

            var rewritten = PsIndirection.Rewrite(command, out var indirect);
            var single = PsSingleIn(command);

            // No read exemption here (round 1, C4): a git read's words prove nothing of an unknown program.
            var unread = indirect ?? PsIndirection.UnreadProgramWord(command);
            // Whether every unread reason so far is a database client's statement (none yet: true).
            var sqlOnly = unread is null;
            if (rewritten != command)
            {
                readings.Add((rewritten, false));
            }

            var reading = PsIndirection.CallSiteReading(command, PsIndirection.AutonomyProgramList, PsIndirection.AutonomyPrograms, out var tooMany, rewritten);
            sqlOnly &= tooMany is null;
            unread ??= tooMany;
            if (reading is not null)
            {
                readings.Add((reading, true));
                foreach (var line in reading.Split(";\n"))
                {
                    if (unread is not null && !sqlOnly)
                    {
                        break;
                    }

                    if (UnreadCall(PsWords(line), PsUnread, single, PsMayVanish) is { } why)
                    {
                        unread ??= why;
                        sqlOnly &= SqlUnreadable(why);
                    }
                }
            }

            // As written and as its indirections resolve it ($s = 'Start-Process'; & $s ...).
            var (started, startUnread) = PsIndirection.StartedCalls(command);
            if (rewritten != command)
            {
                var (more, moreUnread) = PsIndirection.StartedCalls(rewritten);
                started.AddRange(more);
                startUnread ??= moreUnread;
            }
            sqlOnly &= startUnread is null;
            unread ??= startUnread;
            if (started.Count > 0)
            {
                readings.Add((string.Join(";\n", started.Select(c => string.Join(" ", c))), false));
                foreach (var call in started)
                {
                    if (UnreadCall(call, PsUnread, single, PsMayVanish) is { } why)
                    {
                        unread ??= why;
                        sqlOnly &= SqlUnreadable(why);
                    }
                }
            }

            return (readings, unread, unread is not null && sqlOnly);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return (readings, RemoteWriteAnalyzer.FailedReason(e), false);
        }
    }

    private static readonly System.Buffers.SearchValues<string> SqlClientWords =
        Ps.Words("psql", "mysql", "mariadb", "sqlcmd", "osql", "sqlite3", "duckdb", "Invoke-Sqlcmd");

    private static readonly string[] SqlClients = ["psql", "mysql", "mariadb", "sqlcmd", "osql", "sqlite3", "duckdb", "invoke-sqlcmd"];

    // Words before a program that only run it, and the options of theirs that take a value.
    private static readonly Dictionary<string, string[]> StdinWrappers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["env"] = ["-u", "--unset", "-C", "--chdir", "-S", "--split-string"],
        ["sudo"] = ["-u", "-g", "-C", "-D", "-h", "-p", "-r", "-t", "-U", "--user", "--group"],
        ["doas"] = ["-u", "-C"],
        ["nice"] = ["-n", "--adjustment"],
        ["ionice"] = ["-c", "-n", "-p", "--class", "--classdata"],
        ["time"] = ["-f", "-o", "--format", "--output"],
        ["timeout"] = ["-s", "-k", "--signal", "--kill-after"],
        ["command"] = [], ["exec"] = ["-a"], ["nohup"] = [], ["stdbuf"] = [], ["builtin"] = [], ["setsid"] = [], ["unbuffer"] = [],
    };

    // The options of docker exec (and podman, nerdctl) that take a value, before its container.
    private static readonly string[] ExecValueOptions = ["-u", "--user", "-e", "--env", "-w", "--workdir", "--env-file", "--detach-keys"];

    private const string BashRawWord = @"(?:'[^']*'|""(?:[^""\\]|\\[\s\S])*""|\\[\s\S]|[^\s'""\\])+";
    private const string PsRawWord = @"@'[\s\S]*?\n'@|@""[\s\S]*?\n""@|(?:'(?:[^']|'')*'|""(?:[^""`]|`[\s\S])*""|[^\s'""])+";

    // A pipe producer that reads a file (cat, Get-Content): a body this rule does not read, as with -f.
    private const string FromFile = "\0file";

    // The statements a database client reads from its standard input (round 2 ruling, R2; round 3,
    // C3): a pipe from echo, printf or a literal string, a here-string, a heredoc. The client is found
    // as the other row programs are: through a variable or an alias the command sets, wrappers and
    // their options, docker exec and kubectl exec. A literal text is a statement for the rows to read;
    // a text the guard cannot read (an expansion, an escape, a printf conversion, another program's
    // output, a process substitution) makes the call unreadable. A file (< file, cat file |) is a body
    // this rule does not read, as with -f.
    private static (List<string> Statements, string? Unread) SqlStdin(string command, bool bash)
    {
        var statements = new List<string>();
        if (!Ps.HoldsAny(command, SqlClientWords))
        {
            return (statements, null);
        }

        var pipelines = ShellParser.Split(command, bash, [], false);
        var (vars, aliases) = bash ? PosixNames(ShellParser.AllStages(pipelines)) : ([], []);
        var pending = new Stack<ShellPipeline>(pipelines);
        var searchFrom = 0;
        while (pending.Count > 0)
        {
            var pipeline = pending.Pop();
            foreach (var child in pipeline.Children)
            {
                pending.Push(child);
            }

            for (var i = 0; i < pipeline.Stages.Count; i++)
            {
                var words = Ps.RxMatches(pipeline.Stages[i], bash ? BashRawWord : PsRawWord).Select(m => m.Value).ToList();
                if (ClientAt(words, bash, vars, aliases) is not { } program)
                {
                    continue;
                }

                // A client the guard cannot name is read as psql: the rows key on the statement.
                var client = Ps.In(program, SqlClients) ? program : "psql";
                string Statement(string text) => client + " -c " + (text.Contains('\n') || text.Contains('\r') ? text.Replace('\r', ' ').Replace('\n', ' ') : text);
                string Unread(string what) => $"{program} reading {what} on its standard input, which the guard cannot read: it cannot be read before it runs. Write the statement out with -c (or its client's option).";

                for (var k = 0; k < words.Count; k++)
                {
                    var w = words[k];
                    if (bash && w.StartsWith("<<<", StringComparison.Ordinal))
                    {
                        var text = w.Length > 3 ? w[3..] : k + 1 < words.Count ? words[++k] : "";
                        if (Literal(text, bash) is not { } literal || text.StartsWith("$'", StringComparison.Ordinal))
                        {
                            return (statements, Unread("a here-string"));
                        }

                        statements.Add(Statement(literal));
                    }
                    else if (bash && w.StartsWith("<<", StringComparison.Ordinal))
                    {
                        var opener = w.Length > 2 ? w[2..] : k + 1 < words.Count ? words[++k] : "";
                        if (HeredocBody(command, opener, ref searchFrom) is not { } body)
                        {
                            return (statements, Unread("a heredoc"));
                        }

                        statements.Add(Statement(body));
                    }
                    else if (w.StartsWith('<') && !w.StartsWith("<&", StringComparison.Ordinal))
                    {
                        // < file: a body this rule does not read; < <(...) is another program's output.
                        var target = w.Length > 1 ? w[1..] : k + 1 < words.Count ? words[++k] : "";
                        if (target.StartsWith('(') || target.StartsWith("<(", StringComparison.Ordinal) || Literal(target, bash) is null)
                        {
                            return (statements, Unread("a process's output"));
                        }
                    }
                }

                if (i == 0)
                {
                    continue;
                }

                // The stage before it in the pipe.
                var producer = Ps.RxMatches(pipeline.Stages[i - 1], bash ? BashRawWord : PsRawWord).Select(m => m.Value).ToList();
                var produced = ProducedText(producer, bash);
                if (produced is null)
                {
                    return (statements, Unread("another command's output"));
                }

                if (produced != FromFile)
                {
                    statements.Add(Statement(produced));
                }
            }
        }

        return (statements, null);
    }

    // The literal values and the aliases a bash command sets (alias q=psql; p=psql), in any stage. A
    // name also set to something the guard cannot read has no value.
    private static (Dictionary<string, string?> Vars, Dictionary<string, string> Aliases) PosixNames(IEnumerable<string> stages)
    {
        var vars = new Dictionary<string, string?>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            var words = Ps.RxMatches(stage, BashRawWord).Select(m => m.Value).ToList();
            if (words.Count > 0 && Literal(words[0], true) == "alias")
            {
                foreach (var w in words.Skip(1))
                {
                    if (Literal(w, true) is { } def && def.IndexOf('=') is var eq and > 0)
                    {
                        aliases[def[..eq]] = def[(eq + 1)..];
                    }
                }

                continue;
            }

            foreach (var w in words)
            {
                var m = Ps.CMatch(w, @"^[A-Za-z_]\w*=") ? w.IndexOf('=') : -1;
                if (m < 0)
                {
                    break;
                }

                var name = w[..m];
                vars[name] = vars.TryGetValue(name, out var was) && was != Literal(w[(m + 1)..], true) ? null : Literal(w[(m + 1)..], true);
            }
        }

        return (vars, aliases);
    }

    // The database client a stage runs, through what the command sets (a variable, an alias),
    // wrappers and their options, docker exec and kubectl exec; null when it runs none. A program word
    // the guard cannot resolve counts as a client (fail closed).
    private static string? ClientAt(List<string> words, bool bash, Dictionary<string, string?> vars, Dictionary<string, string> aliases)
    {
        var at = 0;
        for (var hops = 0; hops < 16; hops++)
        {
            while (at < words.Count && Ps.CMatch(words[at], @"^[A-Za-z_]\w*="))
            {
                at++;
            }

            if (at >= words.Count)
            {
                return null;
            }

            var word = words[at];
            var literal = Literal(word, bash);
            if (literal is null && bash && Ps.CMatch(word, @"^""?\$\{?([A-Za-z_]\w*)\}?""?$"))
            {
                var name = Ps.CMatches(word, @"([A-Za-z_]\w*)").Value;
                literal = vars.GetValueOrDefault(name);
            }

            if (literal is null)
            {
                return "a program the guard cannot read";
            }

            if (bash && aliases.TryGetValue(literal, out var alias))
            {
                words = [.. Ps.RxMatches(alias, BashRawWord).Select(m => m.Value), .. words.Skip(at + 1)];
                at = 0;
                aliases = new Dictionary<string, string>(aliases.Where(a => a.Key != literal), StringComparer.Ordinal);
                continue;
            }

            var leaf = ProgramLeaf(literal);
            if (Ps.In(leaf, SqlClients))
            {
                return leaf;
            }

            if (StdinWrappers.TryGetValue(leaf, out var takes))
            {
                at++;
                while (at < words.Count && words[at].StartsWith('-'))
                {
                    at += takes.Contains(words[at], StringComparer.Ordinal) ? 2 : 1;
                }

                if (leaf is "timeout" && at < words.Count)
                {
                    at++; // the duration
                }

                continue;
            }

            if (leaf is "docker" or "podman" or "nerdctl" && at + 1 < words.Count && Literal(words[at + 1], bash) == "exec")
            {
                at += 2;
                while (at < words.Count && words[at].StartsWith('-'))
                {
                    at += ExecValueOptions.Contains(words[at], StringComparer.Ordinal) ? 2 : 1;
                }

                at++; // the container
                continue;
            }

            if (leaf is "kubectl" or "oc" && words.Skip(at + 1).Any(w => Literal(w, bash) == "exec"))
            {
                var dashes = words.FindIndex(at + 1, w => w == "--");
                if (dashes < 0)
                {
                    return "a program the guard cannot read";
                }

                at = dashes + 1;
                continue;
            }

            return null;
        }

        return "a program the guard cannot read";
    }

    private static string ProgramLeaf(string word)
    {
        var leaf = word[(word.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
        return leaf.EndsWith(".exe", StringComparison.Ordinal) ? leaf[..^4] : leaf;
    }

    // The text a pipe's producing stage writes, when the guard reads it: echo with no escape option
    // and no backslash, printf with a format with no conversion and no backslash, Write-Output, a
    // PowerShell literal string or here-string; FromFile for cat or Get-Content of named files; null
    // otherwise (round 3, C3: an escape the guard does not process is unreadable).
    private static string? ProducedText(List<string> words, bool bash)
    {
        if (words.Count == 0)
        {
            return null;
        }

        if (!bash && words.Count == 1)
        {
            return Literal(words[0], bash);
        }

        var program = Literal(words[0], bash) is { } p ? ProgramLeaf(p) : "";
        if (program is "cat" or "get-content" or "gc" or "type")
        {
            var files = words.Skip(1).Where(w => !w.StartsWith('-')).ToList();
            return files.Count > 0 && files.All(w => Literal(w, bash) is { Length: > 0 } && !w.StartsWith("<(", StringComparison.Ordinal)) ? FromFile : null;
        }

        if (program is not ("echo" or "printf" or "write-output" or "write"))
        {
            return null;
        }

        var args = new List<string>();
        foreach (var w in words.Skip(1))
        {
            if (Literal(w, bash) is not { } literal || bash && w.StartsWith("$'", StringComparison.Ordinal))
            {
                return null;
            }

            args.Add(literal);
        }

        if (bash && args.Any(a => a.Contains('\\')))
        {
            return null;
        }

        if (program == "echo" && bash && args.TakeWhile(a => Ps.CMatch(a, "^-[neE]+$")).Any(a => a.Contains('e')))
        {
            return null;
        }

        if (program == "printf" && (args.Count == 0 || args[0].Contains('%')))
        {
            return null;
        }

        return string.Join(" ", program == "echo" && bash ? args.SkipWhile(a => Ps.CMatch(a, "^-[neE]+$")) : args);
    }


    // A word's text when it holds no expansion: quotes removed (bash: single quotes, or double quotes
    // and plain text with no $ or backtick; PowerShell: single quotes, here-strings, or double quotes
    // and plain text with no $ or backtick); null otherwise.
    private static string? Literal(string word, bool bash)
    {
        if (word.Length == 0)
        {
            return "";
        }

        if (!bash)
        {
            if (word.StartsWith("@'", StringComparison.Ordinal) && word.EndsWith("'@", StringComparison.Ordinal))
            {
                var nl = word.IndexOf('\n');
                return nl < 0 ? null : word[(nl + 1)..^2].TrimEnd('\r', '\n');
            }

            if (word.Length >= 2 && word[0] == '\'' && word[^1] == '\'')
            {
                return word[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }

            if (word.Contains('$') || word.Contains('`') || word.StartsWith('@') || word.StartsWith('('))
            {
                return null;
            }

            return word.Length >= 2 && word[0] == '"' && word[^1] == '"' ? word[1..^1] : word;
        }

        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (c == '\'')
            {
                var end = word.IndexOf('\'', i + 1);
                if (end < 0)
                {
                    return null;
                }

                sb.Append(word, i + 1, end - i - 1);
                i = end;
            }
            else if (c is '$' or '`')
            {
                return null;
            }
            else if (c == '"')
            {
                continue;
            }
            else if (c == '\\' && i + 1 < word.Length)
            {
                sb.Append(word[++i]);
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    // The body of the heredoc an opener (EOF, 'EOF', "EOF", -EOF) starts in the command, when the guard
    // reads it: a quoted delimiter, or a body with no $ or backtick. Null otherwise, or when not found.
    private static string? HeredocBody(string command, string opener, ref int searchFrom)
    {
        var dash = opener.StartsWith('-');
        var raw = dash ? opener[1..] : opener;
        var quoted = raw.Length >= 2 && raw[0] is '\'' or '"' && raw[^1] == raw[0];
        var delimiter = quoted ? raw[1..^1] : raw.Replace("\\", "", StringComparison.Ordinal);
        if (delimiter.Length == 0)
        {
            return null;
        }

        var start = command.IndexOf("<<" + opener, searchFrom, StringComparison.Ordinal);
        if (start < 0)
        {
            start = command.IndexOf(opener, searchFrom, StringComparison.Ordinal);
        }

        var nl = start < 0 ? -1 : command.IndexOf('\n', start);
        if (nl < 0)
        {
            return null;
        }

        var body = new System.Text.StringBuilder();
        var pos = nl + 1;
        while (pos <= command.Length)
        {
            var end = command.IndexOf('\n', pos);
            var line = command[pos..(end < 0 ? command.Length : end)].TrimEnd('\r');
            if ((dash ? line.TrimStart('\t') : line) == delimiter)
            {
                searchFrom = end < 0 ? command.Length : end;
                var text = body.ToString();
                return quoted || text.IndexOfAny(['$', '`']) < 0 ? text : null;
            }

            body.Append(line).Append('\n');
            if (end < 0)
            {
                break;
            }

            pos = end + 1;
        }

        return null;
    }

    // A word the guard cannot read: in bash, one still holding an expansion; in a PowerShell
    // reading, a variable, a splat or an expression as the call-site reading writes them.
    private static bool BashUnread(string w) => w.Contains('$') || w.Contains('`');

    private static bool PsUnread(string w) => w.Length > 0 && (w[0] is '$' or '@' or '(' || w.Contains("$(", StringComparison.Ordinal) ||
        w[0] == '"' && w.Contains('$'));

    // A word that stands for one word when the shell runs it (round 3, C1): in bash, anything but a
    // substitution or a variable the command sets to something the guard cannot read
    // (RemoteWriteAnalyzer.UnreadWord); in PowerShell, a literal or an environment variable.
    private static bool BashSingle(string w) => !w.Contains("$(", StringComparison.Ordinal);

    private static bool PsSingle(string w) => !PsUnread(w) || w.StartsWith("$env:", StringComparison.OrdinalIgnoreCase);

    // In a command that is one call and nothing else, a simple PowerShell variable is no more than an
    // environment value is in bash (final review fix wave, 3c): nothing in the command can set it
    // first, so it is unset (it then vanishes, see PsMayVanish) or comes from the session's profile.
    // Automatic variables the shell fills are not.
    private static Func<string, bool> PsSingleIn(string command)
    {
        var lone = Ps.Match(command.Trim(), LoneCall);
        return w => PsSingle(w) || lone && Ps.Match(w, SimpleVariable) && !Ps.Match(w, AutomaticVariable);
    }

    // One call: a literal program name, then words with no statement, pipeline, block, array,
    // subexpression, splat, escape, double quote or redirection in them.
    private const string LoneCall = @"^[A-Za-z][\w.-]*(?:[ \t]+(?:'[^'\r\n]*'|[^\s;|&(){}@`'"",<>]+))*$";

    private const string AutomaticVariable =
        @"(?i)^\$(?:args|input|error|matches|foreach|switch|psboundparameters|this|_|psitem|executioncontext|myinvocation|host|sender|event|eventargs|eventsubscriber)$";

    // A word that may stand for no word at all when the shell runs it: an unquoted bash expansion of
    // a variable (unset: nothing), a bare PowerShell variable ($null: nothing).
    private static bool BashMayVanish(string w) => w.Contains('$') && !(w.Length >= 2 && w[0] == '"' && w[^1] == '"');

    private static bool PsMayVanish(string w) => Ps.Match(w, SimpleVariable) || w.StartsWith("$env:", StringComparison.OrdinalIgnoreCase);

    // The words of one call of a PowerShell reading: single-quoted words unquoted (literals), others as written.
    private static List<string> PsWords(string line) =>
        [.. Ps.RxMatches(line, @"'(?:[^']|'')*'|""(?:[^""`]|`.)*""|[^\s'""]+").Select(m =>
            m.Value.Length >= 2 && m.Value[0] == '\'' ? m.Value[1..^1].Replace("''", "'", StringComparison.Ordinal) : m.Value)];

    // The options of a row program known to take the next word as their value (I1 ruling): a word
    // there is no verb when it stands for one word (a literal, a variable from the environment, a
    // quoted expansion). Any other option is taken as a switch (fail closed, round 3, C2). For az,
    // a short option takes a value but -h and -y.
    private static readonly Dictionary<string, string[]> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kubectl"] = ["-n", "--namespace", "--context", "--kubeconfig", "--cluster", "--user", "-s", "--server", "--token", "--as", "-l", "--selector", "-o", "--output", "-v", "--v", "-f", "--filename", "-c", "--container", "--request-timeout"],
        ["oc"] = ["-n", "--namespace", "--context", "--kubeconfig", "--cluster", "--user", "-s", "--server", "--token", "--as", "-l", "--selector", "-o", "--output", "-v", "--loglevel", "-f", "--filename", "-c", "--container"],
        ["helm"] = ["-n", "--namespace", "--kube-context", "--kubeconfig", "-o", "--output", "-f", "--values", "--version", "--repo"],
        ["docker"] = ["-H", "--host", "--context", "-c", "--config", "-l", "--log-level"],
        ["az"] = ["--resource-group", "--name", "--subscription", "--output", "--query", "--location", "--ids", "--tenant", "--username", "--password", "--file", "--container-name", "--account-name", "--source", "--template-file", "--parameters", "--image", "--plan", "--sku", "--tags"],
        ["aws"] = ["--profile", "--region", "--output", "--query", "--endpoint-url", "--color", "--ca-bundle", "--cli-read-timeout", "--cli-connect-timeout", "--cli-binary-format"],
        ["gcloud"] = ["--project", "--region", "--zone", "--format", "--account", "--configuration", "--verbosity", "--impersonate-service-account", "--billing-project", "--filter", "--limit", "--sort-by", "--page-size", "--flatten"],
        ["terraform"] = ["-var", "-var-file", "-chdir"],
        ["tofu"] = ["-var", "-var-file", "-chdir"],
        ["terragrunt"] = ["-var", "-var-file", "--terragrunt-working-dir"],
        ["pulumi"] = ["-s", "--stack", "-C", "--cwd"],
        ["dotnet"] = ["-p", "--project", "-c", "--configuration", "-f", "--framework", "--context", "-s", "--startup-project"],
        ["vercel"] = ["--token", "-t", "--scope", "-S", "--cwd", "-A", "--local-config"],
    };

    // The words a row action is made of, at each operand position (null: any word), per row program:
    // a call is a row action only while each literal operand is one of the words at its position, and
    // until all positions are read (the text then shows what it is). OptionRow: a row keys on an option
    // anywhere in the call (msdeploy -verb:sync, vercel --prod), so no operand fixes the action.
    private static readonly string[] KubectlRowVerbs =
        ["apply", "create", "replace", "delete", "patch", "edit", "scale", "autoscale", "annotate", "label", "drain", "cordon", "uncordon", "taint", "expose", "run", "rollout", "set"];

    private static readonly Dictionary<string, (string[]?[] Levels, bool OptionRow)> RowActions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["terraform"] = ([["apply", "destroy"]], false),
        ["tofu"] = ([["apply", "destroy"]], false),
        ["terragrunt"] = ([["apply", "destroy"]], false),
        ["pulumi"] = ([["up", "update", "destroy"]], false),
        ["kubectl"] = ([KubectlRowVerbs, null], false),
        ["oc"] = ([KubectlRowVerbs, null], false),
        ["helm"] = ([["install", "upgrade", "uninstall", "delete", "rollback"]], false),
        ["az"] = ([null, null, null, null, null], false),
        ["func"] = ([["azure"], ["functionapp"], ["publish"]], false),
        ["msdeploy"] = ([], true),
        ["aws"] = ([null, null], false),
        ["sam"] = ([["deploy"]], false),
        ["eb"] = ([["deploy"]], false),
        ["cdk"] = ([["deploy", "destroy"]], false),
        ["serverless"] = ([["deploy", "remove"]], false),
        ["sls"] = ([["deploy", "remove"]], false),
        ["gcloud"] = ([null, null, null, null, null], false),
        ["firebase"] = ([["deploy"]], false),
        ["netlify"] = ([["deploy"]], false),
        ["fly"] = ([["deploy"]], false),
        ["flyctl"] = ([["deploy"]], false),
        ["vercel"] = ([], true),
        ["wrangler"] = ([["deploy", "publish"]], false),
        ["cf"] = ([["push"]], false),
        ["docker"] = ([["stack", "service"], ["deploy", "update", "create", "rm"]], false),
        ["dotnet"] = ([["ef"], ["database"], ["drop"]], false),
    };

    // A literal read verb that ends an az, aws or gcloud command path: what follows are its arguments,
    // and no row action continues past it (round 3, false blocks).
    private static readonly string[] ReadLeaves =
        ["list", "show", "describe", "get", "get-credentials", "exists", "wait", "ssh", "access", "login", "config", "version", "ls"];

    private static readonly string[] ReadLeafPrograms = ["az", "aws", "gcloud"];


    // The options and positions of a database client that carry its statement (I1 ruling): the row
    // reads the statement, so only an unreadable statement makes the call unreadable; connection
    // arguments are no verb. Positional: the operands after the first (the database) are statements.
    private static readonly Dictionary<string, (string[] Options, bool Positional)> SqlStatements = new(StringComparer.OrdinalIgnoreCase)
    {
        ["psql"] = (["-c", "--command"], false),
        ["mysql"] = (["-e", "--execute"], false),
        ["mariadb"] = (["-e", "--execute"], false),
        ["sqlcmd"] = (["-Q", "-q"], false),
        ["osql"] = (["-Q", "-q"], false),
        ["sqlite3"] = (["-cmd"], true),
        ["duckdb"] = (["-c", "-cmd", "-s"], true),
        ["Invoke-Sqlcmd"] = (["-Query"], false),
    };

    // Why a call of a row program cannot be read, or null (round 2 ruling, replacing the try of each
    // verb): its program name is the first word. A database client: a statement word the guard cannot
    // read. Any other row program: a word the guard cannot read anywhere in the call, options
    // included, unless it is the value of an option known to take one and stands for one word
    // (`single`: not a substitution, not a variable the command sets to something it cannot read,
    // round 3, C1), or the literal operands before it already fix the action as one that is no row
    // action (RowActions, ReadLeaves: kubectl get $X, docker rm $CID, gcloud config set project $P
    // pass). One pass over the words.
    private const string SqlStatementUnread =
        " with a statement the guard cannot read (a variable, a command's output): it cannot be read before it runs. Write the statement out.";

    private static bool SqlUnreadable(string? reason) => reason is not null && reason.EndsWith(SqlStatementUnread, StringComparison.Ordinal);

    private static string? UnreadCall(IReadOnlyList<string> call, Func<string, bool> unread, Func<string, bool> single, Func<string, bool>? mayVanish = null)
    {
        if (call.Count < 2)
        {
            return null;
        }

        var name = call[0];
        var slash = name.LastIndexOfAny(['\\', '/']);
        name = name[(slash + 1)..];
        if (Ps.Match(name, @"(?i)\.(?:exe|cmd)$"))
        {
            name = name[..^4];
        }

        if (!PsIndirection.AutonomyPrograms.Contains(name))
        {
            return null;
        }

        if (SqlStatements.TryGetValue(name, out var sql))
        {
            var operand = 0;
            for (var i = 1; i < call.Count; i++)
            {
                var w = call[i];
                var eq = w.StartsWith('-') ? w.IndexOfAny(['=', ':']) : -1;
                var option = eq > 0 ? w[..eq] : w;
                if (w.StartsWith('-') && sql.Options?.Contains(option, StringComparer.OrdinalIgnoreCase) == true)
                {
                    var statement = eq > 0 ? w[(eq + 1)..] : i + 1 < call.Count ? call[++i] : "";
                    if (unread(statement))
                    {
                        return name + SqlStatementUnread;
                    }

                    continue;
                }

                if (!w.StartsWith('-') && operand++ > 0 && sql.Positional && unread(w))
                {
                    return name + SqlStatementUnread;
                }
            }

            return null;
        }

        if (!RowActions.TryGetValue(name, out var action))
        {
            return null;
        }

        var takesValue = ValueOptions.GetValueOrDefault(name) ?? [];
        var leaves = Ps.In(name, ReadLeafPrograms);
        // Built once, at the first value that may vanish (VanishedRows): one backward pass.
        bool[]? vanished = null;
        var operands = 0;
        var fixedNoRow = false;
        for (var i = 1; i < call.Count; i++)
        {
            if ((i & 1023) == 0)
            {
                Terroir.Core.Platform.Deadline.ThrowIfExpired();
            }

            var w = call[i];
            if (w.Length > 1 && w[0] == '-')
            {
                // az: an option after a group and a command (az boards query --wiql $w) ends the
                // command path, so no word after it is a verb (gate of 2026-12-18).
                if (name.Equals("az", StringComparison.OrdinalIgnoreCase) && operands >= 2 && !unread(w))
                {
                    fixedNoRow = true;
                }

                // An option: a name the guard cannot read may be any option or verb; a value it
                // cannot read after a literal name is no verb, but for a row keyed on an option.
                var eq = w.IndexOfAny(['=', ':']);
                var optionName = eq > 0 ? w[..eq] : w;
                if (unread(w) && !fixedNoRow && (action.OptionRow || unread(optionName) || !single(w)))
                {
                    return Unreadable(name);
                }

                var value = eq < 0 && (takesValue.Contains(w, StringComparer.Ordinal) ||
                    name.Equals("az", StringComparison.OrdinalIgnoreCase) && Ps.CMatch(w, "^-[a-zA-Z]$") && w is not ("-h" or "-y"));
                if (value && i + 1 < call.Count && (!unread(call[i + 1]) || single(call[i + 1])))
                {
                    // A value that may vanish (an unset variable) hands the option the next word, and
                    // the word after it may then be a row verb (kubectl -n $ns get apply -f x.yaml):
                    // that reading cannot be told apart before the call runs (final review fix wave).
                    if (mayVanish is not null && operands == 0 && !fixedNoRow && !action.OptionRow && unread(call[i + 1]) &&
                        mayVanish(call[i + 1]) && (vanished ??= VanishedRows(call, action.Levels, leaves, takesValue, unread))[i + 3])
                    {
                        return Unreadable(name);
                    }

                    i++; // its value
                }

                continue;
            }

            if (unread(w))
            {
                if (!fixedNoRow)
                {
                    return Unreadable(name);
                }

                continue;
            }

            // A literal operand: the action is fixed as no row action once one is not a row word at
            // its position or is a read leaf, or once all the positions are read.
            if (!action.OptionRow && !fixedNoRow)
            {
                var level = operands < action.Levels.Length ? action.Levels[operands] : null;
                fixedNoRow = operands >= action.Levels.Length || level is not null && !level.Contains(w, StringComparer.OrdinalIgnoreCase) ||
                    leaves && ReadLeaves.Contains(w, StringComparer.OrdinalIgnoreCase);
                operands++;
                fixedNoRow |= operands >= action.Levels.Length;
            }
        }

        return null;

        static string Unreadable(string name) =>
            $"{name} with a word the guard cannot read (a variable it does not set to a fixed value, a command's output, an expression) before the words that fix what it does: it could be a deploy or a restricted action, and it cannot be read before it runs. Write the verb out.";
    }

    // Whether, with an option taking the word after a vanished value as its own, the next operand can be a
    // row verb: a literal word of the first row position, or a word the guard cannot read. Only for a
    // program whose first position is a fixed list of verbs (kubectl, helm, terraform): for az, aws and
    // gcloud any word stands there, and the shifted words are judged as any of their calls is (a known
    // gap, docs/known-gaps.md). The bash words come unquoted, so a quoted "$ns" counts as one that may
    // vanish too (fail closed; the cost is a refusal of kubectl -n "$ns" get apply, no real command).
    //
    // The answer for every start at once (follow-up of the fix wave: one scan per value was quadratic):
    // rows[p] says whether the first operand read from word p on, past options and the values of the
    // options known to take one, can be a row verb. One backward pass, the deadline checked as it goes.
    // The option before word at takes call[at], so the reading starts at at + 1: rows[at + 1].
    private static bool[] VanishedRows(IReadOnlyList<string> call, string[]?[] levels, bool leaves, string[] takesValue, Func<string, bool> unread)
    {
        var rows = new bool[call.Count + 3];
        if (levels.Length == 0 || levels[0] is null)
        {
            return rows;
        }

        for (var p = call.Count - 1; p >= 0; p--)
        {
            if ((p & 1023) == 0)
            {
                Terroir.Core.Platform.Deadline.ThrowIfExpired();
            }

            var w = call[p];
            if (w.Length > 1 && w[0] == '-')
            {
                rows[p] = w.IndexOfAny(['=', ':']) < 0 && takesValue.Contains(w, StringComparer.Ordinal) ? rows[p + 2] : rows[p + 1];
                continue;
            }

            rows[p] = unread(w) ||
                levels[0]!.Contains(w, StringComparer.OrdinalIgnoreCase) && !(leaves && ReadLeaves.Contains(w, StringComparer.OrdinalIgnoreCase));
        }

        return rows;
    }

    // The first kind of call found in a reading of the command through its indirections; one read at
    // the call site says so.
    // Not read when a call already cannot be read: the row applies either way, and a reading made of
    // many words the guard cannot read is the costliest to match. A reading the patterns cannot
    // finish cannot be read (fail closed).
    private static string? Through(List<(string Text, bool CallSite)> readings, string? unread, string shell, System.Buffers.SearchValues<string> words,
        string gate, (string What, string Pattern, string Test)[] strict, bool sqlOnly)
    {
        if (unread is not null)
        {
            return null;
        }

        try
        {
            foreach (var (text, callSite) in readings)
            {
                if (Judge(text, Normalised(text, shell), shell, words, gate, strict, sqlOnly) is { } found)
                {
                    return callSite
                        ? found + ", read at the call site (a program the guard does not know or that the command may redefine is judged as each program these rows read would run the same arguments; call the program itself)"
                        : found + ", read through the aliases, variables or call operators the command sets";
                }
            }
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return RemoteWriteAnalyzer.FailedReason(e).TrimEnd('.');
        }

        return null;
    }

    private RuleVerdict Gated(string what, string row, bool marked, string advice = "") => marked
        ? new RuleVerdict(Id, Decision.Ask,
            $"{what}, with the approval marker (row {row} of this Project's autonomy policy). Approve it here only if you asked for exactly this." + advice)
        : new RuleVerdict(Id, Decision.Deny,
            $"{what}: row {row} of this Project's autonomy policy needs the user's approval. Say exactly what you want to run and what it would change, " +
            "and ask the user. Once they say yes, run the same command with the approval marker: the user then confirms it in Claude Code's own prompt. Or the user does it." +
            advice);

    // The row applies although the command holds a dry-run flag of a credited form: that flag was not
    // credited (ExemptionConfirmed), so say why and how to write it for the guard to read it. The cause
    // first (final review fix wave, D5: advice must not point the wrong way): a body that is not data
    // for the dry-run call, a flag only in a comment, a backtick substitution; else the word before it.
    private static string FlagAdvice(string raw, string norm, string shell, (string What, string Pattern, string Test)[] strict)
    {
        if (!MentionsExemption(raw) || !Ps.Match(raw, CreditableFlag))
        {
            return "";
        }

        var bash = shell != "powershell";
        if ((HasBody(raw, bash) || HasBody(norm, bash)) &&
            (CommandLine(raw, norm, shell, strict) is not { } line || !Ps.Match(line.Raw, CreditableFlag)))
        {
            return " A dry-run flag counts only on the command line, and a heredoc or here-string only as the manifest fed to the dry-run call " +
                "itself (closed, no dry-run word and no other call in it, nothing expanded): put the flag on the command line, or the manifest in a file passed with -f.";
        }

        if (!Ps.Match(norm, CreditableFlag))
        {
            return " A dry-run flag in a comment is no dry run: write it as a word of the call itself.";
        }

        if (bash && raw.Contains('`'))
        {
            return " A backtick substitution in the command makes the dry-run flag doubtful: write it as $(...), or run the dry run on its own.";
        }

        return shell == "powershell" && Ps.Match(raw, @"(?i)(?<!\S)-WhatIf(?::\$true)?(?![^\s;|)])")
            ? " The dry-run flag could not be read for certain: put -WhatIf right after the cmdlet name, e.g. `New-AzResourceGroupDeployment -WhatIf -ResourceGroupName ...`."
            : " The dry-run flag could not be read for certain: put it right after the subcommand, e.g. `kubectl apply --dry-run=client -f ...`.";
    }

    // A dry-run flag in a form that would be credited, as its own word.
    private const string CreditableFlag = @"(?i)(?<!\S)(?:--dry-run(?:=(?:client|server|true))?|-WhatIf(?::\$true)?)(?![^\s;|&)])";

    // The patterns without their dry-run exemption (the lookahead each carries): what a call is when no
    // flag is believed.
    private const string DryRunLookahead = @"(?![^;&|\r\n]*(?:--dry-run(?!=none)|\s-WhatIf\b))";
    private const string WhatIfLookahead = @"(?![^;|\r\n]*\s-WhatIf\b)";

    // Pattern says where a call starts; Test says only whether the text holds one, and is the one to ask first.
    private static (string What, string Pattern, string Test)[] Strict((string What, string Pattern)[] kinds) =>
        [.. kinds.Select(k =>
        {
            var strict = k.Pattern.Replace(DryRunLookahead, "", StringComparison.Ordinal).Replace(WhatIfLookahead, "", StringComparison.Ordinal);
            return (k.What, strict, strict.StartsWith(ByPath, StringComparison.Ordinal) ? AtName + strict[ByPath.Length..] : strict);
        })];

    internal static readonly (string What, string Pattern, string Test)[] DeploysStrict = Strict(Deploys);
    internal static readonly (string What, string Pattern, string Test)[] RestrictedStrict = Strict(Restricted);

    private const string ExemptionFlag = @"(?i)--dry-run(?!=none)|(?<=\s)-WhatIf\b";

    // A call found on the raw text or on the normalised one (when it differs). The patterns carry no
    // dry-run exemption of their own: a call found is judged here, and exempted only when the flag is
    // confirmed (ExemptionConfirmed). Any doubt keeps the row (fail closed).
    private static string? Judge(string raw, string norm, string shell, System.Buffers.SearchValues<string> words, string gate,
        (string What, string Pattern, string Test)[] strict, bool sqlOnly)
    {
        var found = Hit(raw, shell, words, gate, strict, sqlOnly) ?? (ReferenceEquals(raw, norm) || raw == norm ? null : Hit(norm, shell, words, gate, strict, sqlOnly));
        if (found is null)
        {
            // A quote map can call a real call quoted text when the doubt is about the quotes.
            return MentionsExemption(raw) && ExemptionDoubt(raw, norm, shell, strict)
                ? PlainHit(raw, words, gate, strict) ?? PlainHit(norm, words, gate, strict)
                : null;
        }

        return MentionsExemption(raw) && ExemptionConfirmed(raw, norm, shell, strict) ? null : found;
    }

    private static string? PlainHit(string text, System.Buffers.SearchValues<string> words, string gate, (string What, string Pattern, string Test)[] kinds) =>
        Ps.HoldsAny(text, words) && Ps.Match(text, gate) ? kinds.FirstOrDefault(k => Ps.Match(text, k.Test)).What : null;

    private static bool MentionsExemption(string text) =>
        text.Contains("dry-run", StringComparison.OrdinalIgnoreCase) || text.Contains("whatif", StringComparison.OrdinalIgnoreCase);

    // Doubt: a heredoc or here-string body that is not data for the dry-run call (CommandLine), the
    // readings of the command line see different flags, a backtick substitution, a quote is
    // unmatched, or the check cannot run.
    private static bool ExemptionDoubt(string raw, string norm, string shell, (string What, string Pattern, string Test)[] strict)
    {
        try
        {
            if (CommandLine(raw, norm, shell, strict) is not { } line)
            {
                return true;
            }

            (raw, norm) = line;
            var bash = shell != "powershell";
            var seen = Ps.RxMatches(raw, ExemptionFlag).Count;
            return seen == 0 || seen != Ps.RxMatches(norm, ExemptionFlag).Count || HasBody(raw, bash) || HasBody(norm, bash) ||
                (bash && raw.Contains('`')) || !QuotesBalanced(norm, bash ? '\\' : '`');
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return true;
        }
    }

    // The exemption holds when there is no doubt and, in the shell parser's words of every stage that is
    // such a call, in the raw reading and in the normalised one (a call only one reading finds is judged
    // on its own stage too), exactly one exemption flag word stands and it is valid (ValidFlagAt). A
    // repeated flag is no exemption: kubectl takes the last value. A parser failure or no such stage is
    // no exemption.
    private static bool ExemptionConfirmed(string raw, string norm, string shell, (string What, string Pattern, string Test)[] strict)
    {
        try
        {
            if (ExemptionDoubt(raw, norm, shell, strict) || CommandLine(raw, norm, shell, strict) is not { } line)
            {
                return false;
            }

            // The flag is read on the command line only, never in a body (final review fix wave, F1).
            (raw, norm) = line;
            var bash = shell != "powershell";
            var any = false;
            var readings = raw == norm ? [raw] : new[] { raw, norm };
            foreach (var reading in readings)
            {
                foreach (var stage in ShellParser.AllStages(ShellParser.Split(reading, bash)))
                {
                    if (strict.All(k => !Ps.Match(stage, k.Test)))
                    {
                        continue;
                    }

                    any = true;
                    var w = HttpCallAnalysis.SplitCallWords(stage, bash);
                    if (w.Count(x => Ps.Match(x, AnyExemptionWord)) != 1 || !Enumerable.Range(0, w.Count).Any(i => ValidFlagAt(w, i, bash)))
                    {
                        return false;
                    }
                }
            }

            // The text scan last: it is the costlier check, and a refused stage makes it moot.
            return any && !readings.Any(r => FlagAfterUnreadable(r, bash));
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return false;
        }
    }

    // Only a bare --dry-run, --dry-run=client|server|true, a bare -WhatIf or -WhatIf:$true counts. Not
    // after a bare --, and a bare --dry-run followed by none, false or 0 is no dry run. The word right
    // before the flag must be one the guard reads as written (ReadableBefore), else that word may be,
    // or become once the shell expands it, an option that takes the flag as its value.
    private static bool ValidFlagAt(List<string> w, int i, bool bash)
    {
        var word = w[i];
        var dry = word == "--dry-run" || Ps.Match(word, @"(?i)^--dry-run=(?:client|server|true)$");
        var whatIf = Ps.Match(word, @"(?i)^-WhatIf(?::\$true)?$");
        if (!dry && !whatIf)
        {
            return false;
        }

        if (w.Take(i).Any(x => x == "--"))
        {
            return false;
        }

        if (i > 0 && !ReadableBefore(w[i - 1], bash, whatIf && !bash && Ps.Match(w[0], Cmdlet)) && !ProgramSwitch(w, w[i - 1]))
        {
            return false;
        }

        return !(word == "--dry-run" && i + 1 < w.Count && Ps.Match(w[i + 1], @"(?i)^(?:none|false|0)$"));
    }

    // The parser's stage text drops a substitution ($(...), and a PowerShell @(...)), so the word the
    // shell makes of it before a flag is not in the stage's words. Read the text as written instead:
    // a flag word whose preceding word is not ReadableBefore is no exemption. Each backward scan stops
    // at the previous flag (a word holding one is unreadable too), so the cost stays linear.
    private static bool FlagAfterUnreadable(string text, bool bash)
    {
        var floor = 0;
        foreach (System.Text.RegularExpressions.Match m in Ps.RxMatches(text, FlagWordStart))
        {
            var end = m.Index;
            while (end > floor && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            // A word that ends with a quote starts at its opening quote when a blank comes before that
            // quote ("my file.yaml"); anything else is read up to the previous blank.
            var start = -1;
            if (end - 2 >= floor && text[end - 1] is '\'' or '"')
            {
                var open = text.LastIndexOf(text[end - 1], end - 2, end - 1 - floor);
                if (open >= floor && (open == 0 || (open > floor && char.IsWhiteSpace(text[open - 1]))))
                {
                    start = open;
                }
            }

            if (start < 0)
            {
                start = end;
                while (start > floor && !char.IsWhiteSpace(text[start - 1]))
                {
                    start--;
                }
            }

            var reachedFlag = start == floor && floor > 0;
            var whatIf = m.Value.StartsWith("-W", StringComparison.OrdinalIgnoreCase);
            floor = m.Index + m.Length;

            // A $name before -WhatIf is checked on the stage, where the program is known.
            // A row program's own switch (ProgramSwitches) passes this text scan; the stage check
            // (ValidFlagAt) holds it to the program it belongs to.
            if (end > start && (reachedFlag || !ReadableBefore(text[start..end], bash, whatIf) && !AnyProgramSwitch.Contains(text[start..end])))
            {
                return true;
            }
        }

        return false;
    }

    // A dry-run or -WhatIf flag at the start of a word.
    private const string FlagWordStart = @"(?i)(?<=\s)(?:--dry-run|-WhatIf)";

    // The word before a dry-run flag, as written (fail closed). Readable: a lone - (stdin, as in
    // kubectl apply -f -), a known switch, an option carrying a plain value, a plain word, a path
    // under ~/, or one quoted literal whose text does not start with a dash. In PowerShell also a
    // switch bound to $true or $false (constants there, word-split variables in bash), a backslash
    // (no escape there), and before -WhatIf on a cmdlet a simple $name (a cmdlet never reads a value
    // as a parameter name; a native program gets it as an argument). No escape, expansion, glob,
    // brace, bare tilde, splat or subexpression; in PowerShell no comma either (an array).
    private static bool ReadableBefore(string word, bool bash, bool cmdletWhatIf = false)
    {
        if (word == "-" || Ps.Match(word, KnownSwitch) || Ps.Match(word, bash ? QuotedBash : QuotedPs))
        {
            return true;
        }

        if (!bash && (Ps.Match(word, BoundSwitch) || (cmdletWhatIf && Ps.Match(word, SimpleVariable)) || word.Contains(',')))
        {
            return !word.Contains(',');
        }

        return bash
            ? Ps.Match(word, PlainWord) || Ps.Match(word, OptionWithValue) || Ps.Match(word, HomePath)
            : Ps.Match(word, PlainWordPs) || Ps.Match(word, OptionWithValuePs) || Ps.Match(word, HomePathPs);
    }

    // No leading - or @, and only characters no shell expands or unquotes (PowerShell: a backslash too).
    private const string PlainWord = @"^[\p{L}\p{Nd}_./:+=,][\p{L}\p{Nd}_./:+=,@-]*$";
    private const string PlainWordPs = @"^[\p{L}\p{Nd}_./\\:+=,][\p{L}\p{Nd}_./\\:+=,@-]*$";

    // --name=value, -f=-, -Name:value, with a plain value (it may be empty or start with a dash).
    private const string OptionWithValue = @"^--?[A-Za-z][A-Za-z0-9-]*[=:][\p{L}\p{Nd}_./:+=,@-]*$";
    private const string OptionWithValuePs = @"^--?[A-Za-z][A-Za-z0-9-]*[=:][\p{L}\p{Nd}_./\\:+=,@-]*$";

    // A path under the home folder: one word, never a bare ~ or ~user.
    private const string HomePath = @"^~/[\p{L}\p{Nd}_./:+=,@-]*$";
    private const string HomePathPs = @"^~[/\\][\p{L}\p{Nd}_./\\:+=,@-]*$";

    // One quoted literal whose text does not start with a dash: bash '...', or "..." with no $, backtick
    // or backslash; PowerShell '...', or "..." with no $ or backtick (its typographic quotes excluded).
    private const string QuotedBash = @"^(?:'(?!\p{Pd})[^']*'|""(?!\p{Pd})[^""$`\\]*"")$";
    private const string QuotedPs = @"^(?:'(?!\p{Pd})[^'\u2018-\u201B]*'|""(?!\p{Pd})[^""$`\u201C-\u201E]*"")$";

    // A PowerShell switch bound to a constant, as in -Confirm:$false.
    private const string BoundSwitch = @"(?i)^-[A-Za-z][A-Za-z0-9-]*:\$(?:true|false)$";

    // A simple PowerShell variable.
    private const string SimpleVariable = @"^\$[A-Za-z_][A-Za-z0-9_]*$";

    // A cmdlet name, Verb-Noun.
    private const string Cmdlet = @"^[A-Za-z]+-[A-Za-z][A-Za-z0-9]*$";

    // Any word that sets the exemption, whatever its value.
    private const string AnyExemptionWord = @"(?i)^(?:--dry-run(?:=.*)?|-WhatIf(?::.*)?)$";

    private const string KnownSwitch = @"(?i)^-{1,2}(?:debug|wait|atomic|force|verbose|yes|y|auto-approve|create-namespace|recursive|r|validate|whatif)$";

    // The boolean options of the row programs that take a dry-run flag, keyed on the program (final
    // review fix wave, R4): such an option never takes the next word as its value, so a dry-run flag
    // right after one is read as written. Any option not listed here, a value-taking one the guard
    // does not know included (--field-manager), still makes the flag doubtful (fail closed).
    private static readonly string[] KubectlSwitches =
    [
        "--all", "-A", "--all-namespaces", "--allow-missing-template-keys", "--delete-emptydir-data", "--disable-eviction", "--force-conflicts",
        "--ignore-daemonsets", "--ignore-not-found", "--insecure-skip-tls-verify", "--leave-stdin-open", "--list", "--local", "--match-server-version",
        "--now", "--openapi-patch", "--overwrite", "--privileged", "--prune", "--quiet", "--record", "-R", "--rm", "--save-config", "--server-side",
        "--show-managed-fields", "--stdin", "-i", "--tty", "-t", "--warnings-as-errors", "--windows-line-endings",
    ];

    private static readonly Dictionary<string, HashSet<string>> ProgramSwitches = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kubectl"] = new(KubectlSwitches, StringComparer.Ordinal),
        ["oc"] = new(KubectlSwitches, StringComparer.Ordinal),
        ["helm"] = new(
        [
            "--install", "-i", "--reuse-values", "--reset-values", "--reset-then-reuse-values", "--cleanup-on-fail", "--skip-crds", "--no-hooks",
            "--devel", "--wait-for-jobs", "--dependency-update", "--disable-openapi-validation", "--render-subchart-notes",
            "--insecure-skip-tls-verify", "--pass-credentials", "--skip-schema-validation", "--take-ownership", "--hide-notes", "--verify",
            "--replace", "--generate-name", "-g", "--enable-dns", "--plain-http", "--keep-history", "--recreate-pods", "--hide-secret",
        ], StringComparer.Ordinal),
    };

    // Every program's switches: the text scan (FlagAfterUnreadable) cannot tell the program, the stage
    // check can.
    private static readonly HashSet<string> AnyProgramSwitch = new(ProgramSwitches.Values.SelectMany(s => s), StringComparer.Ordinal);

    // Whether `word` is a boolean option of the program the call's words run (ProgramSwitches): the
    // program is the first word past assignments and a call operator, by its leaf name (.exe dropped).
    private static bool ProgramSwitch(List<string> w, string word)
    {
        var at = 0;
        while (at < w.Count && (w[at] == "&" || Ps.Match(w[at], @"^[A-Za-z_][A-Za-z0-9_]*=")))
        {
            at++;
        }

        if (at >= w.Count)
        {
            return false;
        }

        var name = w[at][(w[at].LastIndexOfAny(['\\', '/']) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return ProgramSwitches.TryGetValue(name, out var switches) && switches.Contains(word);
    }

    // The command line the dry-run flag is read on (final review fix wave, F1): the raw text with each
    // heredoc or here-string body taken out when that body is data for the dry-run call itself, and its
    // normalised reading made again from it. Null (doubt) when a body is not certainly such data.
    private static (string Raw, string Norm)? CommandLine(string raw, string norm, string shell, (string What, string Pattern, string Test)[] strict)
    {
        var bash = shell != "powershell";
        if (!HasBody(raw, bash) && !HasBody(norm, bash))
        {
            return (raw, norm);
        }

        return WithoutDataBodies(raw, bash, strict) is { } line && !HasBody(line, bash) ? (line, Normalised(line, shell)) : null;
    }

    // The text with every body taken out, or null when one is not data for a row call. A body is data
    // when it is closed, holds no dry-run or -WhatIf word and no row call (as written or normalised),
    // expands nothing (a quoted heredoc delimiter or a single-quoted here-string; else no $, backtick
    // or backslash in it), and feeds the row call itself: a heredoc opened on the line of that call,
    // alone there, or a here-string piped straight into it. A body fed to a shell or to anything else
    // is doubt (fail closed). One pass over the text.
    private static string? WithoutDataBodies(string s, bool bash, (string What, string Pattern, string Test)[] strict)
    {
        bool IsData(string body, bool literal) =>
            !MentionsExemption(body) && (literal || body.AsSpan().IndexOfAny(bash ? "$`\\" : "$`") < 0) &&
            strict.All(k => !Ps.Match(body, k.Test) && !Ps.Match(Normalised(body, bash ? "bash" : "powershell"), k.Test));

        bool RowCall(string segment) => strict.Any(k => Ps.Match(segment, k.Test));

        var sb = new StringBuilder(s.Length);
        var from = 0;
        while (true)
        {
            var at = bash ? NextHeredoc(s, from) : NextHereString(s, from);
            if (at < 0)
            {
                return sb.Append(s, from, s.Length - from).ToString();
            }

            var lineStart = s.LastIndexOf('\n', Math.Max(at - 1, 0)) + 1;
            if (lineStart > at)
            {
                lineStart = 0;
            }

            var opener = s[lineStart..at];
            var cut = opener.LastIndexOfAny([';', '|', '&', '(', '{']);
            var segment = cut < 0 ? opener : opener[(cut + 1)..];
            var eol = s.IndexOf('\n', at);
            if (eol < 0)
            {
                return null;
            }

            if (bash)
            {
                // <<[-] delimiter, the delimiter quoted ('EOF', "EOF", \EOF) or bare; nothing else
                // opens a body on that line.
                var m = Ps.RxMatches(s[at..eol], @"^<<(-?)[ \t]*(?:'([A-Za-z_][\w.-]*)'|""([A-Za-z_][\w.-]*)""|\\([A-Za-z_][\w.-]*)|([A-Za-z_][\w.-]*))");
                if (m.Count == 0 || s[(at + m[0].Length)..eol].Contains("<<", StringComparison.Ordinal))
                {
                    return null;
                }

                var g = m[0].Groups;
                var delimiter = g[2].Value + g[3].Value + g[4].Value + g[5].Value;
                var literal = !g[5].Success;
                var dash = g[1].Value == "-";
                var close = -1;
                var bodyEnd = -1;
                for (var line = eol + 1; line <= s.Length;)
                {
                    var next = s.IndexOf('\n', line);
                    var end = next < 0 ? s.Length : next;
                    var text = s[line..end].TrimEnd('\r');
                    if ((dash ? text.TrimStart('\t') : text) == delimiter)
                    {
                        bodyEnd = line;
                        close = end;
                        break;
                    }

                    if (next < 0)
                    {
                        break;
                    }

                    line = next + 1;
                }

                if (close < 0 || !RowCall(segment) || !IsData(s[(eol + 1)..bodyEnd], literal))
                {
                    return null;
                }

                // The opener goes with its body: the line keeps what stands around it.
                var opened = at + m[0].Length;
                sb.Append(s, from, at - from).Append(s, opened, eol - opened);
                from = close;
            }
            else
            {
                // @' or @" then the line end; the body closes with '@ or "@ at a line start, then the
                // line goes on with a pipe into the row call, or the opening line is that call.
                var q = s[at + 1];
                var close = s.IndexOf("\n" + q + "@", eol, StringComparison.Ordinal);
                if (close < 0)
                {
                    return null;
                }

                var after = close + 3;
                var afterEnd = s.IndexOf('\n', after);
                var rest = s[after..(afterEnd < 0 ? s.Length : afterEnd)];
                var piped = Ps.Match(rest, @"^[ \t]*\|") && RowCall(rest.TrimStart()[1..].Split(['|', ';'])[0]);
                if (!(piped || RowCall(segment)) || !IsData(s[(eol + 1)..close], q == '\''))
                {
                    return null;
                }

                sb.Append(s, from, at - from).Append("''");
                from = after;
            }
        }
    }

    // Where the next heredoc opener (<<, not <<<) starts, from `from`; -1 when none.
    private static int NextHeredoc(string s, int from)
    {
        for (var i = s.IndexOf("<<", from, StringComparison.Ordinal); i >= 0; i = s.IndexOf("<<", i + 2, StringComparison.Ordinal))
        {
            if (i + 2 < s.Length && s[i + 2] == '<')
            {
                i++;
                continue;
            }

            return i;
        }

        return -1;
    }

    // Where the next here-string opener (@' or @") starts, from `from`; -1 when none.
    private static int NextHereString(string s, int from)
    {
        var a = s.IndexOf("@'", from, StringComparison.Ordinal);
        var b = s.IndexOf("@\"", from, StringComparison.Ordinal);
        return a < 0 ? b : b < 0 ? a : Math.Min(a, b);
    }

    private static bool HasBody(string s, bool bash)
    {
        if (!bash)
        {
            return s.Contains("@'", StringComparison.Ordinal) || s.Contains("@\"", StringComparison.Ordinal);
        }

        for (var i = s.IndexOf("<<", StringComparison.Ordinal); i >= 0; i = s.IndexOf("<<", i + 2, StringComparison.Ordinal))
        {
            if (i + 2 >= s.Length || s[i + 2] != '<')
            {
                return true;
            }

            i++;
        }

        return false;
    }

    private static bool QuotesBalanced(string s, char esc)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is '\'' or '"')
            {
                i = ClosingQuote(s, i, esc);
                if (i < 0)
                {
                    return false;
                }
            }
            else if (s[i] == esc)
            {
                i++;
            }
        }

        return true;
    }

    private static string? Hit(string text, string shell, System.Buffers.SearchValues<string> words, string gate, (string What, string Pattern, string Test)[] kinds, bool sqlOnly) =>
        Ps.HoldsAny(text, words) && Ps.Match(text, gate) ? Find(text, shell, kinds, sqlOnly) : null;

    // The first kind of call found outside quoted text no shell runs. A SQL statement sits in quotes
    // by nature, so for it only the client program must be outside them.
    private static string? Find(string text, string shell, (string What, string Pattern, string Test)[] kinds, bool SqlOnly)
    {
        foreach (var (what, pattern, test) in kinds)
        {
            if (!Ps.Match(text, test))
            {
                continue;
            }

            var sql = SqlOnly && pattern.StartsWith(SqlProgram, StringComparison.Ordinal);
            if (!ShellWrites.AllInsideQuotes(text, sql ? SqlProgram : pattern, shell))
            {
                return what;
            }
        }

        return null;
    }

    // A commit or a new branch: what R7 local covers.
    private static string? LocalWrite(string text, string shell)
    {
        foreach (var call in GitCallAnalysis.Calls(text, shell))
        {
            if (call.Foreign)
            {
                continue;
            }

            var a = call.Args;
            bool Has(string pattern) => a.Any(w => Ps.CMatch(w, pattern));
            var stop = Has("^--(abort|quit|skip|show-current-patch|edit-todo)$");
            var what = call.Verb switch
            {
                "commit" => "git commit",
                "merge" or "cherry-pick" or "revert" or "am" or "rebase" when !stop => $"git {call.Verb}, which makes commits",
                "checkout" when Has("^(-b|-B|--orphan)$") => "git checkout -b, a new branch",
                "switch" when Has("^(-c|-C|--create|--force-create|--orphan)$") => "git switch -c, a new branch",
                "worktree" when a.Count > 0 && a[0] == "add" && Has("^(-b|-B)$") => "git worktree add -b, a new branch",
                "branch" when a.Any(w => !w.StartsWith('-')) &&
                    !Has(@"^(-d|-D|--delete|-l|--list|-a|--all|-r|--remotes|-v|-vv|--verbose|--show-current|--contains|--no-contains|--merged|--no-merged|--points-at|-u|--set-upstream-to.*|--unset-upstream|--edit-description)$")
                    => "git branch <name>, a new branch",
                _ => null,
            };
            if (what is not null)
            {
                return what;
            }
        }

        return null;
    }
}
