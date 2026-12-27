using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Terroir.Core.Rules;

namespace Terroir.Core.Hooks;

/// <summary>How the dispatcher answers: shadow records its verdict and answers nothing (I1 default).</summary>
public enum DispatchMode
{
    Shadow,
    Enforce,
}

/// <summary>
/// The policy enforcement point (ADR 0005): runs every rule of the event in a fixed order, isolates
/// rule errors (fail closed where the rule says so), combines the verdicts, and audits.
/// </summary>
public sealed class Dispatcher(IReadOnlyList<IRule> rules, IAuditSink audit)
{
    /// <summary>
    /// The time one call may take to judge, below the 5 seconds the hook shim waits (send.sh,
    /// <c>--max-time 5</c>): past it the work stops and a call that can change something is refused
    /// (task 5b), so one command cannot hold a service thread.
    /// </summary>
    public static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(4);

    /// <summary>
    /// The time the rules that act in shadow mode (the kill switch, revoked integrations) still get
    /// when the budget ran out before they ran.
    /// </summary>
    public static readonly TimeSpan ShadowGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>The budget of one evaluation (<see cref="RequestBudget"/>; tests set a shorter one).</summary>
    public TimeSpan Budget { get; init; } = RequestBudget;

    public DispatchResult Evaluate(HookContext context)
    {
        using var deadline = Platform.Deadline.Start(Budget);

        // Before any rule: the readers recurse per level, and a stack overflow ends the whole service
        // (audit CTRL-02). Counted without parsing, so it cannot overflow itself.
        if (context.Payload.HookEvent == "PreToolUse" && context.Payload.IsShellTool
            && Shell.ShellNesting.Exceeds(context.Payload.Input("command")))
        {
            // The rules that act in shadow mode still run (the kill switch, revoked integrations): shadow
            // answers only their verdicts, so a deep command must not skip them. The parser bound keeps
            // them from recursing, and a failure refuses (CanChange is true for such a command).
            return new DispatchResult(Decision.Deny, [.. ActingInShadow(context, NoRules), new RuleVerdict("core.nesting", Decision.Deny, NestingReason)]);
        }

        var verdicts = new List<RuleVerdict>();
        foreach (var rule in rules.Where(r => r.Events.Contains(context.Payload.HookEvent)))
        {
            try
            {
                verdicts.Add(rule.Evaluate(context));
            }
            catch (Platform.DeadlineExceededException)
            {
                // A rule that acts in shadow mode and was stopped refuses (it fails closed); the
                // others are judged by the deadline below.
                if (rule is IEnforcedInShadow)
                {
                    verdicts.Add(new RuleVerdict(rule.Id, Decision.Deny, TimedOutReason(context)));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // SEC-17 (spec 3.0): a rule that cannot reach a verdict refuses every call that can
                // change something, whatever it declares; a read still passes.
                var refuse = rule.FailClosed || (context.Payload.HookEvent == "PreToolUse" && CanChange(context));
                verdicts.Add(new RuleVerdict(rule.Id, refuse ? Decision.Deny : Decision.None,
                    $"the rule itself failed: {e.GetType().Name}: {e.Message}"));
            }

            // Past the deadline the remaining rules are not run: the call is judged unread. A rule that
            // caught the stop itself is caught here.
            if (Platform.Deadline.Expired)
            {
                return TimedOut(context, verdicts);
            }
        }

        var decision = verdicts.Any(v => v.Decision == Decision.Deny) ? Decision.Deny
            : verdicts.Any(v => v.Decision == Decision.Ask) ? Decision.Ask
            : Decision.None;

        // Only a call that goes ahead records anything. An asked call may still be refused by the
        // user, so it records nothing either; what it implies is recorded once it has run (PostToolUse).
        if (decision == Decision.None && !Reserve(verdicts))
        {
            decision = Decision.Ask;
        }

        if (decision == Decision.None)
        {
            foreach (var effect in verdicts.SelectMany(v => v.Effects))
            {
                try
                {
                    effect();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // A failed record must not change the verdict; the next call records again.
                }
            }
        }

        return new DispatchResult(decision, verdicts);
    }

    // Takes what the rules must hold before the call goes ahead, in rule order. The first one lost
    // (or that throws: nothing proves it was taken) replaces its rule's verdict with an ask, and the
    // later ones are not tried. What was taken before it stays: it is the session's own.
    private static bool Reserve(List<RuleVerdict> verdicts)
    {
        for (var i = 0; i < verdicts.Count; i++)
        {
            foreach (var reserve in verdicts[i].Reservations)
            {
                string? lost;
                try
                {
                    lost = reserve();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // The message may hold a path: only the kind of error is said.
                    lost = $"the claim this call needs could not be recorded ({e.GetType().Name}), so another session may be working there too. " +
                           "Approve only if no other session works there; otherwise refuse, and try again.";
                }

                if (lost is not null)
                {
                    verdicts[i] = new RuleVerdict(verdicts[i].RuleId, Decision.Ask, lost);
                    return false;
                }
            }
        }

        return true;
    }

    // The rules that act in shadow mode, run on an early exit so shadow still answers with their
    // verdicts; those in skip already ran. A failure refuses (they fail closed). With a grace, each
    // runs under a deadline of its own: the evaluation's has passed.
    private List<RuleVerdict> ActingInShadow(HookContext context, IReadOnlySet<string> skip, TimeSpan? grace = null)
    {
        var acting = new List<RuleVerdict>();
        foreach (var r in rules.Where(r => r is IEnforcedInShadow && r.Events.Contains(context.Payload.HookEvent) && !skip.Contains(r.Id)))
        {
            using var own = grace is { } g ? Platform.Deadline.Replace(g) : default;
            try
            {
                acting.Add(r.Evaluate(context));
            }
            catch (Platform.DeadlineExceededException)
            {
                acting.Add(new RuleVerdict(r.Id, Decision.Deny, TimedOutReason(context)));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                acting.Add(new RuleVerdict(r.Id, Decision.Deny, $"the rule itself failed: {e.GetType().Name}: {e.Message}"));
            }
        }

        return acting;
    }

    // The deadline passed: the rules not run yet are not run, except those that act in shadow mode
    // (another early exit, like the nesting bound). A call that can change something is refused: a
    // shell command not read to its end cannot be called a read. Otherwise the rules left out count
    // as failed ones (SEC-17): a rule that fails closed refuses. Nothing is recorded.
    private DispatchResult TimedOut(HookContext context, List<RuleVerdict> verdicts)
    {
        var payload = context.Payload;
        var ran = verdicts.Select(v => v.RuleId).ToHashSet(StringComparer.Ordinal);
        var acting = ActingInShadow(context, ran, ShadowGrace);
        var left = rules.Where(r => r.Events.Contains(payload.HookEvent) && !ran.Contains(r.Id) && r is not IEnforcedInShadow);
        var refuse = (payload.HookEvent == "PreToolUse" && (payload.IsShellTool || !ReadTools.Contains(payload.ToolName)))
            || left.Any(r => r.FailClosed);
        List<RuleVerdict> all = [.. verdicts, .. acting, new RuleVerdict("core.deadline", refuse ? Decision.Deny : Decision.None, TimedOutReason(context))];
        var decision = all.Any(v => v.Decision == Decision.Deny) ? Decision.Deny
            : all.Any(v => v.Decision == Decision.Ask) ? Decision.Ask
            : Decision.None;
        return new DispatchResult(decision, all);
    }

    private static string TimedOutReason(HookContext context) => context.Payload.IsShellTool
        ? "the command took too long to read: it cannot be read before it runs. Split it into shorter commands, or ask the user first."
        : "the call took too long to judge: it cannot be judged before it runs. Split it into smaller calls, or ask the user first.";

    private static readonly HashSet<string> NoRules = [];

    private static readonly string NestingReason =
        $"the command nests deeper than {Shell.ShellParser.MaxNesting} levels: it cannot be read before it runs. Split it into simpler commands.";

    // Tools that only read. Anything else, an unknown or MCP tool included, can change something.
    private static readonly HashSet<string> ReadTools =
        new(["Read", "Grep", "Glob", "LS", "NotebookRead", "WebSearch", "WebFetch", "ToolSearch"], StringComparer.Ordinal);

    /// <summary>True when the call can change something: not a read-only tool, not a strictly read-only shell command.</summary>
    public static bool CanChange(HookContext context)
    {
        var payload = context.Payload;
        if (ReadTools.Contains(payload.ToolName))
        {
            return false;
        }

        if (!payload.IsShellTool)
        {
            return true;
        }

        var command = payload.Input("command");
        if (Shell.ShellNesting.Exceeds(command))
        {
            return true;
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        try
        {
            return !new Shell.RemoteWriteAnalyzer(p => context.Paths.Resolve(p, payload.Cwd)).IsStrictlyReadOnly(command, shell);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return true;
        }
    }

    /// <summary>Evaluates, audits, and returns the JSON Claude Code expects (shadow: always "{}").</summary>
    public string Answer(HookContext context, DispatchMode mode)
    {
        // One budget for the evaluation and what follows it (a failed audit reads the command again).
        using var deadline = Platform.Deadline.Start(Budget);
        var result = Evaluate(context);
        try
        {
            audit.Record(AuditEvent.From(context.Payload, result, mode));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Shadow mode blocks nothing, so a failed record lets the call through. Enforcing, a call
            // that can change something is not run unaudited (SEC-14, SEC-17); a read still passes.
            if (mode == DispatchMode.Enforce && context.Payload.HookEvent == "PreToolUse" && CanChange(context))
            {
                result = new DispatchResult(Decision.Deny,
                    [.. result.Verdicts, new RuleVerdict("core.audit", Decision.Deny, $"the audit could not record this call ({e.GetType().Name}); a call that can change something is not run unaudited. Try again; if it persists, the user runs terroir doctor.")]);
                return HookOutput(context.Payload.HookEvent, result);
            }
        }

        if (mode == DispatchMode.Shadow)
        {
            // Shadow mode compares ported rules with the guards they replace; a rule that stops
            // work on the user's order (the kill switch) acts in both modes.
            var acting = result.Verdicts
                .Where(v => v.Decision != Decision.None && rules.Any(r => r.Id == v.RuleId && r is IEnforcedInShadow))
                .ToList();
            if (acting.Count == 0)
            {
                return "{}";
            }

            result = new DispatchResult(acting.Any(v => v.Decision == Decision.Deny) ? Decision.Deny : Decision.Ask, acting);
        }

        if (result.Decision == Decision.None)
        {
            return "{}";
        }

        return HookOutput(context.Payload.HookEvent, result);
    }

    internal static string HookOutput(string hookEvent, DispatchResult result)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            if (hookEvent == "PreToolUse")
            {
                w.WriteStartObject("hookSpecificOutput");
                w.WriteString("hookEventName", hookEvent);
                w.WriteString("permissionDecision", result.Decision == Decision.Ask ? "ask" : "deny");
                w.WriteString("permissionDecisionReason", result.Reasons);
                w.WriteEndObject();
            }
            else
            {
                w.WriteString("decision", "block");
                w.WriteString("reason", result.Reasons);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>Where audit events go (append-only, SEC-14).</summary>
public interface IAuditSink
{
    void Record(AuditEvent auditEvent);
}

/// <summary>
/// One audit event: references and decisions, never raw content (SEC-14, SEC-04). The tool input is
/// kept as a SHA-256 and a length only, so a secret in a command is never copied into the log; the
/// same hash lets shadow verdicts be compared with the old hooks' on the same command.
/// </summary>
public sealed record AuditEvent(
    DateTimeOffset At, string Session, string HookEvent, string Tool, string Cwd,
    string InputSha256, int InputLength, string Mode, string Decision, IReadOnlyList<string> Rules, string KeySha256 = "")
{
    /// <summary>The input field that identifies a call, in order: the command, the file, the pattern, the URL.</summary>
    public static readonly string[] KeyFields = ["command", "file_path", "notebook_path", "pattern", "url"];

    public static AuditEvent From(HookPayload payload, DispatchResult result, DispatchMode mode)
    {
        var input = payload.ToolInput.ValueKind == JsonValueKind.Undefined ? "" : payload.ToolInput.GetRawText();
        var hash = Sha(input);
        var key = KeyFields.Select(payload.Input).FirstOrDefault(v => v != "");
        return new AuditEvent(DateTimeOffset.UtcNow, payload.SessionId, payload.HookEvent, payload.ToolName, payload.Cwd,
            hash, input.Length, mode.ToString().ToLowerInvariant(), result.Decision.ToString().ToLowerInvariant(),
            result.Verdicts.Where(v => v.Decision != Hooks.Decision.None).Select(v => $"{v.RuleId}:{v.Decision.ToString().ToLowerInvariant()}").ToArray(),
            key is null ? "" : Sha(key));
    }

    /// <summary>SHA-256 of a text, lower-case hex: the audit's only trace of a call's content.</summary>
    public static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// Appends audit events as JSON lines, one file per day, under the data root (I1). Moves to the
/// insert-only SQLite table of ADR 0004 with the work-item spine (I4).
/// </summary>
public sealed class JsonLinesAuditSink(string directory) : IAuditSink
{
    private static readonly object Gate = new();

    public void Record(AuditEvent e)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"audit-{e.At.UtcDateTime:yyyy-MM-dd}.jsonl");
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("at", e.At);
            w.WriteString("session", e.Session);
            w.WriteString("event", e.HookEvent);
            w.WriteString("tool", e.Tool);
            w.WriteString("cwd", e.Cwd);
            w.WriteString("inputSha256", e.InputSha256);
            w.WriteNumber("inputLength", e.InputLength);
            if (e.KeySha256 != "")
            {
                w.WriteString("keySha256", e.KeySha256);
            }
            w.WriteString("mode", e.Mode);
            w.WriteString("decision", e.Decision);
            w.WriteStartArray("rules");
            foreach (var r in e.Rules)
            {
                w.WriteStringValue(r);
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        var line = Encoding.UTF8.GetString(stream.ToArray()) + "\n";
        var bytes = new UTF8Encoding(false).GetBytes(line);
        lock (Gate)
        {
            // Readers (GET /audit, terroir compare) open the file at the same time: share it both ways.
            using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            file.Write(bytes);
        }
    }
}

/// <summary>Discards events (tests).</summary>
public sealed class NullAuditSink : IAuditSink
{
    public List<AuditEvent> Events { get; } = [];

    public void Record(AuditEvent auditEvent) => Events.Add(auditEvent);
}
