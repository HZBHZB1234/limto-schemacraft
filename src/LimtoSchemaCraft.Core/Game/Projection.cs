using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Game;

/// <summary>Projects the persisted run onto the wire shapes. Kept separate from the engine
/// so the wire contract has exactly one implementation and the engine stays testable on
/// its own model.</summary>
public static class Projection
{
    public static WireMap Map(RunMap map) => new()
    {
        rooms = map.rooms.Select(r => new WireRoom
        {
            id = r.id,
            section = r.section,
            x = r.x,
            y = r.y,
            type = r.type,
            enemySetId = r.enemySetId,
            packGrade = r.packGrade,
            bonus = r.bonus,
            eliteEffects = r.eliteEffects,
            eventStage = r.eventStage,
        }).ToList(),
        links = map.links.Select(l => new WireRoomLink { a = l.a, b = l.b }).ToList(),
        startRoomId = map.startRoomId,
        sectionBossRoomIds = new List<int>(map.sectionBossRoomIds),
        sectionAreas = map.sectionAreas.Select(a => new WireSectionArea
        {
            x = a.x, y = a.y, width = a.width, height = a.height, concept = a.concept,
        }).ToList(),
    };

    public static WireVision Vision(RunState run)
    {
        var vision = new WireVision();
        if (run.map is null) return vision;
        foreach (var roomId in run.revealedRoomIds)
        {
            var room = run.map.Room(roomId);
            if (room is null) continue;
            vision.rooms.Add(new WireVisionRoom
            {
                roomId = room.id,
                // A revealed room exposes its full pack list (verified: vision entries are
                // either empty or all 6), which is what lets the client preview offers.
                packs = room.packs.Select(Clone).ToList(),
            });
        }
        return vision;
    }

    private static WireRoomPack Clone(WireRoomPack p) => new()
    {
        packId = p.packId, grade = p.grade,
        personalityCards = p.personalityCards, personalityKeep = p.personalityKeep,
        egoCards = p.egoCards, egoKeep = p.egoKeep,
    };

    public static WireRunStateView State(RunState run) => new()
    {
        seed = run.seed,
        clientSeed = run.clientSeed == 0 ? null : run.clientSeed,
        status = run.status,
        seq = run.seq,
        section = run.section,
        currentRoomId = run.currentRoomId,
        visitedRoomIds = new List<int>(run.visitedRoomIds),
        rollCountInSection = run.rollCountInSection,
        reserveRoll = run.reserveRoll,
        reserveRollUsedInSection = run.reserveRollUsedInSection,
        lastRoll = run.lastRoll,
        rerollChance = run.rerollChance,
        rerollCountInBattle = run.rerollCountInBattle,
        normalWinCount = run.normalWinCount,
        eliteWinCount = run.eliteWinCount,
        bossWinCount = run.bossWinCount,
        universalShard = run.universalShard,
        isAutoSelect = run.isAutoSelect,
        sinners = run.sinners,
        pending = run.pending,
        currentBattle = run.currentBattle,
        temptation = run.temptation,
        gifts = run.gifts,
        hardships = run.hardships,
        choicePenalties = run.choicePenalties,
        rollPenalties = run.rollPenalties,
        finalBossKey = run.finalBossKey,
        bossChoice = run.bossChoice,
        bossClearsAtStart = run.bossClearsAtStart,
        bossStageUnlocked = run.bossStageUnlocked,
        bossDeclined = run.bossDeclined,
        sectionBossOverrides = run.sectionBossOverrides,
        sectionSetPoolKey = run.sectionSetPoolKey,
        sectionSetPoolSection = run.sectionSetPoolSection,
        sectionRerollChance = run.sectionRerollChance,
        stats = run.stats,
        startDate = run.startDate,
    };


    public static WireRunInfo RunInfo(RunState run) => new()
    {
        map = run.map is null ? null : Map(run.map),
        state = State(run),
        vision = Vision(run),
    };

    public static WireRecordData Record(RunRecord record) => new()
    {
        playCount = record.playCount,
        clearCount = record.clearCount,
        bestSection = record.bestSection,
    };

    public static WireStartPersonalitySelect StartSelect(StaticBundle tables) => new()
    {
        manualBudget = 6,
        manualMaxCount = 4,
        manualTopCost = 6,
        manualTopCostMaxCount = 1,
        autoBudget = 10,
        autoMaxCount = 4,
    };

    public static WireAutoSelectPreview Preview(RunRecord record) => new()
    {
        personalityIds = record.decks.Count > 0
            ? record.decks[^1].personalityIds.ToList()
            : new List<int>(),
        decks = record.decks,
    };
}
