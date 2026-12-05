namespace LimtoSchemaCraft.Game;

/// <summary>
/// Maps an event option's `effect` to the `eventPick.kind` the wire carries when that option
/// needs a target. The five kinds are the complete set observed in 605 captured stage-2 states
/// (SINNER 229, SWAP 176, KEYWORD 104, EGO 62, PERSONALITY 34), and the id domain differs per
/// kind: SINNER carries *sinner* ids (11, 4, 1, ...), the others carry personality / ego ids.
///
/// Effects with no target ("SwapAffiliationRandom", "SyncUpRandom", "PackRandom", "FinalBoss",
/// "BossStageUnlock", "BossDecline", "RerollToGeneric") return null.
/// </summary>
public static class EventPickKinds
{
    public const string Sinner = "SINNER";
    public const string Swap = "SWAP";
    public const string Keyword = "KEYWORD";
    public const string Ego = "EGO";
    public const string Personality = "PERSONALITY";

    /// <summary>Null when the effect resolves without asking the player for a target.</summary>
    public static string? KindFor(string? effect)
    {
        var e = effect ?? "";
        var needsTarget = e.Contains("Pick", StringComparison.Ordinal)
                          || e.Contains("Keyword", StringComparison.Ordinal);
        if (!needsTarget) return null;

        if (e.Contains("Keyword", StringComparison.Ordinal)) return Keyword;
        if (e.StartsWith("Ego", StringComparison.Ordinal)) return Ego;
        if (e.StartsWith("SyncUp", StringComparison.Ordinal)) return Personality;
        if (e.StartsWith("Recruit", StringComparison.Ordinal)) return Personality;
        if (e.Contains("Affiliation", StringComparison.Ordinal)) return Sinner;
        if (e.Contains("Swap", StringComparison.Ordinal)) return Swap;
        return Sinner;
    }
}
