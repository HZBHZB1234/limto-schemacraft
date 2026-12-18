namespace LimtoSchemaCraft.Static;

/// <summary>
/// `schema-craft-dials.json` — the game's own tuning sheet, and the closest thing to a
/// specification of the mode that exists on the client. The generator steps named by
/// `schema-craft.json` (`LAYOUT_SECTION_BANDS`, `ROOM_CONTENTS`, `PACK_COST_WEIGHTED`,
/// `UNIFORM_FACES`) have no code in the client binary, but every number they would have
/// used is here: room rules per section, pack grade weights, pack card mixes, reward
/// amounts, roll economy. Driving logic from this sheet is what turns "calibrated guess"
/// into "table-driven".
///
/// Field names are the sheet's own PascalCase identifiers, so a diff against the shipped
/// JSON reads directly.
/// </summary>
public sealed class DialsBundle
{
    public MapLogicDials? LimtoMapLogic;
    public ScenarioDials? LimtoScenarioDials;
    public RewardDials? LimtoRewardDials;
    public PackDials? LimtoPackDials;
    public MapDials? LimtoMapDials;
    public EventDials? LimtoEventDials;
    public ChoicePenaltyDials? LimtoChoicePenaltyDials;
    public CatalogDials? LimtoCatalog;

    public MapLogicDials Roll => LimtoMapLogic ?? new MapLogicDials();
    public ScenarioDials Scenario => LimtoScenarioDials ?? new ScenarioDials();
    public RewardDials Reward => LimtoRewardDials ?? new RewardDials();
    public PackDials Pack => LimtoPackDials ?? new PackDials();
    public MapDials Map => LimtoMapDials ?? new MapDials();
    public EventDials Events => LimtoEventDials ?? new EventDials();
    public ChoicePenaltyDials Penalty => LimtoChoicePenaltyDials ?? new ChoicePenaltyDials();
}

/// <summary>`LimtoMapLogic`: the roll economy. `FreeRollsPerSegment = 5` independently
/// confirmed by the corpus (every appended `rollPenalty` is the 6th-or-later roll of its
/// section, counting used reserve rolls as free).</summary>
public sealed class MapLogicDials
{
    public int FreeRollsPerSegment = 5;
    public int EliteConversionOverRoll;
    public bool RollPenaltyPoolNoRepeat = true;
    public string RollPenaltyTarget = "AllBattles";
}

/// <summary>Roster / pack / level defaults. `PackKeepNormal` and `PackKeepElite` are the
/// `selectCount` of a PACK choice — the corpus shows exactly {2, 3}, which is these two.</summary>
public sealed class ScenarioDials
{
    public int StartBudget = 6;
    public int AutoFormationBudget = 10;
    public int StartRosterSize = 4;
    public List<int> RosterCapBySegment = new() { 5, 7, 9, 12, 12 };
    public bool RosterCapEnabled = true;
    public double RosterReplaceRefundRate = 0.6;
    public int SegmentCount = 5;
    public int MaxGifts = 4;
    public bool EgoGiftsEnabled;
    public int MaxSync = 4;
    public int UnownedSyncCap = 3;
    public List<int> FragmentCostBySync = new() { 2, 3, 3 };
    public bool GenericRestEnabled = true;
    public int GenericSyncAmount = 1;
    public int GenericPerFragment = 2;
    public int GenericMaxTargetSync = 3;
    public int RerollPerWin = 1;
    public int RestRerollBonus = 2;
    public int PackSize = 5;
    public int PackSizeElite = 7;
    public int PackKeepNormal = 2;
    public int PackKeepElite = 3;
    public int RoomPackListSize = 6;
    public int PackChoiceCount = 3;
    public int MentalMin = -45;
    public int MentalMax = 45;
    public int AutoFormationRollsPerDay = 3;
    public int AutoFormationDeckMax = 3;
    public bool AutoFormationDeckPickUsesRoll;
    public bool AutoFormationDeckOverlay;
    public bool AutoFormationDecksPersist;
    public List<int> AutoFormationBonusByClearedSegment = new() { 0, 2, 2, 3, 3, 3 };
    public int AutoFormationBonusFirstBossEntered = 1;
    public int AutoFormationBonusMax = 3;
    public int StartLevel = 35;
    public int LevelPerNormalWin = 1;
    public int LevelPerEliteWin = 2;
    public int LevelPerBossWin = 2;
    public int CompletionStage1Count = 8;
    public int CompletionStage2EgoTier4 = 3;
    public int MaxSortieCap = 8;
    public int StartSortieCap = 5;
    public int SortieCapPerSegment = 1;
}

