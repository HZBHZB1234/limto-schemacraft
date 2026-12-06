using LimtoSchemaCraft.Static;

namespace LimtoSchemaCraft.Gen;

/// <summary>
/// The odds a card pack promises, computed from the same numbers the client prints with.
///
/// The game's own text states the contract (`TutoSchemacraft_P11_D2`: "every pack shows the
/// affiliation or keyword it guarantees, and the appearance odds of personalities by cost"),
/// and `LimtoPackLogic.ValueWeights` / `EgoGradeWeights` / `LabelGuaranteeFor` are the code
/// that produces those numbers. This class is the same arithmetic over the same dials:
///
/// * cost line for tier t = `ValueByGrade[grade-1][t] * CostAppearanceMultiplier[t]`,
///   normalised; tier = clamp(cost, 1, TopCost) and tier 1 holds both COST 0 and COST 1
///   (the tip prints it as "COST 0~1");
/// * E.G.O tier line = the same tier weights folded through `EgoGradeByCostColumn`; the
///   *draw* uses the measured per-grade table (`Calibration.EgoTierByPackGrade`) because the
///   dials ship only grade 2's row and the wire disagrees with the fold at grades 3-6;
/// * guarantee = `packDefinitionList[].gradeList[].labelGuaranteeCount` (3 keyword /
///   1 affiliation / 0 sinner), capped by the personality-slot count.
///
/// Everything here is pure: the caller owns the <see cref="Rng"/> and the run state.
/// </summary>
public sealed class PackOdds
{
    /// <summary>`LimtoCatalog.TopCost` = max(`CostBySeasonRank3`) = 6.</summary>
    public const int TopCost = 6;

    private readonly StaticBundle _tables;

    public PackOdds(StaticBundle tables) => _tables = tables;

    public static int TierOf(int cost) => Math.Clamp(cost, 1, TopCost);

    /// <summary>
    /// `LimtoPackLogic.ValueWeights`: the six cost lines of the pack tip, tier 1 = COST 0~1.
    /// </summary>
    public double[] TierWeights(int grade)
    {
        var pack = _tables.Dials.Pack;
        IReadOnlyList<double> row = pack.ValueByGrade.Count == 0
            ? Array.Empty<double>()
            : pack.ValueByGrade[Math.Clamp(grade - 1, 0, pack.ValueByGrade.Count - 1)];
        var mult = pack.CostAppearanceMultiplier;
        var raw = new double[TopCost];
        for (var i = 0; i < TopCost; i++)
        {
            var v = i < row.Count ? Math.Max(0.0, row[i]) : 0.0;
            var m = mult.Count == 0 ? 1.0 : mult[Math.Clamp(i, 0, mult.Count - 1)];
            raw[i] = v * Math.Max(0.0, m);
        }
        var total = raw.Sum();
        if (total <= 0)
        {
            raw[0] = 1.0;
            return raw;
        }
        for (var i = 0; i < raw.Length; i++) raw[i] /= total;
        return raw;
    }

    /// <summary>
    /// E.G.O tier weights the *draw* uses: the measured per-grade table, then a non-empty
    /// `EgoGradeOverrideByGrade` row (in percent), then the `EgoGradeByCostColumn` fold.
    /// </summary>
    public double[] EgoTierWeights(int grade)
    {
        var g = Math.Clamp(grade, 1, 6);
        if (Calibration.EgoTierByPackGrade.Length >= g)
            return (double[])Calibration.EgoTierByPackGrade[g - 1].Clone();

        var pack = _tables.Dials.Pack;
        if (pack.EgoGradeOverrideByGrade.Count >= g && pack.EgoGradeOverrideByGrade[g - 1].Count > 0)
            return pack.EgoGradeOverrideByGrade[g - 1].Select(w => Math.Max(0.0, w) / 100.0).ToArray();

        return FoldEgoTiers(grade);
    }

