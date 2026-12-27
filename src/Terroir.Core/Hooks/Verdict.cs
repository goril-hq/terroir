namespace Terroir.Core.Hooks;

public enum Decision
{
    /// <summary>Nothing to say: Claude Code continues as it would.</summary>
    None,

    /// <summary>Let the user decide (PreToolUse "ask").</summary>
    Ask,

    /// <summary>Refuse (PreToolUse "deny"; PostToolUse "block", which reports to the model).</summary>
    Deny,
}

/// <summary>What one rule says about one hook call.</summary>
public sealed record RuleVerdict(string RuleId, Decision Decision, string Reason)
{
    public static RuleVerdict None(string ruleId) => new(ruleId, Decision.None, "");

    /// <summary>
    /// What the rule records if the call goes ahead (a claim taken, a lease renewed). A rule never
    /// writes while it judges: the dispatcher runs these only when no rule refuses the call, so a
    /// refused call leaves no trace that could refuse someone else.
    /// </summary>
    public IReadOnlyList<Action> Effects { get; init; } = [];

    /// <summary>
    /// What the rule must hold before the call may go ahead (a claim on a checkout). Each one takes
    /// something and returns null, or the reason it could not. The dispatcher runs them only when no
    /// rule refuses or asks; the first one lost turns the call into an ask, and the later ones and
    /// every effect are skipped. One that throws counts as lost.
    /// </summary>
    public IReadOnlyList<Func<string?>> Reservations { get; init; } = [];
}

/// <summary>The dispatcher's combined answer: the strongest decision, with every reason.</summary>
public sealed record DispatchResult(Decision Decision, IReadOnlyList<RuleVerdict> Verdicts)
{
    public string Reasons => string.Join("\n\n", Verdicts.Where(v => v.Decision != Decision.None).Select(v => $"[{v.RuleId}] {v.Reason}"));
}
