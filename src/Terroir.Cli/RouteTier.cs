namespace Terroir.Cli;

/// <summary>Who may call a route. Tier 2 (presence, I2) has no value yet.</summary>
public enum Tier
{
    /// <summary>Any local caller, such as a session.</summary>
    Local = 1,

    /// <summary>Only through the nonce door, run elevated.</summary>
    Elevated = 3,
}

/// <summary>Endpoint metadata: the access tier a route declares. Every route carries exactly one.</summary>
public sealed record RouteTier(Tier Tier);

/// <summary>
/// Endpoint metadata: the nonce-door operation a route serves elevated. On a tier-3 route it is the
/// only way in; on a tier-1 route it is a branch taken only when the request carries
/// <see cref="NonceDoor.Header"/> and the door opens. Present only where the door exists (the service install).
/// </summary>
public sealed record DoorOperation(string Operation);