    /// <summary>`LimtoPackLogic.EgoGradeWeights`: the client's display fold, kept for the
    /// case where neither the measured table nor an override row exists.</summary>
    public double[] FoldEgoTiers(int grade)
    {
        var column = _tables.Dials.Pack.EgoGradeByCostColumn;
        var weights = TierWeights(grade);
        var outWeights = new double[StaticBundle.EgoTierNames.Length];
        for (var i = 0; i < weights.Length; i++)
        {
            if (i >= column.Count) continue;
            var bucket = column[i];
            if (bucket < 0 || bucket >= outWeights.Length) continue;
            outWeights[bucket] += weights[i];
        }
        var total = outWeights.Sum();
        if (total > 0) for (var i = 0; i < outWeights.Length; i++) outWeights[i] /= total;
        return outWeights;
    }

    /// <summary>`LimtoPackLogic.LabelGuaranteeFor` + the catalogue's own row: how many of a
    /// pack's personality cards must carry the pack's label. 0 for a pack with no label.</summary>
    public int Guarantee(PackDefinitionRow? pack, int grade)
    {
        if (pack is null) return 0;
        var row = pack.gradeList.FirstOrDefault(r => r.grade == grade);
        if (row is not null) return Math.Max(0, row.labelGuaranteeCount);

        // The pack is not offered at this grade (the caller normally filters first); fall back
        // to the dials so a boss/event reward pack still ships something sensible.
        var dials = _tables.Dials.Pack;
        return pack.labelKind switch
        {
            "KEYWORD" => dials.LabelGuarantee,
            "ASSOCIATION" => dials.AffiliationLabelGuaranteeByGrade.Count >= grade
                ? dials.AffiliationLabelGuaranteeByGrade[Math.Clamp(grade - 1, 0,
                    dials.AffiliationLabelGuaranteeByGrade.Count - 1)]
                : 1,
            _ => 0,
        };
    }

    /// <summary>True when the pack's label is a keyword or an affiliation (a SINNER pack's
    /// label is its whole pool, so it never needs a separate label draw).</summary>
    public static bool HasLabel(PackDefinitionRow? pack) => pack is not null
        && (string.Equals(pack.labelKind, "KEYWORD", StringComparison.OrdinalIgnoreCase)
            || string.Equals(pack.labelKind, "ASSOCIATION", StringComparison.OrdinalIgnoreCase));

    public static bool IsKeyword(PackDefinitionRow? pack) => pack is not null
        && string.Equals(pack.labelKind, "KEYWORD", StringComparison.OrdinalIgnoreCase);

    public bool MatchesLabel(PackDefinitionRow pack, PersonalityRow row)
    {
        var code = pack.labelCode;
        if (string.IsNullOrEmpty(code)) return false;
        return pack.labelKind.ToUpperInvariant() switch
        {
            "KEYWORD" => row.keywords.Contains(code, StringComparer.OrdinalIgnoreCase),
            "ASSOCIATION" => row.associations.Contains(code, StringComparer.OrdinalIgnoreCase),
            "SINNER" => int.TryParse(code, out var sinner) && row.personalityId / 100 == sinner,
            _ => false,
        };
    }

    /// <summary>The pack's own card pool (`packDefinitionList[].personalityIds`), as rows.
    /// Falls back to the whole catalogue when the pool is missing or unknown.</summary>
    public List<PersonalityRow> PackPool(PackDefinitionRow? pack)
    {
        var all = _tables.Catalog?.personalityList ?? new List<PersonalityRow>();
        if (pack is null || pack.personalityIds.Count == 0) return all;
        var byId = all.ToDictionary(p => p.personalityId);
        var pool = pack.personalityIds
            .Where(byId.ContainsKey)
            .Select(id => byId[id])
            .ToList();
        return pool.Count > 0 ? pool : all;
    }

    /// <summary>The pack's label pool: its own pool restricted to cards that actually carry
    /// the label (a catalogue pack's pool already is the label set, so this is normally a
    /// no-op; it matters for the occasional pool member that is not label-tagged).</summary>
    public List<PersonalityRow> LabelPool(PackDefinitionRow? pack)
    {
        var pool = PackPool(pack);
        if (!HasLabel(pack)) return pool;
        var matched = pool.Where(p => MatchesLabel(pack!, p)).ToList();
        return matched.Count > 0 ? matched : pool;
    }

