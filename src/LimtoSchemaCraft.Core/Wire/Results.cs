namespace LimtoSchemaCraft.Wire;

// `result` payloads, one per endpoint. Serialized with LimtoJson.Options, so a null member
// is omitted — e.g. GetInfoResult.run is absent when no run is in progress, exactly as the
// real server behaves.

public sealed class WireGetInfoResult
{
    public WireRunInfo? run;
    public WireRecordData record = new();
    public WireStartPersonalitySelect startPersonalitySelect = new();
    public WireAutoSelectPreview autoSelectPreview = new();
    public int autoSelectChanceLeft;
    public int autoSelectBonusCount;
    public List<WireBossClear> bossClearList = new();
}

public sealed class WireRollAutoSelectResult
{
    public WireAutoSelectPreview autoSelectPreview = new();
    public int autoSelectChanceLeft;
    public int autoSelectBonusCount;
}

public sealed class WireStartResult
{
    public WireRunInfo? run;
}

/// <summary>A roll answers with `{state, revealedRooms}` only — no `map`/`vision` (9 488/9 488
/// captured samples). The newly revealed rooms travel in `revealedRooms`.</summary>
public sealed class WireRollDiceResult
{
    public List<WireVisionRoom> revealedRooms = new();
    public WireRunStateView? state;
}

/// <summary>A move answers with `{state}` only (9 160/9 160 samples).</summary>
public sealed class WireMoveResult
{
    public WireRunStateView? state;
}

public sealed class WireEndBattleResult
{
    public WireRunStateView? state;

    /// <summary>Abnormality observation unlocks the client reported, echoed back once the
    /// battle that produced them is settled. Absent when the battle unlocked none — the real
    /// server omits the key on 80% of samples.</summary>
    public List<WireAbnormalityUnlock>? abnormalityLogs;
}

public sealed class WireChoiceResult
{
    public WireRunStateView? state;
    public WireMap? map;
    public WireVision? vision;
    public WireChoiceOutcome? result;
}

/// <summary>`SelectLimtoChessSectionBossReward`, `SelectLimtoChessTemptation` and
/// `UseLimtoChessUniversalShard` answer with `{state, result}` only — no map/vision.</summary>
public sealed class WireOutcomeResult
{
    public WireRunStateView? state;
    public WireChoiceOutcome? result;
}

public sealed class WireReportResult
{
    public List<WireDamageSummary> damageList = new();
    public List<WirePackSummary> packList = new();
    public List<WireReplaceHistory> replaceHistoryList = new();
    public int completionStage;
    public List<int> completionMaxSyncSinnerIds = new();
    public List<int> completionEgoCompleteSinnerIds = new();
    public string? completionSingleKeyword;
    public int completionSingleKeywordCount;
    public WirePackStats packStats = new();
    public WireRewardPreview rewardPreview = new();
}

public sealed class WireAcquireResult
{
    public int status;
    public int reachedSection;
    public List<WireElement> rewardList = new();
    public WireRecordData record = new();
    public WirePassExp passExp = new();
    public int autoSelectBonusCount;
}
