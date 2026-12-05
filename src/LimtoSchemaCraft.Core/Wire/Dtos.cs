using System.Text.Json;
using System.Text.Json.Serialization;

namespace LimtoSchemaCraft.Wire;

/// <summary>
/// One and only serializer configuration for this plugin's traffic.
///
/// `IncludeFields` because the field names ARE the wire contract and naming them in
/// camelCase directly (the host does the same) removes any chance of a naming policy
/// silently renaming one.
///
/// `WhenWritingNull` — not the host's default — because the real server OMITS absent
/// keys rather than sending nulls: a PACK_OFFER pending carries no `cards`/`giftIds`,
/// a START room carries no `enemySetId`/`packGrade`, and `{ "type": "SKIP" }` carries
/// no `amount`. Verified against every captured sample in docs/WIRE-CONTRACT.md.
/// </summary>
public static class LimtoJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Real wire keeps isWin/isGiveUp/isOwned as real booleans, never "True".
        PropertyNamingPolicy = null,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

// ─────────────────────────────────────────────────────────────────────────────
// Envelope
// ─────────────────────────────────────────────────────────────────────────────

public sealed class WireServerInfo
{
    public string version = "product";
}

/// <summary>The six-key envelope every Limto response carries (same shape as the mirror
/// dungeon endpoints). `updated`/`synchronized` are omitted when null.</summary>
public sealed class WireEnvelope<T>
{
    public WireServerInfo serverInfo = new();
    public string state = "ok";
    public object? updated;
    public T result = default!;
    public object? synchronized;
    public long packetId = 67;
}

/// <summary>The ambient `updated` block the real server sends on Limto responses.
/// Kept minimal on purpose: the client merges it, and inventing fields here would be a
/// fabricated account delta.</summary>
public sealed class WireUpdated
{
    public bool isInitialized;
    public List<object>? chanceList;
    public List<object>? mailList;
    public List<object>? missionList;
    public bool isResetMirrorDungeon;
}

public sealed class WireSynchronized
{
    public long version = 1132;
    public List<object>? noticeList;
    public List<object>? mailContentList;
}

// ─────────────────────────────────────────────────────────────────────────────
// Shared wire primitives
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Reward/effect element: `{"type":"ITEM","id":20051,"num":34}`. `tags` is
/// omitted when absent (the real server omits it for Limto rewards).</summary>
public sealed class WireElement
{
    public string type = "";
    public int id;
    public int num;
    public List<string>? tags;
}

public sealed class WireDanteAbilityUsedLog
{
    public int abilityId;
    public int count;
}

public sealed class WireAbnormalityUnlock
{
    public int id;
    public int k;
    public List<int>? s;
    public List<int>? p;
    public List<WirePartResist>? ps;
}

public sealed class WirePartResist
{
    public int id;
    public List<int>? atrr;
    public List<int>? atkr;
}

// ─────────────────────────────────────────────────────────────────────────────
// Map / vision / run (server → client)
// ─────────────────────────────────────────────────────────────────────────────

public sealed class WireRoom
{
    public int id;
    public int section;
    public int x;
    public int y;
    public string type = "";
    public string? enemySetId;
    public int? packGrade;
}

public sealed class WireRoomLink
{
    public int a;
    public int b;
}

public sealed class WireEliteEffect
{
    public string id = "";
    public int section;
}

/// <summary>A section's rectangle on the map canvas. The client uses it for the band
/// frame; `concept` is optional on the real wire (39% of captured maps omit it).</summary>
public sealed class WireSectionArea
{
    public int x;
    public int y;
    public int width;
    public int height;
    public string? concept;
}

public sealed class WireMap
{
    public List<WireRoom> rooms = new();
    public List<WireRoomLink> links = new();
    public int startRoomId;
    public List<int> sectionBossRoomIds = new();
    public List<WireSectionArea>? sectionAreas;
}

public sealed class WireRoomPack
{
    public int packId;
    public int grade;
    public int personalityCards;
    public int personalityKeep;
    public int egoCards;
    public int egoKeep;
}

public sealed class WireVisionRoom
{
    public int roomId;
    public List<WireRoomPack> packs = new();
}