    /// <summary>
    /// Draws one personality from <paramref name="pool"/> with the printed cost weights.
    /// Duplicates are retried up to `PackDuplicateRetries` (the corpus never repeats a
    /// personality inside one pack); when the pool is exhausted the caller's fallback wins.
    /// </summary>
    public PersonalityRow? DrawPersonality(Rng rng, IReadOnlyList<PersonalityRow> pool, int grade,
        IReadOnlyCollection<int>? exclude = null)
    {
        if (pool.Count == 0) return null;
        var weights = TierWeights(grade);
        var retries = Math.Max(1, _tables.Dials.Map.PackDuplicateRetries);

        for (var attempt = 0; attempt < retries; attempt++)
        {
            var row = PickWeighted(rng, pool, weights);
            if (row is null) return null;
            if (exclude is null || !exclude.Contains(row.personalityId)) return row;
        }

        // Every retry landed on a used id: take the cheapest unused card of the pool by the
        // same weights, so the pack still respects the odds instead of repeating a card.
        var fresh = exclude is null
            ? pool
            : pool.Where(p => !exclude.Contains(p.personalityId)).ToList();
        if (fresh.Count == 0) return PickWeighted(rng, pool, weights);
        return PickWeighted(rng, fresh, weights);
    }

    private static PersonalityRow? PickWeighted(Rng rng, IReadOnlyList<PersonalityRow> pool,
        double[] tierWeights)
    {
        if (pool.Count == 0) return null;
        var weights = new double[pool.Count];
        for (var i = 0; i < pool.Count; i++)
            weights[i] = tierWeights[TierOf(pool[i].cost) - 1];
        var idx = rng.WeightedIndex(weights);
        return idx < 0 ? pool[0] : pool[idx];
    }

    /// <summary>
    /// Draws one E.G.O id: roll the tier from the per-grade table, then take an E.G.O of that
    /// tier from the pack's own pool. A pool that lacks the tier falls back through
    /// `tierFallbackOffsets` (0, -1, +1, -2, +2 …) before widening to the whole E.G.O
    /// catalogue, and finally to any unused E.G.O in the pool.
    /// </summary>
    public int DrawEgo(Rng rng, PackDefinitionRow? pack, int grade,
        IReadOnlyCollection<int>? exclude = null)
    {
        var pool = pack is { egoIds.Count: > 0 }
            ? pack.egoIds
            : _tables.Catalog?.egoIds ?? new List<int>();
        if (pool.Count == 0) return 20101;

        var tiers = EgoTierWeights(grade);
        var tierIdx = rng.WeightedIndex(tiers);
        var tier = tierIdx < 0 ? 1 : tierIdx + 1;

        foreach (var candidate in TierOrder(tier))
        {
            var ids = pool.Where(id => TierOfEgo(id) == candidate).ToList();
            if (ids.Count == 0) continue;
            var fresh = exclude is null ? ids : ids.Where(id => !exclude.Contains(id)).ToList();
            var from = fresh.Count > 0 ? fresh : ids;
            return from[rng.NextInt(from.Count)];
        }

        var any = exclude is null ? pool : pool.Where(id => !exclude.Contains(id)).ToList();
        var source = any.Count > 0 ? any : pool;
        return source[rng.NextInt(source.Count)];
    }

    /// <summary>The tier a drawn E.G.O ended up in (0 when the table does not know the id).</summary>
    public int TierOfEgo(int egoId) => _tables.EgoTier.TryGetValue(egoId, out var tier) ? tier : 0;

    private IEnumerable<int> TierOrder(int tier)
    {
        var offsets = _tables.Main?.pack.tierFallbackOffsets ?? new List<int>();
        if (offsets.Count == 0) offsets = new List<int> { 0, -1, 1, -2, 2, -3, 3, -4, 4, -5, 5 };
        var seen = new HashSet<int>();
        foreach (var offset in offsets)
        {
            var t = tier + offset;
            if (t < 1 || t > StaticBundle.EgoTierNames.Length) continue;
            if (seen.Add(t)) yield return t;
        }
    }
}
