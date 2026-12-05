namespace LimtoSchemaCraft.Wire;

// Request bodies. Field names are the wire contract: these are deserialized straight out
// of `parameters` with LimtoJson.Options (IncludeFields, case sensitive).

public sealed class ReqGetInfo
{
    public int runningId;
}

public sealed class ReqRollAutoSelect
{
    public int runningId;
}

public sealed class ReqStart
{
    public int runningId;
    public List<int>? startPersonalityIds;
    public bool isAutoSelect;
    public int deckId;
}

public sealed class ReqRollDice
{
    public int runningId;
    public int seq;
}

public sealed class ReqMove
{
    public int runningId;
    public int seq;
    public int roomId;
}

public sealed class ReqMpReport
{
    public int sinnerId;
    public int mp;
}

public sealed class ReqDamageReport
{
    public int personalityId;
    public int dealtDamage;
    public int takenDamage;
    public int egoDamage;
    public int killCount;
    public int clashWinCount;
    public int clashCount;
}

public sealed class ReqFormationOrder
{
    public int sinnerId;
    public int order;
}

public sealed class ReqEndBattle
{
    public int runningId;
    public int seq;
    public bool isWin;
    public List<ReqMpReport>? mpList;
    public List<ReqDamageReport>? damageList;
    public List<ReqFormationOrder>? formationOrder;
    public int retryCount;
    public bool isGiveUp;
    public List<WireDanteAbilityUsedLog>? danteAbilityUsageLogs;
    public List<WireAbnormalityUnlock>? abnormalityLogs;
}

public sealed class ReqSelectChoice
{
    public int runningId;
    public int seq;
    public string? kind;
    public List<int>? selectedIndexes;
    public List<int>? shardIndexes;
    public List<int>? targetSinnerIds;
    public List<int>? targetGiftIds;
    public int? cardIndex;
    public List<int>? rosterDropSinnerIds;
}

public sealed class ReqSelectSectionBossReward
{
    public int runningId;
    public int seq;
    public int giftIndex;
    public int optionIndex;
    public List<int>? targetGiftIds;
    public List<int>? targetSinnerIds;
    public int? cardIndex;
    public List<int>? rosterDropSinnerIds;
    public int? packSinnerId;
}

public sealed class ReqSelectTemptation
{
    public int runningId;
    public int seq;
    public bool isAccept;
    public int slotIndex;
    public bool isEgoOverwrite;
    public List<int>? rosterDropSinnerIds;
}

public sealed class ReqUseUniversalShard
{
    public int runningId;
    public int seq;
    public int targetSinnerId;
}

public sealed class ReqRerollPack
{
    public int runningId;
    public int seq;
    public int index;
}

public sealed class ReqRerollPackCard
{
    public int runningId;
    public int seq;
    public int cardIndex;

    /// <summary>The wire value that means "reroll every card slot".</summary>
    public const int AllCards = -1;
}

public sealed class ReqGiveUp
{
    public int runningId;
    public int seq;
}

public sealed class ReqGetReport
{
    public int runningId;
}

public sealed class ReqAcquireReward
{
    public int runningId;
    public int seq;
}
