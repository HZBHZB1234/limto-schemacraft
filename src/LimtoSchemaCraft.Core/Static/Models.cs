using System.Text.Json;
using System.Text.Json.Serialization;

namespace LimtoSchemaCraft.Static;

// Typed view of the schema-craft static tables. Field names mirror the game's JSON
// (camelCase) so the same serializer options work for tables and wire.

public sealed class ShapePair
{
    public int width;
    public int height;

    public ShapePair() { }
    public ShapePair(int w, int h) { width = w; height = h; }
    public int Area => width * height;
    public override string ToString() => $"{width}x{height}";
}

public sealed class ConceptWeight
{
    public string type = "";
    public int weight;
    public int? minRooms;
}

public sealed class SectionBandsCfg
{
    /// <summary>'shapes' arrives as [[w,h],...] which is not bindable to ShapePair, so the
    /// serializer skips it and <c>StaticBundle.ReadShapes</c> fills it in.</summary>
    [JsonIgnore] public List<ShapePair> shapes = new();
    public int minOverlap;
    public int maxMapWidth;
    public int maxMapHeight;
    public int nextSectionTries;
    public int mapAttempts;
    public int maxFailures;
    public List<ConceptWeight> concepts = new();
    public EliteCfg? elite;
    public List<string> fallbackRoomTypes = new();
}

public sealed class EliteCfg
{
    public int preferredMinDepth;
}

public sealed class MapCfg
{
    public int maxRetry;
    public List<string> steps = new();
    public SectionBandsCfg sectionBands = new();
}

public sealed class DiceCfg
{
    public string type = "";
    public List<int> faces = new();
    public int rollCountInSectionMax;
}

public sealed class PackCfg
{
    public string generatorType = "";
    public int maxGrade;
    public List<int> tierFallbackOffsets = new();
}

public sealed class UniversalShardCfg
{
    public int gainPerShard = 1;
}

public sealed class EgoCfg
{
    public int unownedLevel = 1;
    public List<string> gradeOrder = new();
}

public sealed class StartCfg
{
    public int minPersonalityCount;
    public int sync;
}

public sealed class HardshipTableCfg
{
    public List<double> hpPct = new();
    public List<double> dmgPct = new();
}

public sealed class RewardOptionRow
{
    public string type = "";
    public int? targetCount;
    public int? amount;
    public int? maxTargetSync;
    public Wire.WireRewardPack? pack;
}

public sealed class SectionBossRewardRow
{
    public int section;
    public int reserveRoll;
    public List<RewardOptionRow> optionList = new();
}

public sealed class SectionClearRewardRow
{
    public int section;
    public List<Wire.WireElement> rewardList = new();
}

public sealed class EliteEffectRow
{
    public string id = "";
    public string? nameKey;
    public string? descKey;
    public int minSegment;
    public int maxSegment;
    public List<EliteEffectTier>? tiers;
}

public sealed class EliteEffectTier
{
    public int segment;
    public int clashPower;
}

public sealed class FinalBossRow
{
    public string key = "";
    public string enemySetId = "";
    public bool isDefault;
    public List<string>? segmentSetIds;
}

public sealed class EventRow
{
    public int id;
    public string? illustId;
    public string kind = "";
    public int number;
    public int minSection;
    public int maxSection;

    /// <summary>Boss-event rows (`kind == "boss"`): which stage they gate.</summary>
    public int? bossStage;
    public List<string>? requiredBossClears;
    public int? requiresUnlockedStage;
    public List<EventOptionRow> optionList = new();
}

public sealed class EventOptionRow
{
    public int id;
    public string label = "";
    public string effect = "";
    public int? count;
    public int? candidates;
    public int? hardshipTier;

    /// <summary>Boss-event option payloads.</summary>
    public string? finalBossKey;
    public string? segmentBossKey;
    public int? segmentBossSegment;
    public string? segmentSetPoolKey;
    public int? segmentSetPoolSegment;
    public int? unlockStage;
    public List<string>? requiredBossClears;
    public int? grade;
    public int? sync;
    public int? amount;
    public int? ratio;
}

public sealed class TemptationRow
{
    public string type = "";
    public List<int> sections = new();
    public int maxPerSection;
    public int egoCount;
    public List<TemptationSlotRow> slotList = new();
}

