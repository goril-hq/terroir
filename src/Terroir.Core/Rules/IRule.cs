using Terroir.Core.Hooks;

namespace Terroir.Core.Rules;

/// <summary>
/// One policy rule (ADR 0005), proved by its test vectors. A rule reads the context and answers; it
/// never writes, and agent text cannot change its result.
/// </summary>
public interface IRule
{
    /// <summary>Stable identifier, used in audit events and reasons.</summary>
    string Id { get; }

    /// <summary>The hook events the rule looks at (PreToolUse, PostToolUse, ...).</summary>
    IReadOnlyCollection<string> Events { get; }

    /// <summary>True when an error in the rule must refuse the call (fail closed).</summary>
    bool FailClosed { get; }

    RuleVerdict Evaluate(HookContext context);
}

/// <summary>A rule whose decisions apply in shadow mode too: it stops work on the user's order.</summary>
public interface IEnforcedInShadow;
