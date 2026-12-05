using System.Text.Json.Serialization;
using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Game;

/// <summary>A room as persisted. Carries the wire fields plus the room's pack list, which
/// the client must see through `vision` before it can offer a pack choice.</summary>
public sealed class RunRoom
{
    public int id;
    public int section;
    public int x;
    public int y;
    public string type = LimtoRoomType.Normal;
    public string? enemySetId;
    public int? packGrade;
    public string? bonus;
    public List<WireEliteEffect>? eliteEffects;
    public int? eventStage;

    /// <summary>Pack pool for this room: 6 for pack rooms, empty otherwise.</summary>
    public List<WireRoomPack> packs = new();

    /// <summary>Depth from the section entrance; the section boss is the deepest room.</summary>
    public int depth;

    /// <summary>Only meaningful on SECTION_BOSS/FINAL_BOSS rooms.</summary>
    public string? bossKey;
}

public sealed class RunLink
{
    public int a;
    public int b;
}

public sealed class RunSectionArea
{
    public int x;
    public int y;
    public int width;
    public int height;
    public string? concept;
}

public sealed class RunMap
{
    public List<RunRoom> rooms = new();
    public List<RunLink> links = new();
    public int startRoomId;
    public List<int> sectionBossRoomIds = new();
    public List<RunSectionArea> sectionAreas = new();

    public RunRoom? Room(int id) => rooms.FirstOrDefault(r => r.id == id);

    /// <summary>A section/final boss room gates progress; used by reachability.</summary>
    public bool IsBoss(int roomId)
    {
        var room = Room(roomId);
        return room is not null
               && (room.type == LimtoRoomType.SectionBoss || room.type == LimtoRoomType.FinalBoss);
    }

    public IEnumerable<int> Neighbours(int roomId)
    {
        foreach (var link in links)
        {
            if (link.a == roomId) yield return link.b;
            else if (link.b == roomId) yield return link.a;
        }
    }

    /// <summary>
    /// Breadth-first reachability, used by the dice roll to build
    /// `lastRoll.reachableRoomIds` and by move validation.
    ///
    /// <paramref name="canTraverse"/> lets the caller make a room a barrier: a section boss is
    /// a gate, so a roll may not be spent jumping *past* it into the next section. Without
    /// this a lucky 3 from a section's REST could skip its boss entirely.
    /// </summary>
    public Dictionary<int, int> Distances(int from, Func<int, bool>? canTraverse = null)
    {
        var dist = new Dictionary<int, int> { [from] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var d = dist[cur];
            if (cur != from && canTraverse is not null && !canTraverse(cur)) continue;
            foreach (var next in Neighbours(cur))
            {
                if (dist.ContainsKey(next)) continue;
                dist[next] = d + 1;
                queue.Enqueue(next);
            }
        }
        return dist;
    }
}

/// <summary>Everything about one playthrough. This is the persisted document; the wire
/// view is projected from it in <see cref="Projection"/>.</summary>
public sealed class RunState
{
    public const int SchemaVersion = 1;

    public int schemaVersion = SchemaVersion;
    public int runningId = 1;
    public int seed;
    public int clientSeed;
    public ulong rngState;

    // ── mirrored run state ────────────────────────────────────────────────────
    public int status = LimtoRunStatus.Explore;
    public int seq;
    public int section = 1;
    public int currentRoomId;
    public List<int> visitedRoomIds = new();
    public int rollCountInSection;
    public int reserveRoll;
    public int reserveRollUsedInSection;
    public WireLastRoll? lastRoll;
    public int rerollChance;
    public int rerollCountInBattle;
    public int normalWinCount;
    public int eliteWinCount;
    public int bossWinCount;
    public int universalShard;
    public bool isAutoSelect;
    public List<WireSinnerSlot> sinners = new();
    public WirePendingChoice? pending;
    public WireCurrentBattle? currentBattle;
    public WireTemptation? temptation;
    public List<WireGiftSlot> gifts = new();
    public List<WireHardship> hardships = new();
    public List<WireChoicePenalty>? choicePenalties;
    public List<WireRollPenalty>? rollPenalties;
    public string? finalBossKey;
    public WireBossChoice? bossChoice;
    public List<WireBossClear> bossClearsAtStart = new();
    public int bossStageUnlocked;
    public bool bossDeclined;

    /// <summary>Account-level unlocked stage at run start (not a wire field: the wire's
    /// `bossStageUnlocked` only appears once an event actually unlocks a stage).</summary>
    public int bossStageUnlockedBase;
    public List<WireSectionBossOverride> sectionBossOverrides = new();
    public string? sectionSetPoolKey;
    public int sectionSetPoolSection;
    public int sectionRerollChance;
    public WireRunStats stats = new();
    public string startDate = "";

    // ── plugin-private bookkeeping (never serialized to the wire) ──────────────
    public RunMap? map;
    public List<int> revealedRoomIds = new();

    /// <summary>Rerolls already taken on the current PACK_OFFER, keyed by offer slot.</summary>
    public List<int> slotRerollCounts = new();

    /// <summary>Rerolls already taken inside the current PACK, keyed by card slot.</summary>
    public List<int> cardSlotRerollCounts = new();

    public List<WireDamageSummary> battleDamage = new();

    /// <summary>Cached deterministic stream over <see cref="rngState"/>. Never serialized;
    /// <see cref="SyncRng"/> writes the advanced state back before persisting.</summary>
    [JsonIgnore] private Rng? _rng;
    [JsonIgnore] public Rng Rng => _rng ??= new Rng(rngState == 0 ? Gen.Rng.SeedFrom(seed) : rngState);
    public void SyncRng() => rngState = Rng.State;

    public List<WirePackSummary> packHistory = new();
    public List<WireReplaceHistory> replaceHistory = new();
    public WirePackStats packStats = new();
    public int deepeningIndex;
}

/// <summary>Persisted across runs: the profile-level record the lobby shows.</summary>
public sealed class RunRecord
{
    public int schemaVersion = RunState.SchemaVersion;
    public int playCount;
    public int clearCount;
    public int bestSection = -1;

    /// <summary>Automatic-deck rolls left today (official grants 3, rewards return more).</summary>
    public int autoSelectChanceLeft = 3;
    public int autoSelectBonusCount;

    public string day = "";
    public List<WireAutoSelectDeck> decks = new();

    public List<WireBossClear> bossClearList = new();

    /// <summary>Highest boss-event stage the account has unlocked (0 = none). Stage 2 is
    /// opened by the stage-1 event's unlock option, stage 3 by clearing BLACKCLOUD, and the
    /// number decides which boss-event rooms a new map is generated with.</summary>
    public int bossStageUnlocked;
}