public sealed class WireVision
{
    public List<WireVisionRoom> rooms = new();
}

public sealed class WireLastRoll
{
    public int value;
    public List<int> reachableRoomIds = new();
}

public sealed class WireEgoSlot
{
    public int egoId;
    public int level;
}

public sealed class WireSinnerSlot
{
    public int sinnerId;
    public int personalityId;
    public int sync;
    public bool? isOwned;
    public int mp;
    public int shard;
    public int shardInSync;
    /// <summary>Omitted when empty: the real wire sends no `egos` key at all for a sinner
    /// who owns none (verified: 0 of 3 872 StartLimtoChess sinner objects carry it).</summary>
    public List<WireEgoSlot>? egos;
    public int order;
}

public sealed class WirePackCard
{
    public string cardType = "";
    public int id;
    public int? sinnerId;
    public int? sync;
}

public sealed class WirePackLabel
{
    public int packId;
    public int grade;
}

/// <summary>The draw that produced a PACK's cards. `cardSync` is a wire-only field the
/// decompiled DTO lacks (8 of 10 088 PACK samples carry it), so it is nullable.</summary>
public sealed class WirePackDraw
{
    public int packIndex;
    public int personalityCards;
    public int personalityKeep;
    public int egoCards;
    public int egoKeep;
    public int? cardSync;
}

public sealed class WirePackCardSlot
{
    public string kind = "";
    public bool? isRerolled;
    public bool? isNoCandidate;
}

public sealed class WireRewardPack
{
    public string kind = "";
    public int minGrade;
    public int maxGrade;
}

public sealed class WireRewardOption
{
    public string type = "";
    public int? targetCount;
    public int? amount;
    public int? maxTargetSync;
    public List<WirePackCard>? cards;
    public WireRewardPack? pack;
}

public sealed class WireHardship
{
    public int? eventId;
    public string? axis;
    public double? percent;
}

public sealed class WireSkipPenaltyPreview
{
    public string kind = "";
    public int? count;
    public int? amount;
    public List<int>? targetSinnerIds;
}

public sealed class WireEventOptionView
{
    public string? blockReason;
    public List<string>? missingBossKeys;
    public WireHardship? hardship;
    public WireSkipPenaltyPreview? skipPenalty;
}

public sealed class WireEventPick
{
    public int? optionIndex;
    public string? kind;
    public List<int>? ids;
    public List<string>? keys;
    public string? keyword;
    public List<int>? pickedIds;
}

/// <summary>
/// `state.pending`. Only the fields that belong to the current `kind` are non-null —
/// the real wire relies on absent keys, so every kind-specific field is nullable here.
/// </summary>
public sealed class WirePendingChoice
{
    public string kind = "";
    public int roomId;
    public int? selectCount;
    public int? egoSelectCount;
    public WirePackLabel? packLabel;
    public List<WirePackCard>? cards;
    public List<WireRoomPack>? roomPacks;
    public List<int>? offerIndexes;
    public List<int>? shownIndexes;
    public List<int>? slotRerollCounts;
    public List<WirePackCardSlot>? cardSlots;
    public List<int>? giftIds;
    public List<WireRewardOption>? rewardOptions;
    public int? universalShardUseCount;
    public int? eventId;
    public List<WireEventOptionView>? eventOptions;
    public WireEventPick? eventPick;

    // Present on the wire but absent from the decompiled DTO — see WIRE-CONTRACT §2.3.
    public WirePackDraw? packDraw;
    public int? cardSlotRerollCost;
    public List<WirePackCard>? rerolledOutCards;
}

/// <summary>
/// The outcome payload several ops return *beside* `state`:
/// `{"cards":[],"rosterDrops":[],"shardSyncUps":[],"swaps":[],"syncUps":[]}`. Emitted by
/// SelectLimtoChessChoice, SelectLimtoChessSectionBossReward, SelectLimtoChessTemptation and
/// UseLimtoChessUniversalShard. All five lists are always present, empty when nothing
/// happened — verified on every captured sample.
/// </summary>
public sealed class WireChoiceOutcome
{
    public List<WireOutcomeCard> cards = new();
    public List<WireRosterDrop> rosterDrops = new();
    public List<WireShardSyncUp> shardSyncUps = new();
    public List<WireSwap> swaps = new();
    public List<WireSyncUpRecord> syncUps = new();
}