/// <summary>`LimtoRewardDials`: the fixed reward amounts the wire shows verbatim —
/// REST reroll `amount: 2`, REST free roll `amount: 1`, elite swap offers of 3 cards,
/// elite shard `amount: 3`, section-boss reroll `amount: 3`.</summary>
public sealed class RewardDials
{
    public int SmallSyncCap = 3;
    public int RestFullSyncSegment = 4;
    public int RestFreeRolls = 1;
    public int EliteSwapChoices = 3;
    public bool EliteSwapExcludeLcb = true;
    public bool EliteSwapMinCurrentRank = true;
    public bool EliteSwapMinCurrentCost = true;
    public int EliteSwapMaxCostStep = 1;
    public int EliteKeywordSync = 3;
    public int GiftEnhanceMax = 2;
    public int EgoCompleteTier = 4;
    public int EliteFragmentAmount = 3;
    public int BossRerollAmount = 3;
    public int LastBossGenericFragments = 6;
    public int LastBossSyncAmount = 2;
    public int LastBossSyncTargetMax = 3;
    public int LastBossGiftEnhancePicks = 2;
    public int MaxGiftTierNormal = 4;
    public int GiftChoices = 4;
    public List<int> TemptCostMinBySegment = new() { 3, 4, 5, 5, 5 };
    public List<int> TemptCostMaxBySegment = new() { 3, 4, 6, 6, 6 };
    public int TemptOriginalSync = 2;
    public int SingleKeywordRecordCount = 6;
    public List<string> KeywordPoolTieOrder = new();
    public bool ConfirmUnclaimed = true;
}

/// <summary>`LimtoPackDials`: the (personalityCards, personalityKeep, egoCards, egoKeep)
/// mixes. The corpus' `packDraw` values are exactly these rows — no ceil() heuristic.</summary>
public sealed class PackDials
{
    public List<List<double>> ValueByGrade = new();

    /// <summary>
    /// `CostAppearanceMultiplier` — the second factor of the printed cost table:
    /// `ValueByGrade[grade-1][tier-1] * CostAppearanceMultiplier[tier-1]`, normalised
    /// (`LimtoPackLogic.ValueWeights`). Higher costs are rarer by this factor.
    /// </summary>
    public List<double> CostAppearanceMultiplier = new() { 1.0, 0.833, 0.66, 0.333, 0.166, 0.125 };

    public List<List<int>> MixNormal = new();
    public List<List<int>> MixElite = new();
    public List<List<double>> MixWeightsNormalBySegment = new();
    public List<List<double>> MixWeightsEliteBySegment = new();
    public List<List<int>> MixSinnerNormal = new();
    public List<List<int>> MixSinnerElite = new();
    public List<int> EgoGradeByCostColumn = new();
    public List<double> EgoGradeAppearanceMultiplier = new();
    public List<List<double>> EgoGradeOverrideByGrade = new();
    public double LabelShare = 0.7;
    public int LabelGuarantee = 3;

    /// <summary>Affiliation packs promise fewer label cards than keyword packs
    /// (`AffiliationLabelGuaranteeByGrade` = 1 for every grade).</summary>
    public List<int> AffiliationLabelGuaranteeByGrade = new() { 1, 1, 1, 1, 1, 1 };

    public double LabelShareRest = 0.3;
    public double LabelFitShare = 0.45;
    public double LabelShareRerollMin = 0.45;
    public int SwapCostBase = 1;
    public int SwapCostStep = 1;
    public int SwapCostEvery = 3;
    public bool CardRerollEnabled = true;
    public List<List<double>> CardSyncCurve = new();
    public List<int> FragmentsByCardSync = new() { 1, 2, 3 };
    public int MaxEgoTier = 5;
}

/// <summary>`LimtoMapDials`: the room-rule list and the pack-grade weights per segment.</summary>
public sealed class MapDials
{
    public int MinStepsToBossRest = 4;
    public List<List<int>> GradeWeightsBySegment = new();
    public List<List<int>> GradeWeightsNormalBySegment = new();
    public double AffiliationPackChance = 0.2;
    public double SinnerPackChance = 0.05;
    public int PackDuplicateRetries = 8;
    public double DeckKeywordChance = 0.6;
    public bool BonusEnabled;
    public double BonusChance = 0.3;
    public List<int> BonusWeights = new();
    public bool DangerStarsEnabled = true;
    public List<int> DangerBaseStars = new() { 1, 2, 3 };
    public int DangerLevelUp = 2;
    public int DangerLevelDown = -3;
    public List<SectionRule> SectionRules = new();
}

