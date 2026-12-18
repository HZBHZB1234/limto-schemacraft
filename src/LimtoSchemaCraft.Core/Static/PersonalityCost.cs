namespace LimtoSchemaCraft.Static;

/// <summary>
/// The client's personality price curve, reproduced server-side for modded (custom)
/// personalities. The official rows already carry `cost` in `schema-craft-catalog.json`;
/// custom identities are absent from that table, so the value the player's start screen
/// shows (and the budget it enforces) has to be recomputed from the same inputs.
///
/// Reference: client `LimtoCatalog.BuildLive` reads `characterId`, `rank`, `season` and
/// `updatedDate`; `AssignValueTiers` then calls `TableCost(updatedDate, rank, season == 0)`
/// unless the id is the sinner's LCB default (<c>characterId * 100 + 10001</c>), which
/// costs <c>LcbCost</c>. `TableCost` picks the season bucket from `SeasonStartDates`
/// (ignoring index 0; `updatedDate = 0` therefore lands in bucket 0), adds
/// `CostDeltaByRank[rank-1]`, subtracts `RegularCostDelta` for regular identities
/// (`season == 0`), and clamps into `[MinCost, MaxCost]`.
///
/// Validated against the shipped official table: all 197 rows of `schema-craft-catalog`
/// match this formula exactly.
/// </summary>
public static class PersonalityCost
{
    public static int For(int personalityId, int characterId, int rank, int season,
        int updatedDate, CatalogDials? dials = null)
    {
        var d = dials ?? new CatalogDials();

        if (personalityId == characterId * 100 + 10001) return d.LcbCost;

        var bucket = 0;
        for (var i = 1; i < d.SeasonStartDates.Count; i++)
            if (updatedDate >= d.SeasonStartDates[i]) bucket = i;

        var baseCost = d.CostBySeasonRank3.Count > 0
            ? d.CostBySeasonRank3[Math.Clamp(bucket, 0, d.CostBySeasonRank3.Count - 1)]
            : 0;

        var delta = d.CostDeltaByRank.Count > 0
            ? d.CostDeltaByRank[Math.Clamp(rank - 1, 0, d.CostDeltaByRank.Count - 1)]
            : 0;

        var price = baseCost + delta + (season == 0 ? d.RegularCostDelta : 0);
        return Math.Clamp(price, d.MinCost, d.MaxCost);
    }
}