public sealed class WireOutcomeCard
{
    public string cardType = "";
    public int id;
    public int? sinnerId;
    public int? sync;
    public string? outcome;
    public int? baseEgoId;
    public int? refundShard;
}

public sealed class WireRosterDrop
{
    public int sinnerId;
    public int personalityId;
    public int sync;
    public int refundShard;
}

public sealed class WireShardSyncUp
{
    public int sinnerId;
    public int count;
    public int universalShard;
}

public sealed class WireSwap
{
    public int sinnerId;
    public int? fromPersonalityId;
    public int? fromSync;
    public int personalityId;
    public int sync;
    public int refundShard;
}

public sealed class WireSyncUpRecord
{
    public int sinnerId;
    public int fromSync;
    public int toSync;
}

public sealed class WireTemptationSlot
{
    public string kind = "";
    public int rollCost;
    public List<WirePackCard>? cards;
}

public sealed class WireTemptation
{
    public int roomId;
    public string type = "";
    public List<WireTemptationSlot> slots = new();
    public int? mpChange;
}

public sealed class WireCurrentBattle
{
    public int roomId;
    public string roomType = "";
    public List<WireEliteEffect>? eliteEffects;

    /// <summary>Only sent once the battle has been retried (absent on every fresh
    /// `currentBattle`, present on all 485 captured retried ones).</summary>
    public int? retryCount;
}

public sealed class WireGiftSlot
{
    public int giftId;
    public int enhance;
}

public sealed class WireChoicePenalty
{
    public int eventId;
    public string kind = "";
    public int? count;
    public int? amount;
    public bool? isConsumed;
    public List<int>? targetSinnerIds;
    public int? targetSeed;
}

public sealed class WireRollPenalty
{
    public int section;
    public string id = "";
    public int value;
}

public sealed class WireBossChoice
{
    public int eventId;
}

public sealed class WireBossClear
{
    public string bossKey = "";
    public int count;
    public string? state;
}

public sealed class WireSectionBossOverride
{
    public int section;
    public string bossKey = "";
}

/// <summary>`state.stats`. `rollCount` is always present; the other three appear only once
/// the client has reported them (absent from ~73% of captured states), so nullable.</summary>
public sealed class WireRunStats
{
    public int rollCount;
    public int? danteAbilityUseCount;
    public int? retryCount;
    public int? startMaxCost;
}

public static class LimtoRunStatus
{
    public const int None = 0;
    public const int Explore = 1;
    public const int MoveSelect = 2;
    public const int InBattle = 3;
    public const int Choice = 4;
    public const int EndClear = 5;
    public const int EndFail = 6;
    public const int EndGiveUp = 7;
}

public static class LimtoRoomType
{
    public const string Start = "START";
    public const string Normal = "NORMAL";
    public const string Elite = "ELITE";
    public const string Rest = "REST";
    public const string Temptation = "TEMPTATION";
    public const string SectionBoss = "SECTION_BOSS";
    public const string FinalBoss = "FINAL_BOSS";
    public const string Empty = "EMPTY";
    public const string Event = "EVENT";
}

public static class LimtoChoiceKind
{
    public const string Pack = "PACK";
    public const string Rest = "REST";
    public const string PackOffer = "PACK_OFFER";
    public const string SectionBossReward = "SECTION_BOSS_REWARD";
    public const string EliteReward = "ELITE_REWARD";
    public const string Event = "EVENT";
}

/// <summary>
/// `state.pending.eventOptions[].blockReason`: why an option cannot be taken. Both values are
/// observed on the wire (LOCKED 107x, NOT_ENOUGH_REROLL 25x).
/// </summary>
public static class BlockReason
{
    public const string Locked = "LOCKED";
    public const string NotEnoughReroll = "NOT_ENOUGH_REROLL";
}

public static class LimtoCardType
{
    public const string Personality = "PERSONALITY";
    public const string Ego = "EGO";
}