public sealed class TemptationSlotRow
{
    public string kind = "";
    public int rollCost;
}

public sealed class RollPenaltyRow
{
    public int segment;
    public List<RollPenaltyPoolRow> pool = new();
}

public sealed class RollPenaltyPoolRow
{
    public string id = "";
    public int min;
    public int max;
    public bool bossOnly;
}

public sealed class SkipPenaltyRow
{
    public int id;
    public string kind = "";
    public int count;
    public int amount;
    public int weight;
}

public sealed class UiConfigCfg
{
    public string? entranceConditionTextKey;
}

public sealed class StartPersonalitySelectCfg
{
    public int autoSelectChanceId;
}

/// <summary>One row of `schema-craft.json` (the table has exactly one, `id == 1`).</summary>
public sealed class SchemaCraftRow
{
    public int id;
    public StartCfg start = new();
    public UniversalShardCfg universalShard = new();
    public EgoCfg ego = new();
    public DiceCfg dice = new();
    public PackCfg pack = new();
    public MapCfg map = new();
    public HardshipTableCfg hardshipTable = new();
    public List<SectionBossRewardRow> sectionBossRewardList = new();
    public List<SectionClearRewardRow> sectionClearRewardList = new();
    public List<RewardOptionRow> restOptionList = new();
    public List<RewardOptionRow> eliteRewardOptionList = new();
    public List<EliteEffectRow> eliteEffectList = new();
    public List<FinalBossRow> finalBossList = new();
    public List<EventRow> eventList = new();
    public List<TemptationRow> temptationList = new();
    public List<RollPenaltyRow> rollPenaltyList = new();
    public List<SkipPenaltyRow> skipPenaltyList = new();
    public List<int> sinnerIds = new();
    public UiConfigCfg? uiConfig;
    public StartPersonalitySelectCfg? startPersonalitySelect;
}

public sealed class PersonalityRow
{
    public int personalityId;
    public int cost;
    public List<string> keywords = new();
    public List<string> associations = new();
}

public sealed class EnemySetRow
{
    public string roomType = "";
    public List<int> sections = new();
    public List<string> enemySetIds = new();
}

public sealed class PackGradeRow
{
    public int grade;
    public int labelGuaranteeCount;
}

/// <summary>
/// One row of the `ego` table — only the tier name is needed. A pack's E.G.O cards are
/// drawn as "tier first, then an E.G.O of that tier from the pack's own pool", so the pack
/// draw needs `ZAYIN/TETH/HE/WAW/ALEPH` per E.G.O id.
/// </summary>
public sealed class EgoRow
{
    public int id;
    public string? egoType;
}public sealed class PackDefinitionRow
{
    public int id;
    public string labelKind = "";
    public string? desc;
    public string labelCode = "";
    public List<PackGradeRow> gradeList = new();

    /// <summary>
    /// The pack's own card pool. This is what `PACK_COST_WEIGHTED` draws from: pack 101 is the
    /// Combustion pack and lists exactly its 29 personalities / 23 EGOs. Drawing from the whole
    /// catalog instead (what the first implementation did) still matched the label but changed
    /// what a pack actually contains.
    /// </summary>
    public List<int> personalityIds = new();
    public List<int> egoIds = new();
}

public sealed class CatalogRow
{
    public int id;
    public List<int> egoIds = new();
    public List<int> baseEgoIds = new();
    public List<int> ownershipCheckEgoIds = new();
    public List<PersonalityRow> personalityList = new();
    public List<EnemySetRow> enemySetList = new();
    public List<PackDefinitionRow> packDefinitionList = new();
}

public sealed class SynergyEnd
{
    public int? personalityId;
    public int? egoId;
    public string? code;
    public string? codeKind;
    public List<int>? memberIds;
}

public sealed class SynergyLink
{
    public int strength;
    public string? mode;
    public bool mutual;
    public SynergyEnd? a;
    public SynergyEnd? b;
}

/// <summary>One synergy set per row: `{ id: "full-stop-office", nameKey, links[] }`.
/// The id is a string, not an int — verified against the shipped table.</summary>
public sealed class SynergyRow
{
    public string id = "";
    public string? nameKey;
    public List<SynergyLink> links = new();
}

internal static class TableJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}