/// <summary>One entry of `LimtoMapDials.SectionRules`, e.g.
/// `{"type":"ELITE","sections":[2,5],"count":1,"chance":0.35,
///   "conditions":[{"type":"ROOM_COUNT_MIN","value":7}]}`.</summary>
public sealed class SectionRule
{
    public string id = "";
    public string type = "";
    public List<int>? sections;

    /// <summary>`count` is a scalar for ELITE/EVENT/TEMPTATION rules but the range
    /// `[min,max]` for ROOMS, so it is read through a converter that accepts both.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FlexibleIntListConverter))]
    public List<int>? count;

    /// <summary>How many rooms this rule wants; for a `[min,max]` range the minimum.</summary>
    public int CountValue => count is { Count: > 0 } c ? c[0] : 0;
    public double? chance;
    public List<double>? sectionChances;
    public List<int>? total;
    public List<SectionCondition>? conditions;
    public int? stage;
    public bool? force;
    public int? keepNormal;
    public string? when;
    public List<PlacementRule>? placement;

    public bool AppliesTo(int section) =>
        sections is { Count: 2 } && section >= sections[0] && section <= sections[1];

    /// <summary>Per-section chance: an explicit `chance`, or the `sectionChances` slot.</summary>
    public double ChanceFor(int section)
    {
        if (chance is { } c) return c;
        if (sectionChances is { Count: > 0 } list && AppliesTo(section))
        {
            var idx = section - sections![0];
            if (idx >= 0 && idx < list.Count) return list[idx];
        }
        return 1.0;
    }
}

public sealed class SectionCondition
{
    public string type = "";
    public int? value;
    public List<string>? keys;
}

public sealed class PlacementRule
{
    public string mode = "";
    public string? near;
    public List<int>? distance;
    public bool? outsideBand;
    public List<string>? types;
    public List<string>? prefer;
}

/// <summary>`LimtoEventDials`: `HardshipModel: TwoAxis` is why every event option's
/// hardship is `{axis: hp|dmg, percent}`.</summary>
public sealed class EventDials
{
    public bool EventPreviewKey;
    public bool EventPreviewApplies;
    public string BossChoicePolicy = "HideAfterLock";
    public bool BossClearsFromRunStart = true;
    public bool SkipSameBoss = true;
    public bool HideClearedBossEvents;
    public string HardshipModel = "TwoAxis";
    public bool EventRerollExpiresAtSegmentEnd;
    public int RerollToGenericRatio = 2;
}

/// <summary>
/// `LimtoCatalog`: the cost dials the client's <c>LimtoCatalog.AssignValueTiers</c> /
/// <c>TableCost</c> use to price a personality. Official rows carry their cost in
/// `schema-craft-catalog.json`; modded (custom) personalities are absent from that table,
/// so the server reproduces the same formula from this group. Defaults are the shipped
/// values, used when `schema-craft-dials.json` is missing.
/// </summary>
public sealed class CatalogDials
{
    public List<int> SeasonStartDates = new()
    {
        20230227, 20230601, 20231116, 20240328, 20241010, 20250515, 20251231, 20260917,
    };
    public List<int> CostBySeasonRank3 = new() { 3, 3, 3, 4, 4, 4, 5, 6 };
    public List<int> CostDeltaByRank = new() { -2, -1, 0 };
    public int RegularCostDelta = -1;
    public int MinCost = 0;
    public int MaxCost = 6;
    public int LcbCost = 0;
}

/// <summary>`LimtoChoicePenaltyDials.PenaltyEnabled = false` in the shipped sheet: choice
/// penalties are never applied, so nothing should be recorded for them.</summary>
public sealed class ChoicePenaltyDials
{
    public bool Enabled = true;
    public bool PenaltyEnabled;
    public bool ShowInRoomInfo = true;
}

/// <summary>
/// Accepts either a scalar (`"count": 1`) or a range (`"count": [6, 8]`) for a dial field that
/// the sheet uses both ways.
/// </summary>
public sealed class FlexibleIntListConverter : System.Text.Json.Serialization.JsonConverter<List<int>?>
{
    public override List<int>? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case System.Text.Json.JsonTokenType.Null:
                return null;
            case System.Text.Json.JsonTokenType.Number:
                return new List<int> { reader.GetInt32() };
            case System.Text.Json.JsonTokenType.StartArray:
            {
                var list = new List<int>();
                while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
                {
                    if (reader.TokenType == System.Text.Json.JsonTokenType.Number)
                        list.Add(reader.GetInt32());
                }
                return list;
            }
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, List<int>? value,
        System.Text.Json.JsonSerializerOptions options)
    {
        if (value is null) { writer.WriteNullValue(); return; }
        writer.WriteStartArray();
        foreach (var item in value) writer.WriteNumberValue(item);
        writer.WriteEndArray();
    }
}