public static class LimtoRewardOptionType
{
    public const string MpRecover = "MP_RECOVER";
    public const string RerollChance = "REROLL_CHANCE";
    public const string SyncUp = "SYNC_UP";
    public const string FreeRoll = "FREE_ROLL";
    public const string GiftEnhance = "GIFT_ENHANCE";
    public const string ChangePersonality = "CHANGE_PERSONALITY";
    public const string NewPersonality = "NEW_PERSONALITY";
    public const string Shard = "SHARD";
    public const string UniversalShard = "UNIVERSAL_SHARD";
    public const string Skip = "SKIP";
}

/// <summary>The authoritative run state as sent to the client. Optional members stay
/// null until the run reaches the phase that owns them, mirroring the captured wire
/// (a fresh run has no `pending`, no `currentBattle`, no `lastRoll`).</summary>
public sealed class WireRunStateView
{
    public int? clientSeed;
    public int status;
    public bool? endedByWeeklyReset;
    public int seq;
    public int section;
    public int currentRoomId;
    public List<int> visitedRoomIds = new();
    public int rollCountInSection;
    public int reserveRoll;
    public int reserveRollUsedInSection;
    public WireLastRoll? lastRoll;
    public int? rerollChance;
    public int? rerollCountInBattle;
    public int? normalWinCount;
    public int? eliteWinCount;
    public int? bossWinCount;
    public int? universalShard;
    public bool? isAutoSelect;
    public List<WireSinnerSlot> sinners = new();
    public WirePendingChoice? pending;
    public WireCurrentBattle? currentBattle;
    public WireTemptation? temptation;
    public List<WireGiftSlot> gifts = new();
    public List<WireHardship> hardships = new();
    public List<WireRollPenalty>? rollPenalties;
    public string? finalBossKey;
    public WireBossChoice? bossChoice;
    public List<WireBossClear> bossClearsAtStart = new();
    public int? bossStageUnlocked;
    public bool? bossDeclined;
    public List<WireSectionBossOverride> sectionBossOverrides = new();
    public string? sectionSetPoolKey;
    public int? sectionSetPoolSection;
    public int? sectionRerollChance;
    public WireRunStats? stats;
    public string startDate = "";
}

public sealed class WireRunInfo
{
    public WireMap? map;
    public WireRunStateView? state;
    public WireVision? vision;
}

// ─────────────────────────────────────────────────────────────────────────────
// Meta data carried alongside a run
// ─────────────────────────────────────────────────────────────────────────────

public sealed class WireStartPersonalitySelect
{
    public int manualBudget;
    public int manualMaxCount;
    public int manualTopCost;
    public int manualTopCostMaxCount;
    public int autoBudget;
    public int autoMaxCount;
}

public sealed class WireAutoSelectDeck
{
    public int deckId;
    public List<int> personalityIds = new();
    public string rolledAt = "";
}

public sealed class WireAutoSelectPreview
{
    public List<int> personalityIds = new();
    public List<WireAutoSelectDeck> decks = new();
}

public sealed class WireRecordData
{
    public int playCount;
    public int clearCount;
    public int bestSection;
}

public sealed class WireDamageSummary
{
    public int personalityId;
    public int battleCount;
    public int dealtDamage;
    public int takenDamage;
    public int egoDamage;
    public int killCount;
    public int clashWinCount;
    public int clashCount;
}

public sealed class WirePackSummary
{
    public int packId;
    public int grade;
    public int personalityCount;
    public int egoCount;
}

public sealed class WireReplaceHistory
{
    public int sinnerId;
    public string cardType = "";
    public int fromId;
    public int toId;
}

public sealed class WirePackStats
{
    public int joinCount;
    public int replaceCount;
    public int egoEquipCount;
    public int egoReplaceCount;
    public int universalShardGained;
    public int rerollChanceSpent;
}

public sealed class WirePassExp
{
    public int battleExp;
    public int bonusExp;
    public int acquiredExp;
    public int weeklyExp;
    public int weeklyLimit;
}

public sealed class WireRewardPreview
{
    public List<WireElement> rewardList = new();
    public WirePassExp? passExp;
}
