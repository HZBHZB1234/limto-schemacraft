using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Game;

/// <summary>Business error codes the client understands (docs/WIRE-CONTRACT.md §3).</summary>
public static class LimtoError
{
    public const int NoRun = 59016;
    public const int SeqMismatch = 59017;
    public const int RunExists = 59018;
    public const int ConfigError = 59019;
    public const int MapFailed = 59020;
    public const int InvalidState = 59021;
}

public sealed class Reply
{
    public bool Ok = true;
    public int ErrorCode;
    public string? ErrorMessage;
    public object? Result;

    public static Reply Of(object result) => new() { Result = result };
    public static Reply Fail(int code, string message) =>
        new() { Ok = false, ErrorCode = code, ErrorMessage = message };
}

/// <summary>Side effects on the account (item grants). Kept behind an interface so Core
/// does not reference the host's EF model; the plugin supplies the implementation.</summary>
public interface IRewardSink
{
    Task GrantAsync(IReadOnlyList<WireElement> rewards, CancellationToken ct);
}

public sealed class NoopRewardSink : IRewardSink
{
    public Task GrantAsync(IReadOnlyList<WireElement> rewards, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// The 15 Limtochess operations. Every state transition is server-authoritative: the client
/// only reports what happened (battle outcome, chosen indexes) and the engine decides what
/// the next `state` is.
/// </summary>
public sealed class LimtoEngine
{
    private const int SectionCount = 5;
    private const int WeeklyExpLimit = 1000;

    /// <summary>
    /// How many times a lost battle may be retried before the run fails. Measured, not read from
    /// a table: the captured `<c>EndLimtoChessBattle</c>` loses carry `retryCount` 0 and 1 with the
    /// run still in battle and 2 with `END_FAIL` (286 / 83 / 30 samples).
    /// </summary>
    private const int MaxBattleRetries = 2;

    private readonly StaticBundle _tables;
    private readonly RunStore _store;
    private readonly MapGenerator _maps;
    private readonly IRewardSink _rewards;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>The printed pack odds (cost lines, E.G.O tiers, label guarantee).</summary>
    private readonly PackOdds _odds;

    /// <summary>Modded identities injected by Lethe (<c>custom_limbus_data/personality</c>).
    /// Empty when the server cannot see the mods folder; official rows always win.</summary>
    private readonly CustomPersonalityIndex _custom;

    public LimtoEngine(StaticBundle tables, RunStore store, IRewardSink? rewards = null,
        Func<DateTimeOffset>? clock = null, CustomPersonalityIndex? custom = null)
    {
        _tables = tables;
        _store = store;
        _maps = new MapGenerator(tables);
        _rewards = rewards ?? new NoopRewardSink();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _odds = new PackOdds(tables);
        _custom = custom ?? CustomPersonalityIndex.Empty;
    }

    public StaticBundle Tables => _tables;

    private sealed class Session
    {
        public StoreSnapshot Snap = new();
        public RunState Run = new();
        public Rng Rng = new(1);
    }

    private static string Iso(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    // ── 1. info ───────────────────────────────────────────────────────────────

    public async Task<Reply> GetInfoAsync(ReqGetInfo req, CancellationToken ct = default)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        RolloverDay(snap);
        if (snap.run is not null) NormalizeRosterIdentity(snap.run);
        var result = new WireGetInfoResult
        {
            run = snap.run?.map is null ? null : Projection.RunInfo(snap.run),
            record = Projection.Record(snap.record),
            startPersonalitySelect = Projection.StartSelect(_tables),
            autoSelectPreview = Projection.Preview(snap.record),
            autoSelectChanceLeft = snap.record.autoSelectChanceLeft,
            autoSelectBonusCount = snap.record.autoSelectBonusCount,
            bossClearList = snap.record.bossClearList,
        };
        return Reply.Of(result);
    }

    // ── 2. automatic starter deck ─────────────────────────────────────────────

    public async Task<Reply> RollAutoSelectAsync(ReqRollAutoSelect req, CancellationToken ct = default)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        RolloverDay(snap);
        if (snap.run is not null) return Reply.Fail(LimtoError.RunExists, "run already in progress");

        // The client gates the reroll button on `LimtoScenarioAutoRolls.Available()` =
        // autoSelectChanceLeft + autoSelectBonusCount, so both pools have to be spendable: the
        // daily rolls first, then the bonus rolls a cleared run grants. Refusing while bonus is
        // still positive is exactly what made the button look dead.
        if (snap.record.autoSelectChanceLeft + snap.record.autoSelectBonusCount <= 0)
            return Reply.Fail(LimtoError.InvalidState, "no automatic rolls left");

        var rng = new Rng((ulong)Environment.TickCount64 ^ (ulong)snap.record.decks.Count);
        var picks = PickStarterPersonalities(rng, 4);
        if (picks.Count == 0) return Reply.Fail(LimtoError.ConfigError, "no personalities in static data");

        if (snap.record.autoSelectChanceLeft > 0) snap.record.autoSelectChanceLeft--;
        else snap.record.autoSelectBonusCount--;

        var deck = new WireAutoSelectDeck
        {
            deckId = snap.record.decks.Count == 0 ? 1 : snap.record.decks.Max(d => d.deckId) + 1,
            personalityIds = picks,
            rolledAt = Iso(_clock()),
        };
        snap.record.decks.Add(deck);
        await _store.SaveAsync(snap, ct).ConfigureAwait(false);

        return Reply.Of(new WireRollAutoSelectResult
        {
            autoSelectPreview = Projection.Preview(snap.record),
            autoSelectChanceLeft = snap.record.autoSelectChanceLeft,
            autoSelectBonusCount = snap.record.autoSelectBonusCount,
        });
    }

    // ── 3. start ──────────────────────────────────────────────────────────────

    public async Task<Reply> StartAsync(ReqStart req, CancellationToken ct = default)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        RolloverDay(snap);
        if (snap.run is not null) return Reply.Fail(LimtoError.RunExists, "run already in progress");
        if (!_tables.Available) return Reply.Fail(LimtoError.ConfigError, "schema-craft static data missing");

        var picked = req.isAutoSelect
            ? PickFromDecks(snap.record, req.deckId)
            : (req.startPersonalityIds ?? new List<int>());

        var manualProvided = !req.isAutoSelect && picked.Count > 0;

        if (manualProvided && req.startPersonalityIds!.Count > ManualMaxCount)
        {
            // The client enforces `manualMaxCount` / `manualBudget` / `manualTopCost*
            // before it sends; validating here keeps a hand-crafted request from starting a
            // formation the UI considers illegal.
            return Reply.Fail(LimtoError.InvalidState,
                $"manual formation has {req.startPersonalityIds.Count} personalities, "
                + $"max {ManualMaxCount}");
        }

        if (picked.Count == 0) picked = PickStarterPersonalities(new Rng(_clock().ToUnixTimeMilliseconds()), 4);
        if (picked.Count == 0) return Reply.Fail(LimtoError.ConfigError, "no starter personalities");

        // Resolve every id against the official catalogue first, then the modded index.
        // Custom (Lethe mod) identities are only known through the mod files on this machine;
        // the client already shows them because its SchemaCraft catalogue is built live.
        var resolved = new List<ResolvedPersonality>(picked.Count);
        foreach (var id in picked)
        {
            if (!TryResolvePersonality(id, out var info))
                return Reply.Fail(LimtoError.InvalidState,
                    req.isAutoSelect
                        ? "automatic deck names an unknown personality"
                        : "manual formation names an unknown personality");
            resolved.Add(info);
        }

        if (manualProvided)
        {
            if (resolved.Select(r => r.SinnerId).Distinct().Count() != resolved.Count)
                return Reply.Fail(LimtoError.InvalidState,
                    "manual formation names two personalities for the same sinner");

            var total = resolved.Sum(r => r.Cost);
            if (total > ManualBudget)
                return Reply.Fail(LimtoError.InvalidState,
                    $"manual formation costs {total}, budget {ManualBudget}");

            if (resolved.Count(r => r.Cost >= ManualTopCost) > ManualTopCostMaxCount)
                return Reply.Fail(LimtoError.InvalidState,
                    $"manual formation has more than {ManualTopCostMaxCount} personality "
                    + $"at cost {ManualTopCost}+");
        }

        var seed = Random.Shared.Next(1, int.MaxValue);
        var rng = new Rng(seed);
        var clearedKeys = snap.record.bossClearList
            .Where(b => b.state == "CLEAR")
            .Select(b => b.bossKey)
            .ToHashSet(StringComparer.Ordinal);
        var map = _maps.Generate(rng, clearedKeys, snap.record.bossStageUnlocked);
        if (map is null || map.rooms.Count == 0) return Reply.Fail(LimtoError.MapFailed, "map generation failed");

        var run = new RunState
        {
            runningId = req.runningId == 0 ? 1 : req.runningId,
            seed = seed,
            rngState = rng.State,
            // `clientSeed` is per RUN, not per roll: the corpus keeps it constant for the
            // whole playthrough and only changes it when a new run starts.
            clientSeed = 1 + (int)(rng.NextUInt() % int.MaxValue),
            status = LimtoRunStatus.Explore,
            seq = 1,
            section = 1,
            currentRoomId = map.startRoomId,
            isAutoSelect = req.isAutoSelect,
            sectionSetPoolSection = 1,
            startDate = Iso(_clock()),
            map = map,
        };
        // `bossClearsAtStart` is the account's boss progress at the moment the run starts;
        // the wire reports it as {bossKey, state: CLEAR|ENCOUNTER, count}.
        run.bossStageUnlockedBase = snap.record.bossStageUnlocked;
        run.bossClearsAtStart = snap.record.bossClearList
            .Select(b => new WireBossClear { bossKey = b.bossKey, state = b.state, count = b.count })
            .ToList();
        run.visitedRoomIds.Add(map.startRoomId);
        // No Reveal at start: the real StartLimtoChess response carries `vision: {rooms: []}`
        // (172/172 samples) — the client draws the map from `run.map` and gets the first
        // revealed rooms from the first roll.
        run.sinners = BuildRoster(rng, resolved, _tables.Main?.start.sync ?? 1);
        // `finalBossKey` is NOT set at start: the real server only sends it once a boss choice
        // has been made (it is absent from every captured StartLimtoChess state).
        snap.run = run;
        await _store.SaveAsync(snap, ct).ConfigureAwait(false);

        return Reply.Of(new WireStartResult { run = Projection.RunInfo(run) });
    }

    // ── 4. dice ───────────────────────────────────────────────────────────────

    public async Task<Reply> RollDiceAsync(ReqRollDice req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.status != LimtoRunStatus.Explore)
                return Reply.Fail(LimtoError.InvalidState, $"cannot roll in status {run.status}");
            if (run.map is null) return Reply.Fail(LimtoError.NoRun, "run has no map");

            var maxRolls = _tables.Main?.dice.rollCountInSectionMax ?? 30;
            if (run.rollCountInSection >= maxRolls)
                return Reply.Fail(LimtoError.InvalidState, "roll limit reached for this section");

            var value = DrawDiceValue(run);
            run.lastRoll = new WireLastRoll
            {
                value = value,
                reachableRoomIds = Reachable(run, value),
            };
            run.rollCountInSection++;
            run.stats.rollCount++;
            ApplyRollPenalty(run);
            run.status = LimtoRunStatus.MoveSelect;
            run.seq++;

            var revealedBefore = run.revealedRoomIds.Count;
            foreach (var id in run.lastRoll.reachableRoomIds) RevealRoom(run, id);
            var newly = run.revealedRoomIds.Skip(revealedBefore).ToList();

            return Reply.Of(new WireRollDiceResult
            {
                state = Projection.State(run),
                revealedRooms = newly.Select(id => new WireVisionRoom
                {
                    roomId = id,
                    packs = run.map.Room(id)?.packs.Select(ClonePack).ToList() ?? new List<WireRoomPack>(),
                }).ToList(),
            });
        }, ct).ConfigureAwait(false);
    }

    // ── 5. move ───────────────────────────────────────────────────────────────

    public async Task<Reply> MoveAsync(ReqMove req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.status != LimtoRunStatus.MoveSelect)
                return Reply.Fail(LimtoError.InvalidState, $"cannot move in status {run.status}");
            if (run.map is null) return Reply.Fail(LimtoError.NoRun, "run has no map");

            var reachable = run.lastRoll?.reachableRoomIds ?? new List<int>();
            if (!reachable.Contains(req.roomId))
                return Reply.Fail(LimtoError.InvalidState, $"room {req.roomId} is not reachable this roll");

            var room = run.map.Room(req.roomId);
            if (room is null) return Reply.Fail(LimtoError.InvalidState, $"no room {req.roomId}");

            // A room already entered is a corridor on the way back: every captured move onto a
            // visited room answered status 1 EXPLORE — 453/453 samples over NORMAL / ELITE /
            // REST / EVENT / TEMPTATION / START — so it never re-opens a battle or a reward.
            var alreadyVisited = run.visitedRoomIds.Contains(room.id);

            run.currentRoomId = room.id;
            run.section = Math.Clamp(room.section, 1, SectionCount);
            if (!run.visitedRoomIds.Contains(room.id)) run.visitedRoomIds.Add(room.id);
            run.lastRoll = null;
            run.seq++;

            switch (alreadyVisited ? null : room.type)
            {
                case LimtoRoomType.Normal:
                case LimtoRoomType.Elite:
                case LimtoRoomType.SectionBoss:
                case LimtoRoomType.FinalBoss:
                    if (room.type == LimtoRoomType.FinalBoss)
                        MarkBossEncounter(run, room.bossKey ?? _tables.DefaultFinalBoss()?.key);
                    run.status = LimtoRunStatus.InBattle;
                    run.currentBattle = new WireCurrentBattle
                    {
                        roomId = room.id,
                        roomType = room.type,
                        eliteEffects = room.eliteEffects,
                    };
                    break;
                case LimtoRoomType.Rest:
                    run.status = LimtoRunStatus.Choice;
                    run.pending = BuildRest(run, room);
                    break;
                case LimtoRoomType.Event:
                    run.status = LimtoRunStatus.Choice;
                    run.pending = BuildEvent(run, room);
                    break;
                case LimtoRoomType.Temptation:
                    run.status = LimtoRunStatus.Choice;
                    run.temptation = BuildTemptation(run, room);
                    break;
                default:
                    // Also the revisit path: the room has nothing left to resolve.
                    run.status = LimtoRunStatus.Explore;
                    break;
            }

            Reveal(run);
            return Reply.Of(new WireMoveResult { state = Projection.State(run) });
        }, ct).ConfigureAwait(false);
    }

    // ── 6. battle result ──────────────────────────────────────────────────────

    public async Task<Reply> EndBattleAsync(ReqEndBattle req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.status != LimtoRunStatus.InBattle)
                return Reply.Fail(LimtoError.InvalidState, $"no battle in status {run.status}");
            if (run.map is null || run.currentBattle is null)
                return Reply.Fail(LimtoError.NoRun, "no current battle");

            var room = run.map.Room(run.currentBattle.roomId);
            var roomType = room?.type ?? run.currentBattle.roomType;

            ApplyBattleReports(run, req);
            run.stats.danteAbilityUseCount = (run.stats.danteAbilityUseCount ?? 0)
                + (req.danteAbilityUsageLogs?.Count ?? 0);

            if (!req.isWin || req.isGiveUp)
            {
                if (req.isGiveUp)
                {
                    run.status = LimtoRunStatus.EndGiveUp;
                }
                else if (req.retryCount < MaxBattleRetries)
                {
                    // The client's own counter decides, and two retries is the whole budget:
                    // captured losses report retryCount 0 and 1 with the run still IN_BATTLE
                    // (`currentBattle.retryCount` bumped to rc+1), and retryCount 2 with END_FAIL
                    // — 286 / 83 / 30 samples, no exception. The sheet's `map.maxRetry` (30) is a
                    // *layout* retry budget and must not be reused here.
                    run.currentBattle.retryCount = req.retryCount + 1;
                    run.stats.retryCount = (run.stats.retryCount ?? 0) + 1;
                    run.rerollCountInBattle++;
                    run.seq++;
                    return Reply.Of(new WireEndBattleResult
                    {
                        state = Projection.State(run),
                        abnormalityLogs = req.abnormalityLogs,
                    });
                }
                else
                {
                    run.status = LimtoRunStatus.EndFail;
                }

                run.currentBattle = null;
                run.seq++;
                return Reply.Of(new WireEndBattleResult
                {
                    state = Projection.State(run),
                    abnormalityLogs = req.abnormalityLogs,
                });
            }

            switch (roomType)
            {
                case LimtoRoomType.Elite:
                    run.eliteWinCount++;
                    run.rerollChance++;
                    break;
                case LimtoRoomType.SectionBoss:
                    run.bossWinCount++;
                    run.rerollChance++;
                    break;
                case LimtoRoomType.FinalBoss:
                    run.bossWinCount++;
                    MarkBossClear(run, room?.bossKey ?? run.finalBossKey ?? _tables.DefaultFinalBoss()?.key);
                    run.status = LimtoRunStatus.EndClear;
                    run.currentBattle = null;
                    run.seq++;
                    return Reply.Of(new WireEndBattleResult
                    {
                        state = Projection.State(run),
                        abnormalityLogs = req.abnormalityLogs,
                    });
                default:
                    run.normalWinCount++;
                    run.rerollChance++;
                    break;
            }

            run.currentBattle = null;

            if (roomType == LimtoRoomType.SectionBoss)
            {
                // Must NOT go through SelectLimtoChessChoice: the official error is 59021.
                run.status = LimtoRunStatus.Choice;
                run.pending = BuildSectionBossReward(run, room!);
            }
            else
            {
                run.status = LimtoRunStatus.Choice;
                run.pending = BuildPackOffer(run, room!);
            }

            run.seq++;
            return Reply.Of(new WireEndBattleResult
            {
                state = Projection.State(run),
                abnormalityLogs = req.abnormalityLogs,
            });
        }, ct).ConfigureAwait(false);
    }

    // ── 7. choice ─────────────────────────────────────────────────────────────

    public async Task<Reply> SelectChoiceAsync(ReqSelectChoice req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.status != LimtoRunStatus.Choice || run.pending is null)
                return Reply.Fail(LimtoError.InvalidState, "no pending choice");
            var kind = req.kind ?? run.pending.kind;
            if (!string.Equals(kind, run.pending.kind, StringComparison.Ordinal))
                return Reply.Fail(LimtoError.InvalidState, $"pending is {run.pending.kind}, not {kind}");
            if (kind == LimtoChoiceKind.SectionBossReward)
                return Reply.Fail(LimtoError.InvalidState,
                    "SECTION_BOSS_REWARD must use SelectLimtoChessSectionBossReward");

            var selected = req.selectedIndexes ?? new List<int>();
            switch (kind)
            {
                case LimtoChoiceKind.PackOffer:
                    return AcceptPackOffer(run, selected);
                case LimtoChoiceKind.Pack:
                    return AcceptPack(run, req);
                case LimtoChoiceKind.Rest:
                    if (ApplyRewardOption(run, run.pending.rewardOptions, selected.FirstOrDefault(-1)) is { } restFail)
                        return restFail;
                    FinishChoice(run);
                    return ChoiceReply(run);
                case LimtoChoiceKind.Event:
                    return AcceptEvent(run, req, selected.FirstOrDefault(-1));
                case LimtoChoiceKind.EliteReward:
                    if (ApplyEliteReward(run, run.pending, selected.FirstOrDefault(-1), req) is { } eliteFail)
                        return eliteFail;
                    FinishChoice(run);
                    return ChoiceReply(run);
                default:
                    return Reply.Fail(LimtoError.InvalidState, $"unsupported choice kind {kind}");
            }
        }, ct).ConfigureAwait(false);
    }

    private Reply ChoiceReply(RunState run) => Reply.Of(new WireChoiceResult
    {
        state = Projection.State(run),
        map = run.map is null ? null : Projection.Map(run.map),
        vision = Projection.Vision(run),
        result = _outcome,
    });

    private Reply AcceptPackOffer(RunState run, List<int> selected)
    {
        var pending = run.pending!;
        var offers = pending.offerIndexes ?? new List<int>();
        if (selected.Count == 0) return Reply.Fail(LimtoError.InvalidState, "no pack selected");
        var slot = selected[0];
        // selectedIndexes indexes the OFFER (display) slot, not roomPacks — verified 294/294.
        if (slot < 0 || slot >= offers.Count)
            return Reply.Fail(LimtoError.InvalidState, $"offer slot {slot} out of range");
        var roomIndex = offers[slot];
        var packs = pending.roomPacks ?? new List<WireRoomPack>();
        if (roomIndex < 0 || roomIndex >= packs.Count)
            return Reply.Fail(LimtoError.InvalidState, "offer index out of range");

        var chosen = packs[roomIndex];
        run.pending = BuildPack(run, pending.roomId, chosen, roomIndex);
        run.seq++;
        return ChoiceReply(run);
    }

    private Reply AcceptPack(RunState run, ReqSelectChoice req)
    {
        var pending = run.pending!;
        var cards = pending.cards ?? new List<WirePackCard>();
        var selected = req.selectedIndexes ?? new List<int>();
        var shards = req.shardIndexes ?? new List<int>();
        var drops = req.rosterDropSinnerIds ?? new List<int>();

        foreach (var idx in selected)
        {
            if (idx < 0 || idx >= cards.Count)
                return Reply.Fail(LimtoError.InvalidState, $"card index {idx} out of range");
            var card = cards[idx];
            if (card.cardType == LimtoCardType.Ego) EquipEgo(run, card);
            else if (shards.Contains(idx)) ConvertToShard(run, card);
            else TakePersonality(run, card, drops);
            run.packStats.joinCount++;
        }

        // The elite chain: ELITE room -> battle -> PACK_OFFER -> PACK -> ELITE_REWARD -> explore
        // (verified on 1028 captured transitions). So the elite reward opens *after* the pack.
        var room = run.map?.Room(pending.roomId);
        if (room is not null && room.type == LimtoRoomType.Elite)
        {
            run.pending = BuildEliteReward(run, room);
            run.seq++;
            return ChoiceReply(run);
        }

        FinishChoice(run);
        return ChoiceReply(run);
    }

    // ── 8. section boss reward ────────────────────────────────────────────────

    public async Task<Reply> SelectSectionBossRewardAsync(ReqSelectSectionBossReward req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.pending is null || run.pending.kind != LimtoChoiceKind.SectionBossReward)
                return Reply.Fail(LimtoError.InvalidState, "no section-boss reward pending");

            var options = run.pending.rewardOptions ?? new List<WireRewardOption>();
            if (req.optionIndex < 0 || req.optionIndex >= options.Count)
                return Reply.Fail(LimtoError.InvalidState, $"option {req.optionIndex} out of range");

            var option = options[req.optionIndex];
            var bossRoomId = run.pending.roomId;
            ApplyOption(run, option, req.targetSinnerIds);
            run.pending = null;
            run.section = Math.Min(SectionCount, run.section + 1);
            run.sectionSetPoolSection = run.section;
            run.rollCountInSection = 0;
            run.reserveRollUsedInSection = 0;
            // Penalties are per section: every captured SECTION_BOSS_REWARD state carries an
            // empty (or absent) `rollPenalties`, never the previous section's list.
            run.rollPenalties = null;

            // Section-boss rewards that carry a `pack` open a PACK choice next (1116/1116
            // captured transitions land on `PACK`, status 4); the run only returns to EXPLORE
            // after that pack is resolved.
            if (option.pack is { } packSpec)
            {
                var chosen = PickPackForReward(run, packSpec, req.packSinnerId);
                run.status = LimtoRunStatus.Choice;
                run.pending = BuildPack(run, bossRoomId, chosen, 0);
                run.seq++;
                return Reply.Of(new WireOutcomeResult
                {
                    state = Projection.State(run),
                    result = _outcome,
                });
            }

            run.status = LimtoRunStatus.Explore;
            run.seq++;
            return Reply.Of(new WireOutcomeResult
            {
                state = Projection.State(run),
                result = _outcome,
            });
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Builds the room-pack a section-boss reward option points at: a pack whose
    /// grade falls inside the option's [minGrade,maxGrade] range, drawn from the catalog.</summary>
    private WireRoomPack PickPackForReward(RunState run, WireRewardPack spec, int? packSinnerId)
    {
        var defs = _tables.Catalog?.packDefinitionList ?? new List<PackDefinitionRow>();
        var candidates = defs
            .Where(d => d.gradeList.Any(g => g.grade >= spec.minGrade && g.grade <= spec.maxGrade))
            .ToList();
        if (candidates.Count == 0) candidates = defs;

        var def = candidates.Count > 0 ? run.Rng.Pick(candidates) : null;
        var grade = def is null
            ? spec.minGrade
            : def.gradeList
                .Select(g => g.grade)
                .Where(g => g >= spec.minGrade && g <= spec.maxGrade)
                .DefaultIfEmpty(spec.minGrade)
                .Max();

        var (cards, keep, egoCards, egoKeep) = _tables.PackMix(run.Rng, run.section, false);
        _ = packSinnerId;
        return new WireRoomPack
        {
            packId = def?.id ?? 101,
            grade = grade,
            personalityCards = cards,
            personalityKeep = keep,
            egoCards = egoCards,
            egoKeep = egoKeep,
        };
    }

    // ── 9. temptation ─────────────────────────────────────────────────────────

    public async Task<Reply> SelectTemptationAsync(ReqSelectTemptation req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.temptation is null) return Reply.Fail(LimtoError.InvalidState, "no temptation pending");
            if (req.isAccept)
            {
                var slot = req.slotIndex >= 0 && req.slotIndex < run.temptation.slots.Count
                    ? run.temptation.slots[req.slotIndex]
                    : null;
                if (slot?.cards is { Count: > 0 })
                    foreach (var card in slot.cards) TakePersonality(run, card, req.rosterDropSinnerIds);
                if (run.temptation.mpChange is { } mp && mp != 0)
                    foreach (var sinner in run.sinners.Where(s => s.personalityId != 0))
                        sinner.mp = ClampMp(sinner.mp + mp);
            }
            run.temptation = null;
            run.status = LimtoRunStatus.Explore;
            run.seq++;
            return Reply.Of(new WireOutcomeResult
            {
                state = Projection.State(run),
                result = _outcome,
            });
        }, ct).ConfigureAwait(false);
    }

    // ── 10. universal shard ───────────────────────────────────────────────────

    public async Task<Reply> UseUniversalShardAsync(ReqUseUniversalShard req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            var sinner = run.sinners.FirstOrDefault(s => s.sinnerId == req.targetSinnerId);
            if (sinner is null) return Reply.Fail(LimtoError.InvalidState, "no such sinner");
            if (run.universalShard <= 0) return Reply.Fail(LimtoError.InvalidState, "no universal shard");

            var gain = Math.Max(1, _tables.Main?.universalShard.gainPerShard ?? 1);
            run.universalShard -= 1;
            var before = sinner.sync;
            sinner.shard += gain;
            run.packStats.universalShardGained++;

            // A universal shard converts into sync once enough shards are banked:
            // `FragmentCostBySync` = [2,3,3] shards for sync +1,+2,+3.
            var cost = _tables.ShardCostForSync(sinner.sync, _tables.Dials.Scenario.FragmentCostBySync);
            if (cost > 0 && sinner.shard >= cost)
            {
                sinner.shard -= cost;
                sinner.sync = Math.Clamp(sinner.sync + 1, 0, _tables.Dials.Scenario.MaxSync);
                _outcome.syncUps.Add(new WireSyncUpRecord
                {
                    sinnerId = sinner.sinnerId, fromSync = before, toSync = sinner.sync,
                });
            }

            run.seq++;
            return Reply.Of(new WireOutcomeResult
            {
                state = Projection.State(run),
                result = _outcome,
            });
        }, ct).ConfigureAwait(false);
    }

    // ── 11/12. rerolls ────────────────────────────────────────────────────────

    public async Task<Reply> RerollPackAsync(ReqRerollPack req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.pending is null || run.pending.kind != LimtoChoiceKind.PackOffer)
                return Reply.Fail(LimtoError.InvalidState, "no pack offer pending");
            if (run.rerollChance <= 0) return Reply.Fail(LimtoError.InvalidState, "no reroll chance");

            var offers = run.pending.offerIndexes ?? new List<int>();
            if (req.index < 0 || req.index >= offers.Count)
                return Reply.Fail(LimtoError.InvalidState, "offer slot out of range");

            var packs = run.pending.roomPacks ?? new List<WireRoomPack>();
            if (packs.Count == 0) return Reply.Fail(LimtoError.InvalidState, "empty pack pool");
            offers[req.index] = run.Rng.NextInt(packs.Count);
            run.rerollChance--;
            run.packStats.rerollChanceSpent++;
            run.seq++;
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
        }, ct).ConfigureAwait(false);
    }

    public async Task<Reply> RerollPackCardAsync(ReqRerollPackCard req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (run.pending is null || run.pending.kind != LimtoChoiceKind.Pack)
                return Reply.Fail(LimtoError.InvalidState, "no pack pending");
            if (run.rerollChance <= 0) return Reply.Fail(LimtoError.InvalidState, "no reroll chance");

            var cards = run.pending.cards ?? new List<WirePackCard>();
            var label = run.pending.packLabel;
            if (label is null) return Reply.Fail(LimtoError.InvalidState, "pack has no label");

            var targets = req.cardIndex < 0
                ? Enumerable.Range(0, cards.Count).ToList()
                : new List<int> { req.cardIndex };
            var pack = _tables.PackDefinition(label.packId);
            var slots = run.pending.cardSlots ?? new List<WirePackCardSlot>();
            foreach (var idx in targets)
            {
                if (idx < 0 || idx >= cards.Count) continue;
                // A reroll keeps the slot's role: a LABEL slot stays in the label pool, a REST
                // slot keeps the free-slot split, an E.G.O slot rolls a new E.G.O tier. The
                // other cards stay excluded, so a reroll cannot introduce a duplicate.
                var exclude = cards.Where((_, j) => j != idx).Select(c => c.id).ToHashSet();
                if (cards[idx].cardType == LimtoCardType.Ego)
                {
                    var egoId = _odds.DrawEgo(run.Rng, pack, label.grade, exclude);
                    cards[idx] = new WirePackCard
                    {
                        cardType = LimtoCardType.Ego,
                        id = egoId,
                        sinnerId = SinnerOf(egoId),
                    };
                    continue;
                }

                var kind = idx < slots.Count ? slots[idx].kind : "LABEL";
                var pool = kind == "LABEL" ? _odds.LabelPool(pack) : FreeSlotPool(run, pack);
                var row = _odds.DrawPersonality(run.Rng, pool, label.grade, exclude);
                if (row is null) continue;
                cards[idx] = new WirePackCard
                {
                    cardType = LimtoCardType.Personality,
                    id = row.personalityId,
                    sinnerId = SinnerOf(row.personalityId),
                    sync = 1,
                };
            }
            run.rerollChance--;
            run.packStats.rerollChanceSpent++;
            run.seq++;
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
        }, ct).ConfigureAwait(false);
    }

    // ── 13. give up ───────────────────────────────────────────────────────────

    public async Task<Reply> GiveUpAsync(ReqGiveUp req, CancellationToken ct = default)
    {
        return await WithRunAsync(req.runningId, req.seq, run =>
        {
            if (IsEnded(run.status)) return Reply.Fail(LimtoError.InvalidState, "run already ended");
            run.status = LimtoRunStatus.EndGiveUp;
            run.pending = null;
            run.currentBattle = null;
            run.temptation = null;
            run.seq++;
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
        }, ct).ConfigureAwait(false);
    }

    // ── 14. report ────────────────────────────────────────────────────────────

    public async Task<Reply> GetReportAsync(ReqGetReport req, CancellationToken ct = default)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (snap.run is null) return Reply.Fail(LimtoError.NoRun, "no run");
        var run = snap.run;
        var rewards = RewardsFor(run);
        var passExp = PassExp(run, rewards.Count);
        return Reply.Of(new WireReportResult
        {
            damageList = run.battleDamage,
            packList = run.packHistory,
            replaceHistoryList = run.replaceHistory,
            completionStage = Math.Min(run.section, SectionCount),
            completionMaxSyncSinnerIds = run.sinners.Where(s => s.sync >= 4).Select(s => s.sinnerId).ToList(),
            completionEgoCompleteSinnerIds = run.sinners
                .Where(s => s.personalityId != 0 && s.egos is { Count: > 0 }).Select(s => s.sinnerId).ToList(),
            completionSingleKeyword = null,
            completionSingleKeywordCount = 0,
            packStats = run.packStats,
            rewardPreview = new WireRewardPreview { rewardList = rewards, passExp = passExp },
        });
    }

    // ── 15. acquire ───────────────────────────────────────────────────────────

    public async Task<Reply> AcquireRewardAsync(ReqAcquireReward req, CancellationToken ct = default)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (snap.run is null) return Reply.Fail(LimtoError.NoRun, "no run");
        var run = snap.run;
        if (!IsEnded(run.status))
            return Reply.Fail(LimtoError.InvalidState, "run is not finished");
        if (req.seq != run.seq) return Reply.Fail(LimtoError.SeqMismatch, "seq mismatch");

        var rewards = RewardsFor(run);
        var passExp = PassExp(run, rewards.Count);
        var reached = run.status == LimtoRunStatus.EndClear
            ? SectionCount
            : Math.Clamp(run.section, 1, SectionCount);

        foreach (var clear in run.bossClearsAtStart)
        {
            var existing = snap.record.bossClearList.FirstOrDefault(b => b.bossKey == clear.bossKey);
            if (existing is null) snap.record.bossClearList.Add(new WireBossClear
            {
                bossKey = clear.bossKey, state = clear.state, count = clear.count,
            });
            else
            {
                existing.state = clear.state;
                existing.count = Math.Max(existing.count, clear.count);
            }
        }

        // Stage 2 is opened by the stage-1 event's unlock option; stage 3 by clearing
        // BLACKCLOUD (stage 2's final boss), which is the prerequisite the wire reports as
        // `missingBossKeys: [BLACKCLOUD]` on the stage-3 unlock option.
        var stage = Math.Max(snap.record.bossStageUnlocked, run.bossStageUnlocked);
        var cleared = run.bossClearsAtStart
            .Where(b => b.state == "CLEAR").Select(b => b.bossKey)
            .ToHashSet(StringComparer.Ordinal);
        if (stage >= 2 && cleared.Contains("BLACKCLOUD")) stage = Math.Max(stage, 3);
        snap.record.bossStageUnlocked = Math.Clamp(stage, 0, 3);

        snap.record.playCount++;
        if (run.status == LimtoRunStatus.EndClear) snap.record.clearCount++;
        snap.record.bestSection = Math.Max(snap.record.bestSection, reached);

        // Bonus automatic rolls are a *separate* counter from the daily three, never added to
        // it: captured states show the pair (chanceLeft, bonus) as (3,0), (2,1), (1,2), (0,3),
        // i.e. `chanceLeft + bonus` is what the button offers, and 5-roll sessions consume the
        // bonus down (1 -> 0) while chanceLeft stays 0. The amount grows with progress: the
        // corpus grants 1 / 2 / 3 bonus rolls for 1 / 2 / 3+ cleared segments.
        var clearedSegments = Math.Clamp(run.bossWinCount, 0, SectionCount);
        var granted = Math.Min(
            Math.Max(0, _tables.Dials.Scenario.AutoFormationBonusMax), clearedSegments);
        snap.record.autoSelectBonusCount =
            Math.Max(snap.record.autoSelectBonusCount, granted);
        snap.run = null;

        await _rewards.GrantAsync(rewards, ct).ConfigureAwait(false);
        await _store.SaveAsync(snap, ct).ConfigureAwait(false);

        return Reply.Of(new WireAcquireResult
        {
            status = run.status,
            reachedSection = reached,
            rewardList = rewards,
            record = Projection.Record(snap.record),
            passExp = passExp,
            autoSelectBonusCount = snap.record.autoSelectBonusCount,
        });
    }

    // ── plumbing ──────────────────────────────────────────────────────────────

    private async Task<Reply> WithRunAsync(int runningId, int seq, Func<RunState, Reply> body,
        CancellationToken ct)
    {
        var snap = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (snap.run is null) return Reply.Fail(LimtoError.NoRun, "no run in progress");
        if (runningId != 0 && snap.run.runningId != 0 && runningId != snap.run.runningId)
            return Reply.Fail(LimtoError.NoRun, $"runningId {runningId} does not match");
        if (seq != snap.run.seq) return Reply.Fail(LimtoError.SeqMismatch, "seq mismatch");
        NormalizeRosterIdentity(snap.run);
        _outcome = new WireChoiceOutcome();
        var reply = body(snap.run);
        if (!reply.Ok) return reply; // nothing persisted: the request is a no-op

        snap.run.SyncRng();
        await _store.SaveAsync(snap, ct).ConfigureAwait(false);
        return reply;
    }

    /// <summary>Outcome ledger for the current request; every roster mutation appends here so
    /// the response can carry the same `result` block the official server sends.</summary>
    private WireChoiceOutcome _outcome = new();

    private void RolloverDay(StoreSnapshot snap)
    {
        var today = _clock().UtcDateTime.ToString("yyyy-MM-dd");
        if (snap.record.day == today) return;
        snap.record.day = today;

        // The daily pool is `AutoFormationRollsPerDay` again; bonus rolls are a separate
        // counter that is *not* folded in (the corpus shows `chanceLeft + bonus` as the
        // available total, e.g. 0/3, 2/1, 1/2).
        snap.record.autoSelectChanceLeft =
            Math.Max(0, _tables.Dials.Scenario.AutoFormationRollsPerDay);

        // `autoSelectPreview.decks` is today's batch of rolls: the corpus starts again at
        // deckId 1 once the batch is new, so a stale list must not survive the day.
        snap.record.decks.Clear();
    }

    private static bool IsEnded(int status) =>
        status is LimtoRunStatus.EndClear or LimtoRunStatus.EndFail or LimtoRunStatus.EndGiveUp;

    private int ClampMp(int mp) => Math.Clamp(mp, _tables.MentalMin, _tables.MentalMax);

    // ── roster ────────────────────────────────────────────────────────────────

    /// <summary>sinnerId from an official personality/EGO id: `id / 100 % 100`. Verified
    /// against the captured roster (10310→3, 10402→4, 11210→12, 20301→3). Modded identities
    /// (Lethe <c>custom_limbus_data/personality</c>) do NOT follow this numbering: their
    /// sinner comes from the mod's <c>characterId</c>, see <see cref="TryResolvePersonality"/>.
    /// </summary>
    public static int SinnerOf(int id) => id / 100 % 100;

    /// <summary>A start-formation id resolved to the data SchemaCraft needs: its price, the
    /// sinner slot it fills, and (for events) the keyword/association labels.</summary>
    private readonly record struct ResolvedPersonality(
        int Id, int Cost, int SinnerId, bool IsCustom,
        IReadOnlyList<string> Keywords, IReadOnlyList<string> Associations);

    /// <summary>
    /// Official catalogue first, then the modded identities discovered on this machine.
    /// Custom rows are only accepted when their <c>characterId</c> is one of the mode's
    /// sinner ids (the client applies the same 1..12 filter when it builds its catalogue).
    /// </summary>
    private bool TryResolvePersonality(int personalityId, out ResolvedPersonality resolved)
    {
        var official = _tables.Personality(personalityId);
        if (official is not null)
        {
            resolved = new ResolvedPersonality(personalityId, official.cost,
                SinnerOf(personalityId), false, official.keywords, official.associations);
            return true;
        }

        var custom = _custom.Find(personalityId);
        if (custom is not null && IsKnownSinner(custom.characterId))
        {
            resolved = new ResolvedPersonality(personalityId, custom.cost, custom.characterId,
                true, custom.keywords, custom.associations);
            return true;
        }

        resolved = default;
        return false;
    }

    private bool IsKnownSinner(int sinnerId)
    {
        if (sinnerId <= 0) return false;
        var ids = _tables.Main?.sinnerIds;
        return ids is { Count: > 0 } ? ids.Contains(sinnerId) : sinnerId <= 12;
    }

    /// <summary>Sinner slot for a personality id, official or modded. Only call this for
    /// personality ids: E.G.O ids keep the official `SinnerOf` numbering.</summary>
    private int SinnerOfPersonality(int personalityId)
    {
        if (_tables.Personality(personalityId) is not null) return SinnerOf(personalityId);
        return _custom.Find(personalityId)?.characterId ?? SinnerOf(personalityId);
    }

    /// <summary>
    /// Authoritative sinner owner of a personality id, without trusting the wire's
    /// <c>card.sinnerId</c> hint. Official rows use the id encoding; modded identities use the
    /// Lethe mod's <c>characterId</c>. Unknown ids are not treated as ownable so normalization
    /// never deletes an identity whose mod is temporarily missing.
    /// </summary>
    private bool TryPersonalityOwner(int personalityId, out int sinnerId)
    {
        if (_tables.Personality(personalityId) is not null)
        {
            sinnerId = SinnerOf(personalityId);
            return IsKnownSinner(sinnerId);
        }

        var custom = _custom.Find(personalityId);
        if (custom is not null && IsKnownSinner(custom.characterId))
        {
            sinnerId = custom.characterId;
            return true;
        }

        sinnerId = 0;
        return false;
    }

    /// <summary>
    /// A roster slot belongs to one sinner for the whole run. The id of its personality (and of
    /// every E.G.O in it) must therefore name that same owner. Older saves could contain a
    /// personality recruited into the first empty slot without moving the slot's sinnerId; this
    /// restores the invariant: the personality returns to its owner's slot, a stray copy is
    /// dropped, E.G.Os keep their own sinner's slot and foreign-owner E.G.Os are removed.
    /// </summary>
    private void NormalizeRosterIdentity(RunState run)
    {
        // Pick the personality that should stay for each owner. A row that is already correct
        // wins over a misplaced duplicate; otherwise the first misplaced copy is repaired.
        var chosen = new Dictionary<int, (int PersonalityId, int Sync, int Order)>();
        var unknown = new Dictionary<int, (int PersonalityId, int Sync, int Order)>();
        foreach (var slot in run.sinners.OrderBy(s => s.sinnerId))
        {
            if (slot.personalityId == 0) continue;
            if (!TryPersonalityOwner(slot.personalityId, out var owner))
            {
                // Missing mod: keep its data where it is instead of erasing it.
                unknown[slot.sinnerId] = (slot.personalityId, slot.sync, slot.order);
                continue;
            }
            if (!chosen.ContainsKey(owner) || slot.sinnerId == owner)
                chosen[owner] = (slot.personalityId, slot.sync, slot.order);
        }

        foreach (var slot in run.sinners)
        {
            slot.personalityId = 0;
            slot.sync = 0;
            slot.order = 0;
        }

        foreach (var (owner, picked) in chosen)
        {
            var home = run.sinners.FirstOrDefault(s => s.sinnerId == owner);
            if (home is null) continue;
            home.personalityId = picked.PersonalityId;
            home.sync = picked.Sync;
            home.order = picked.Order;
        }

        foreach (var (sinnerId, saved) in unknown)
        {
            var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId && s.personalityId == 0);
            if (slot is null) continue;
            slot.personalityId = saved.PersonalityId;
            slot.sync = saved.Sync;
            slot.order = saved.Order;
        }

        foreach (var slot in run.sinners)
        {
            if (slot.egos is { Count: > 0 })
                slot.egos.RemoveAll(e => SinnerOf(e.egoId) != slot.sinnerId);
            if (slot.personalityId != 0 && slot.egos is not { Count: > 0 })
                slot.egos = new List<WireEgoSlot>
                {
                    new() { egoId = BaseEgoOf(slot.sinnerId), level = 3 },
                };
        }
    }

    /// <summary>Keyword/association labels for a roster member, official or modded, used by
    /// event picks (KEYWORD sync and SWAP-affiliation). Null when neither source knows the id.</summary>
    private (IReadOnlyList<string> Keywords, IReadOnlyList<string> Associations)? LabelsOf(int personalityId)
    {
        if (TryResolvePersonality(personalityId, out var info))
            return (info.Keywords, info.Associations);
        return null;
    }

    /// <summary>
    /// The automatic starter deck. The client validates it against `startPersonalitySelect`
    /// (`autoMaxCount` 4 cards, total cost == `autoBudget` 10) and greys the deck out when the
    /// budget is broken, so a random draw is not good enough: all 1 758 captured decks cost
    /// exactly 10. We therefore draw a *cost composition* first and then one personality per
    /// composition slot, from distinct sinners.
    /// </summary>
    private List<int> PickStarterPersonalities(Rng rng, int count)
    {
        var catalog = _tables.Catalog;
        if (catalog is null) return new List<int>();
        count = Math.Max(1, Math.Min(count, Math.Max(1, AutoMaxCount)));

        var byCost = new Dictionary<int, List<PersonalityRow>>();
        foreach (var row in catalog.personalityList)
        {
            if (!byCost.TryGetValue(row.cost, out var list))
                byCost[row.cost] = list = new List<PersonalityRow>();
            list.Add(row);
        }

        // Every composition of `count` costs that sums to the budget and is reachable from the
        // catalog's own cost buckets.
        var compositions = new List<List<int>>();
        void Walk(List<int> acc, int left, int budget)
        {
            if (left == 0)
            {
                if (budget == 0) compositions.Add(new List<int>(acc));
                return;
            }
            foreach (var cost in byCost.Keys.OrderBy(c => c))
            {
                if (cost > budget) break;
                acc.Add(cost);
                Walk(acc, left - 1, budget - cost);
                acc.RemoveAt(acc.Count - 1);
            }
        }
        Walk(new List<int>(), count, AutoBudget);

        var pool = compositions.Count > 0
            ? compositions
            : new List<List<int>> { Enumerable.Repeat(0, count).ToList() };

        var usedSinners = new HashSet<int>();
        var picked = new List<int>();
        for (var attempt = 0; attempt < 60 && picked.Count == 0; attempt++)
        {
            var composition = rng.Pick(pool);
            var pickedHere = new List<int>();
            var sinners = new HashSet<int>();
            var ok = true;
            foreach (var cost in composition)
            {
                if (!byCost.TryGetValue(cost, out var candidates) || candidates.Count == 0)
                {
                    ok = false;
                    break;
                }
                PersonalityRow? choice = null;
                for (var guard = 0; guard < 40; guard++)
                {
                    var candidate = rng.Pick(candidates);
                    if (!sinners.Add(SinnerOf(candidate.personalityId))) continue;
                    choice = candidate;
                    break;
                }
                if (choice is null)
                {
                    ok = false;
                    break;
                }
                pickedHere.Add(choice.personalityId);
            }
            if (!ok || pickedHere.Count != count) continue;
            picked = pickedHere;
        }

        if (picked.Count > 0) return picked;

        // Last resort: the closest the catalog can get to the budget.
        var fallback = catalog.personalityList
            .OrderBy(p => p.cost)
            .Where(p => usedSinners.Add(SinnerOf(p.personalityId)))
            .Take(count)
            .Select(p => p.personalityId)
            .ToList();
        return fallback;
    }

    // The `startPersonalitySelect` budget numbers are NOT in `schema-craft.json` (the table only
    // carries `autoSelectChanceId: 10023`); they are wire constants, identical in every captured
    // GetLimtoChessInfo, and they are what the client validates a formation against.
    private const int AutoBudget = 10;          // autoBudget
    private const int AutoMaxCount = 4;         // autoMaxCount
    private const int ManualBudget = 6;         // manualBudget
    private const int ManualMaxCount = 4;       // manualMaxCount
    private const int ManualTopCost = 6;        // manualTopCost
    private const int ManualTopCostMaxCount = 1; // manualTopCostMaxCount

    private static List<int> PickFromDecks(RunRecord record, int deckId)
    {
        if (record.decks.Count == 0) return new List<int>();
        // A deckId that is no longer in the list (a new day cleared the batch, or the client
        // kept an old one) must fall back to the newest deck rather than to a random lineup —
        // silently starting something the player did not choose looks like the picker is broken.
        var deck = deckId > 0
            ? record.decks.FirstOrDefault(d => d.deckId == deckId) ?? record.decks[^1]
            : record.decks[^1];
        return deck.personalityIds.ToList();
    }

    private List<WireSinnerSlot> BuildRoster(Rng rng, List<ResolvedPersonality> picks, int sync)
    {
        var sinners = new List<WireSinnerSlot>();
        var sinnerIds = _tables.Main?.sinnerIds is { Count: > 0 } ids
            ? ids
            : Enumerable.Range(1, 12).ToList();
        var bySinner = new Dictionary<int, int>();
        foreach (var pick in picks)
        {
            if (!IsKnownSinner(pick.SinnerId)) continue;
            bySinner.TryAdd(pick.SinnerId, pick.Id);
        }

        var order = 1;
        foreach (var sinnerId in sinnerIds)
        {
            var filled = bySinner.TryGetValue(sinnerId, out var pid);
            // Every captured Start object carries `egos`: exactly one base EGO (20000 + sinner*100
            // + 1) at level 3 for a filled slot (the corpus also shows level 4 for ~9% of them,
            // which is account progression we do not model), and an empty array otherwise.
            sinners.Add(new WireSinnerSlot
            {
                sinnerId = sinnerId,
                personalityId = filled ? pid : 0,
                sync = filled ? sync : 0,
                mp = 0,
                order = filled ? order++ : 0,
                egos = filled
                    ? new List<WireEgoSlot> { new() { egoId = BaseEgoOf(sinnerId), level = 3 } }
                    : new List<WireEgoSlot>(),
            });
        }
        return sinners;
    }

    private static void ApplyBattleReports(RunState run, ReqEndBattle req)
    {
        foreach (var mp in req.mpList ?? new List<ReqMpReport>())
        {
            var sinner = run.sinners.FirstOrDefault(s => s.sinnerId == mp.sinnerId);
            if (sinner is not null) sinner.mp = mp.mp;
        }
        foreach (var order in req.formationOrder ?? new List<ReqFormationOrder>())
        {
            var sinner = run.sinners.FirstOrDefault(s => s.sinnerId == order.sinnerId);
            if (sinner is not null) sinner.order = order.order;
        }
        foreach (var dmg in req.damageList ?? new List<ReqDamageReport>())
        {
            var acc = run.battleDamage.FirstOrDefault(d => d.personalityId == dmg.personalityId);
            if (acc is null)
            {
                acc = new WireDamageSummary { personalityId = dmg.personalityId };
                run.battleDamage.Add(acc);
            }
            acc.battleCount++;
            acc.dealtDamage += dmg.dealtDamage;
            acc.takenDamage += dmg.takenDamage;
            acc.egoDamage += dmg.egoDamage;
            acc.killCount += dmg.killCount;
            acc.clashWinCount += dmg.clashWinCount;
            acc.clashCount += dmg.clashCount;
        }
    }

    // ── dice / reachability ───────────────────────────────────────────────────

    /// <summary>
    /// Draws one die value. The sheet's `faces` drive the weights through <see cref="DiceLaw"/>,
    /// which mirrors them across the value axis to match the corpus (evidence and chi-square
    /// numbers in docs/DRIFT.md D-1).
    /// </summary>
    private int DrawDiceValue(RunState run) => DiceLaw.Draw(run.Rng, _tables.Main?.dice.faces);

    /// <summary>
    /// `图式歪曲` — the extra-roll penalty. `LimtoMapLogic.FreeRollsPerSegment = 5` free rolls
    /// per section (a spent reserve roll does not count), then every further roll appends one
    /// entry to `state.rollPenalties`. Confirmed independently by the corpus: every append
    /// happens on the 6th-or-later roll of its section counted this way.
    /// </summary>
    private void ApplyRollPenalty(RunState run)
    {
        var free = Math.Max(1, _tables.Dials.Roll.FreeRollsPerSegment);
        var used = run.rollCountInSection - run.reserveRollUsedInSection;
        if (used <= free) return;

        var table = _tables.Main?.rollPenaltyList;
        if (table is not { Count: > 0 }) return;

        var bucket = table.FirstOrDefault(r => r.segment == run.section)
                     ?? table[Math.Clamp(run.section - 1, 0, table.Count - 1)];

        var taken = run.rollPenalties ??= new List<WireRollPenalty>();
        var pool = bucket.pool;
        if (_tables.Dials.Roll.RollPenaltyPoolNoRepeat && pool.Count > 1)
        {
            var unused = pool
                .Where(p => !taken.Any(t => t.section == run.section && t.id == p.id))
                .ToList();
            if (unused.Count > 0) pool = unused;
        }

        var pick = run.Rng.Pick(pool);
        var value = pick.min == pick.max ? pick.min : run.Rng.NextInt(pick.min, pick.max + 1);
        taken.Add(new WireRollPenalty { id = pick.id, section = run.section, value = value });
    }

    /// <summary>
    /// The rooms one roll may land on, straight from the captured rolls (10 172 samples):
    ///
    /// * **Room to room**: all 8 982 non-boss rolls offered exactly `{d ≤ value}` *within the
    ///   current section* — including rooms already visited, which 6 784 of them did. A roll is
    ///   "anything at most N steps away", never "anything new": revisiting is a legal move.
    /// * **Standing on a section boss**: all 1 190 boss rolls offered only *next*-section rooms
    ///   within `value` steps — never the boss's own section. The boss is the only way across.
    /// </summary>
    private static List<int> Reachable(RunState run, int value)
    {
        if (run.map is null) return new List<int>();
        var origin = run.map.Room(run.currentRoomId);
        if (origin is null) return new List<int>();

        // Only the section boss crosses: from there the destination set is the next section.
        var targetSection = origin.type == LimtoRoomType.SectionBoss
            ? origin.section + 1
            : origin.section;

        // No boss barrier here: a boss's only same-section neighbour is the REST room, so it can
        // never sit on a shortest path between two same-section rooms, and nothing needs gating
        // to stop a roll from skipping a boss — the section filter below does that.
        var dist = run.map.Distances(origin.id);
        var reachable = dist
            .Where(kv => kv.Key != origin.id && kv.Value <= value)
            .Where(kv => run.map.Room(kv.Key)?.section == targetSection)
            .Select(kv => kv.Key)
            .OrderBy(id => id)
            .ToList();

        // Never hand the client an empty list (a final-boss room has no next section, and a
        // cornered player must still get an option).
        if (reachable.Count == 0)
            return run.map.Neighbours(origin.id).Distinct().OrderBy(id => id).ToList();

        // All 8 982 captured rolls offered at least one *unvisited* room, so an all-visited set
        // is a stall, not a real answer: hand back the nearest unvisited room of the section even
        // when it costs more than the die. The roll is spent either way, and a corner must not
        // dead-lock the run behind the 30-roll section cap.
        if (reachable.Any(id => !run.visitedRoomIds.Contains(id))) return reachable;

        var fresh = dist
            .Where(kv => kv.Key != origin.id && !run.visitedRoomIds.Contains(kv.Key))
            .Where(kv => run.map.Room(kv.Key)?.section == targetSection)
            .ToList();
        if (fresh.Count == 0) return reachable;
        var nearest = fresh.Min(kv => kv.Value);
        return fresh.Where(kv => kv.Value == nearest).Select(kv => kv.Key).OrderBy(id => id).ToList();
    }

    // ── pending builders ──────────────────────────────────────────────────────

    private WirePendingChoice BuildPackOffer(RunState run, RunRoom room)
    {
        var packs = room.packs.Count > 0
            ? room.packs.Select(ClonePack).ToList()
            : new List<WireRoomPack>();
        if (packs.Count == 0)
        {
            var grade = room.packGrade ?? 1;
            var (cards, keep, egoCards, egoKeep) = _tables.PackMix(run.Rng, room.section, false);
            packs = Enumerable.Range(0, _tables.Dials.Scenario.RoomPackListSize)
                .Select(_ => new WireRoomPack
                {
                    packId = 101, grade = grade, personalityCards = cards, personalityKeep = keep,
                    egoCards = egoCards, egoKeep = egoKeep,
                }).ToList();
        }

        var offers = new List<int>();
        var pool = Enumerable.Range(0, packs.Count).ToList();
        run.Rng.Shuffle(pool);
        offers.AddRange(pool.Take(Math.Min(_tables.Dials.Scenario.PackChoiceCount, pool.Count)));

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.PackOffer,
            roomId = room.id,
            selectCount = 1,
            roomPacks = packs,
            offerIndexes = offers,
            shownIndexes = new List<int>(offers),
        };
    }

    /// <summary>
    /// Opens one pack: the personality slots are filled by the printed cost odds, the first
    /// `labelGuaranteeCount` of them (random positions) from the pack's own label pool and the
    /// rest 30% label / 70% whole catalogue, and the E.G.O slots by the per-grade tier table.
    ///
    /// The captured shapes this reproduces (docs/PACK-ODDS.md):
    ///   * keyword packs always carry exactly `min(3, personalityCards)` `LABEL` slots, in
    ///     random positions — a 5-card pack is `RRLLL`/`RLLLR`/`LRLRL`… and never `LLLLL`;
    ///   * affiliation packs carry one guaranteed label card, sinner packs none (their pool is
    ///     the sinner, so every slot is `REST` and still matches);
    ///   * no pack ever repeats a personality (10 894 / 10 894 captured packs).
    /// </summary>
    private WirePendingChoice BuildPack(RunState run, int roomId, WireRoomPack chosen, int packIndex)
    {
        var pack = _tables.PackDefinition(chosen.packId);
        var labelPool = _odds.LabelPool(pack);

        var guarantee = Math.Min(_odds.Guarantee(pack, chosen.grade), chosen.personalityCards);
        var positions = Enumerable.Range(0, chosen.personalityCards).ToList();
        run.Rng.Shuffle(positions);
        var guaranteed = positions.Take(Math.Max(0, guarantee)).ToHashSet();

        var cards = new List<WirePackCard>();
        var slots = new List<WirePackCardSlot>();
        var used = new HashSet<int>();

        for (var i = 0; i < chosen.personalityCards; i++)
        {
            // Guaranteed slots come from the label pool; a free slot of a *keyword* pack keeps a
            // 30% label preference (measured), while an affiliation pack draws free slots from
            // the catalogue and a sinner pack always stays inside its own pool.
            var fromLabel = guaranteed.Contains(i);
            var pool = fromLabel ? labelPool : FreeSlotPool(run, pack);

            var row = _odds.DrawPersonality(run.Rng, pool, chosen.grade, used);
            if (row is null) continue;
            used.Add(row.personalityId);
            cards.Add(new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = row.personalityId,
                sinnerId = SinnerOf(row.personalityId),
                sync = 1,
            });
            slots.Add(new WirePackCardSlot { kind = fromLabel ? "LABEL" : "REST" });
        }

        for (var i = 0; i < chosen.egoCards; i++)
        {
            var egoId = _odds.DrawEgo(run.Rng, pack, chosen.grade, used);
            used.Add(egoId);
            cards.Add(new WirePackCard
            {
                cardType = LimtoCardType.Ego,
                id = egoId,
                sinnerId = SinnerOf(egoId),
            });
            slots.Add(new WirePackCardSlot { kind = "EGO" });
        }

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.Pack,
            roomId = roomId,
            selectCount = chosen.personalityKeep + chosen.egoKeep,
            egoSelectCount = chosen.egoKeep,
            packLabel = new WirePackLabel { packId = chosen.packId, grade = chosen.grade },
            cards = cards,
            packDraw = new WirePackDraw
            {
                packIndex = packIndex,
                personalityCards = chosen.personalityCards,
                personalityKeep = chosen.personalityKeep,
                egoCards = chosen.egoCards,
                egoKeep = chosen.egoKeep,
            },
            cardSlotRerollCost = _tables.Dials.Pack.SwapCostBase,
            cardSlots = slots,
        };
    }

    /// <summary>
    /// The pool a *free* (non-guaranteed) personality slot draws from: a sinner pack stays in
    /// its own pool, a keyword pack prefers its label pool 30% of the time (the measured
    /// split), an affiliation pack draws the plain catalogue.
    /// </summary>
    private List<PersonalityRow> FreeSlotPool(RunState run, PackDefinitionRow? pack)
    {
        if (!PackOdds.HasLabel(pack)) return _odds.PackPool(pack);
        if (PackOdds.IsKeyword(pack) && run.Rng.Chance(Calibration.FreeSlotLabelShare))
            return _odds.LabelPool(pack);
        return _tables.Catalog?.personalityList ?? new List<PersonalityRow>();
    }

    /// <summary>
    /// `ELITE_REWARD`: CHANGE_PERSONALITY (with `EliteSwapChoices` candidate cards),
    /// NEW_PERSONALITY (one card), SHARD (`EliteFragmentAmount`), SKIP. The captured shapes
    /// are exactly this list, in this order.
    /// </summary>
    private WirePendingChoice BuildEliteReward(RunState run, RunRoom room)
    {
        var dials = _tables.Dials.Reward;
        var options = new List<WireRewardOption>();
        foreach (var row in _tables.Main?.eliteRewardOptionList ?? new List<RewardOptionRow>())
        {
            var option = new WireRewardOption { type = row.type, targetCount = row.targetCount };
            switch (row.type)
            {
                case LimtoRewardOptionType.ChangePersonality:
                    option.cards = DrawCards(run, Math.Max(1, dials.EliteSwapChoices));
                    break;
                case LimtoRewardOptionType.NewPersonality:
                    option.cards = DrawCards(run, 1);
                    break;
                case LimtoRewardOptionType.Shard:
                    option.targetCount ??= 1;
                    option.amount = Math.Max(1, dials.EliteFragmentAmount);
                    break;
            }
            options.Add(option);
        }
        if (options.Count == 0) options.Add(new WireRewardOption { type = LimtoRewardOptionType.Skip });

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.EliteReward,
            roomId = room.id,
            selectCount = 1,
            rewardOptions = options,
        };
    }

    /// <summary>
    /// Candidate cards for a non-pack reward (elite `CHANGE_PERSONALITY` / `NEW_PERSONALITY`,
    /// the event's swap effect). These are not a pack: the 4 110 captured candidates spread
    /// over the whole catalogue — every keyword's members appear at the same per-member rate
    /// (~21 each) and no COST 0 card ever appears — so the draw is the catalogue minus the
    /// cost-0 starters, without repeats inside one offer.
    /// </summary>
    private List<WirePackCard> DrawCards(RunState run, int count)
    {
        var pool = (_tables.Catalog?.personalityList ?? new List<PersonalityRow>())
            .Where(p => p.cost > 0)
            .ToList();
        if (pool.Count == 0) pool = _tables.Catalog?.personalityList ?? new List<PersonalityRow>();

        var cards = new List<WirePackCard>();
        var used = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var row = _odds.DrawPersonality(run.Rng, pool, run.section, used) ?? pool[0];
            used.Add(row.personalityId);
            cards.Add(new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = row.personalityId,
                sinnerId = SinnerOf(row.personalityId),
                sync = 1,
            });
        }
        return cards;
    }

    private WirePendingChoice BuildRest(RunState run, RunRoom room)
    {
        var dials = _tables.Dials;
        var options = (_tables.Main?.restOptionList ?? new List<RewardOptionRow>())
            .Select(r => ToOption(r, dials)).ToList();
        if (options.Count == 0)
            options.Add(new WireRewardOption { type = LimtoRewardOptionType.Skip });
        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.Rest,
            roomId = room.id,
            selectCount = 1,
            rewardOptions = options,
        };
    }

    /// <summary>
    /// EVENT. Stage 1 offers the row's options plus a trailing skip (the wire shows 3 options
    /// for two-option rows and 5 for the five-option boss rows). Picking an option that needs
    /// a target opens stage 2 (`eventPick`): the 5 kinds observed in the corpus are SINNER,
    /// SWAP, KEYWORD, EGO and PERSONALITY.
    /// </summary>
    private WirePendingChoice BuildEvent(RunState run, RunRoom room)
    {
        var section = room.section;
        EventRow? row;
        if (room.eventStage is > 0 and var stage)
        {
            // A boss-event room carries the stage it gates; the row is not a random draw.
            row = (_tables.Main?.eventList ?? new List<EventRow>())
                .FirstOrDefault(e => string.Equals(e.kind, "boss", StringComparison.OrdinalIgnoreCase)
                                     && e.bossStage == stage);
            if (row is not null && row.id != 0) run.bossChoice = new WireBossChoice { eventId = row.id };
        }
        else
        {
            var pool = (_tables.Main?.eventList ?? new List<EventRow>())
                .Where(e => e.minSection <= section && section <= e.maxSection)
                .Where(e => !string.Equals(e.kind, "boss", StringComparison.OrdinalIgnoreCase))
                .ToList();
            row = pool.Count > 0 ? run.Rng.Pick(pool) : null;
        }

        var rows = row is null ? new List<EventOptionRow>() : new List<EventOptionRow>(row.optionList);

        // Stage 2 of the boss-event chain has a third option the client's table omits: the
        // stage-3 unlock. Evidence: 8 of 19 captured event-202 states carry 3 options, and the
        // blocked variant is `(202, 1, LOCKED, missingBossKeys ["BLACKCLOUD"])` — i.e. an option
        // that unlocks stage 3 and needs BLACKCLOUD (stage 2's final boss) cleared first.
        if (row is not null && row.id == 202)
        {
            var unlock = (_tables.Main?.eventList ?? new List<EventRow>())
                .FirstOrDefault(e => string.Equals(e.kind, "boss", StringComparison.OrdinalIgnoreCase)
                                     && e.bossStage == 3)
                ?.optionList.FirstOrDefault();
            rows.Insert(Math.Min(1, rows.Count), new EventOptionRow
            {
                id = 20201, label = "unlock stage 3", effect = "BossStageUnlock", unlockStage = 3,
                requiredBossClears = new List<string> { "BLACKCLOUD" },
            });
            _ = unlock;
        }

        var options = new List<WireEventOptionView>();
        foreach (var opt in rows)
        {
            var view = new WireEventOptionView();
            if (opt.hardshipTier is { } tier) view.hardship = MakeHardship(section, tier);
            view.blockReason = BlockReasonFor(run, opt, out var missing);
            if (missing is { Count: > 0 }) view.missingBossKeys = missing;
            options.Add(view);
        }
        // A trailing empty option is the skip; boss rows have no skip.
        if (row is null || !string.Equals(row.kind, "boss", StringComparison.OrdinalIgnoreCase))
            options.Add(new WireEventOptionView());
        if (options.Count == 0) options.Add(new WireEventOptionView());

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.Event,
            roomId = room.id,
            selectCount = 1,
            eventId = row?.id ?? 0,
            eventOptions = options,
        };
    }

    private WirePendingChoice BuildSectionBossReward(RunState run, RunRoom room)
    {
        var row = _tables.SectionBossReward(run.section);
        row ??= _tables.Main?.sectionBossRewardList.LastOrDefault();

        // Only the options that carry a `pack` are offered: each one resolves into a PACK
        // choice, and that is what the wire shows — exactly 2 options per reward
        // (2232 option objects over 1116 captured SECTION_BOSS_REWARD states), both with a
        // `pack`, never GIFT_ENHANCE / UNIVERSAL_SHARD (gifts are disabled in the dials).
        var rows = row?.optionList.Where(o => o.pack is not null).ToList()
                   ?? new List<RewardOptionRow>();
        if (rows.Count == 0) rows = row?.optionList ?? new List<RewardOptionRow>();

        var options = rows.Select(r => ToOption(r, _tables.Dials)).ToList();
        if (options.Count == 0)
            options.Add(new WireRewardOption { type = LimtoRewardOptionType.Skip });

        run.reserveRoll += row?.reserveRoll ?? 0;

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.SectionBossReward,
            roomId = room.id,
            selectCount = 1,
            giftIds = new List<int>(),
            rewardOptions = options,
        };
    }

    /// <summary>The two candidate cards a temptation slot offers, matching its kind.</summary>
    private List<WirePackCard> TemptationCards(Rng rng, RunState run, string kind)
    {
        var catalog = _tables.Catalog;
        var cards = new List<WirePackCard>();
        if (catalog is null) return cards;

        var joined = run.sinners.Where(s => s.personalityId != 0).Select(s => s.sinnerId).ToHashSet();
        var wantsEmpty = string.Equals(kind, "EMPTY_SINNER", StringComparison.OrdinalIgnoreCase);
        var wantsJoined = string.Equals(kind, "JOINED_SINNER", StringComparison.OrdinalIgnoreCase);

        var candidates = catalog.personalityList
            .Where(p => wantsEmpty ? !joined.Contains(SinnerOf(p.personalityId))
                : wantsJoined ? joined.Contains(SinnerOf(p.personalityId))
                : true)
            .ToList();
        if (candidates.Count == 0) candidates = catalog.personalityList.ToList();

        var used = new HashSet<int>();
        for (var guard = 0; guard < 60 && cards.Count < 2 && candidates.Count > 0; guard++)
        {
            var row = rng.Pick(candidates);
            if (!used.Add(row.personalityId)) continue;
            // A personality card on the wire is {cardType, id: personalityId, sinnerId, sync}.
            cards.Add(new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = row.personalityId,
                sinnerId = SinnerOf(row.personalityId),
                sync = 1,
            });
        }
        return cards;
    }

    private WireTemptation BuildTemptation(RunState run, RunRoom room)
    {
        var row = (_tables.Main?.temptationList ?? new List<TemptationRow>())
            .FirstOrDefault(t => t.sections.Contains(room.section));
        var slots = new List<WireTemptationSlot>();
        if (row is not null)
        {
            foreach (var slot in row.slotList)
            {
                // Each captured slot carries exactly two cards (804 of 804):
                //   EMPTY_SINNER  (rollCost 2) -> sinners with no personality yet
                //   JOINED_SINNER (rollCost 1) -> sinners already in the formation
                //   ANY_SINNER    (rollCost 0) -> any sinner
                var wire = new WireTemptationSlot
                {
                    kind = slot.kind,
                    rollCost = slot.rollCost,
                    cards = TemptationCards(new Rng(run.rngState), run, slot.kind),
                };
                slots.Add(wire);
            }
        }
        if (slots.Count == 0) slots.Add(new WireTemptationSlot { kind = "EMPTY_SINNER", rollCost = 2 });

        return new WireTemptation
        {
            roomId = room.id,
            type = row?.type ?? "DEFAULT",
            slots = slots,
        };
    }

    /// <summary>
    /// Fills the amounts the wire always carries but the reward-option table mostly omits:
    /// REST REROLL_CHANCE = `RestRerollBonus` (2) and FREE_ROLL = `RestFreeRolls` (1),
    /// section-boss REROLL_CHANCE = `BossRerollAmount` (3), SYNC_UP = 1 with
    /// `SmallSyncCap`/`GenericMaxTargetSync` as `maxTargetSync`. All observed verbatim.
    /// </summary>
    private static WireRewardOption ToOption(RewardOptionRow row, Static.DialsBundle dials) => new()
    {
        type = row.type,
        targetCount = row.targetCount,
        amount = row.amount ?? row.type switch
        {
            LimtoRewardOptionType.RerollChance => dials.Reward.BossRerollAmount,
            LimtoRewardOptionType.FreeRoll => dials.Reward.RestFreeRolls,
            LimtoRewardOptionType.SyncUp => 1,
            LimtoRewardOptionType.UniversalShard => 1,
            LimtoRewardOptionType.Shard => Math.Max(1, dials.Reward.EliteFragmentAmount),
            LimtoRewardOptionType.GiftEnhance => 1,
            _ => null,
        },
        maxTargetSync = row.maxTargetSync ?? (row.type == LimtoRewardOptionType.SyncUp
            ? dials.Scenario.MaxSync
            : null),
        pack = row.pack,
    };

    private WireHardship MakeHardship(int section, int tier)
    {
        var table = _tables.Main?.hardshipTable;
        var idx = Math.Clamp(tier, 1, Math.Max(1, table?.hpPct.Count ?? 1)) - 1;
        var axis = tier % 2 == 1 ? "hp" : "dmg";
        var list = axis == "hp" ? table?.hpPct : table?.dmgPct;
        var percent = list is { Count: > 0 } && idx < list.Count ? list[idx] : 10.0;
        return new WireHardship { axis = axis, percent = percent };
    }

    // ── card drawing / roster mutation ────────────────────────────────────────

    private void TakePersonality(RunState run, WirePackCard card, List<int>? dropSinnerIds)
    {
        NormalizeRosterIdentity(run);
        // `card.id` owns the identity; a stale card.sinnerId must not plant a personality in a
        // different sinner's row and then seed that row's base E.G.O into the wrong unit.
        if (!TryPersonalityOwner(card.id, out var sinnerId)) return;
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId);
        if (slot is null) return;

        // `RosterCapBySegment` (5/7/9/12/12): a card may only *join* while the roster is under
        // the current segment's cap. Replacing or upgrading an existing member is always fine.
        // Without the cap the whole 12-slot roster could be filled from section 1, which made
        // the early game much stronger than the wire's.
        if (slot.personalityId == 0 &&
            run.sinners.Count(s => s.personalityId != 0) >= RosterCap(run)) return;

        if (slot.personalityId == card.id)
        {
            slot.sync = Math.Min(MaxSync, slot.sync + (card.sync ?? 1));
            run.packStats.replaceCount++;
            run.replaceHistory.Add(new WireReplaceHistory
            {
                sinnerId = slot.sinnerId, cardType = LimtoCardType.Personality,
                fromId = card.id, toId = card.id,
            });
            return;
        }

        run.packStats.replaceCount++;
        run.replaceHistory.Add(new WireReplaceHistory
        {
            sinnerId = slot.sinnerId, cardType = LimtoCardType.Personality,
            fromId = slot.personalityId, toId = card.id,
        });
        slot.personalityId = card.id;
        slot.sync = Math.Clamp(card.sync ?? 1, 1, MaxSync);
        slot.egos?.RemoveAll(e => SinnerOf(e.egoId) != slot.sinnerId);
        if (slot.egos is not { Count: > 0 })
            slot.egos = new List<WireEgoSlot> { new() { egoId = BaseEgoOf(slot.sinnerId), level = 3 } };
        if (slot.order == 0)
            slot.order = run.sinners
                .Where(s => s.order > 0)
                .Select(s => s.order)
                .DefaultIfEmpty(0)
                .Max() + 1;
    }

    /// <summary>`RosterCapBySegment` for the current segment (last entry past the table).</summary>
    private int RosterCap(RunState run)
    {
        var caps = _tables.Dials.Scenario.RosterCapBySegment;
        if (caps is not { Count: > 0 }) return int.MaxValue;
        var idx = Math.Clamp(run.section - 1, 0, caps.Count - 1);
        return caps[idx];
    }

    private void ConvertToShard(RunState run, WirePackCard card)
    {
        if (!TryPersonalityOwner(card.id, out var sinnerId)) return;
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId);
        if (slot is not null) slot.shard += 1;
    }

    private void EquipEgo(RunState run, WirePackCard card)
    {
        NormalizeRosterIdentity(run);
        // E.G.O ids use the official owner encoding; card.sinnerId is only a wire hint and may
        // be stale. Equipping by the id keeps Yi Sang's 20101 out of Ryoshu's E.G.O list.
        var sinnerId = SinnerOf(card.id);
        if (!IsKnownSinner(sinnerId)) return;
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId);
        if (slot is null) return;
        slot.egos?.RemoveAll(e => SinnerOf(e.egoId) != slot.sinnerId);
        if (slot.egos is { } owned && owned.Any(e => e.egoId == card.id)) return;
        (slot.egos ??= new List<WireEgoSlot>()).Add(new WireEgoSlot { egoId = card.id, level = _unownedLevel });
    }

    /// <summary>The base EGO id for a sinner: 20N01 (20201 for sinner 2, 21201 for 12).</summary>
    private static int BaseEgoOf(int sinnerId) => 20000 + sinnerId * 100 + 1;

    private static int _unownedLevel = 1;
    private const int MaxSync = 4;

    private Reply? ApplyRewardOption(RunState run, List<WireRewardOption>? options, int index)
    {
        if (options is null || options.Count == 0) return null;
        if (index < 0 || index >= options.Count)
            return Reply.Fail(LimtoError.InvalidState, $"option {index} out of range");
        ApplyOption(run, options[index], null);
        return null;
    }

    /// <summary>
    /// Applies one reward option and records what it did in the response's `result` block.
    /// CHANGE_PERSONALITY / NEW_PERSONALITY carry their candidate cards on the option itself
    /// (elite reward) and are resolved by `cardIndex` in <see cref="ApplyEliteReward"/>.
    /// </summary>
    private void ApplyOption(RunState run, WireRewardOption option, List<int>? targets)
    {
        var amount = option.amount ?? 1;
        switch (option.type)
        {
            case LimtoRewardOptionType.RerollChance:
                run.rerollChance += amount;
                break;
            case LimtoRewardOptionType.FreeRoll:
                run.reserveRoll += amount;
                break;
            case LimtoRewardOptionType.MpRecover:
                foreach (var sinner in run.sinners.Where(s => s.personalityId != 0))
                    sinner.mp = ClampMp(sinner.mp + amount);
                break;
            case LimtoRewardOptionType.SyncUp:
                SyncUp(run, targets, amount);
                break;
            case LimtoRewardOptionType.UniversalShard:
                run.universalShard += amount;
                break;
            case LimtoRewardOptionType.Shard:
                foreach (var sinnerId in targets ?? new List<int>())
                {
                    var sinner = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId);
                    if (sinner is null) continue;
                    sinner.shard += amount;
                    _outcome.shardSyncUps.Add(new WireShardSyncUp
                    {
                        sinnerId = sinner.sinnerId, count = amount, universalShard = run.universalShard,
                    });
                }
                break;
            case LimtoRewardOptionType.GiftEnhance:
                if (run.gifts.Count > 0) run.gifts[0].enhance += amount;
                break;
            default:
                // SKIP: nothing to apply.
                break;
        }
    }

    /// <summary>
    /// ELITE_REWARD: CHANGE_PERSONALITY swaps the roster slot for the chosen candidate,
    /// NEW_PERSONALITY recruits it, SHARD banks fragments, SKIP does nothing. The candidate
    /// cards travel on the option, so `cardIndex` is enough to resolve the pick.
    /// </summary>
    private Reply? ApplyEliteReward(RunState run, WirePendingChoice pending, int optionIndex,
        ReqSelectChoice req)
    {
        var options = pending.rewardOptions ?? new List<WireRewardOption>();
        if (optionIndex < 0 || optionIndex >= options.Count)
            return Reply.Fail(LimtoError.InvalidState, $"option {optionIndex} out of range");

        var option = options[optionIndex];
        switch (option.type)
        {
            case LimtoRewardOptionType.ChangePersonality:
            case LimtoRewardOptionType.NewPersonality:
            {
                var cards = option.cards ?? new List<WirePackCard>();
                if (cards.Count == 0) return null;
                var pick = Math.Clamp(req.cardIndex ?? 0, 0, cards.Count - 1);
                TakePersonality(run, cards[pick], req.rosterDropSinnerIds);
                run.packStats.replaceCount++;
                _outcome.cards.Add(new WireOutcomeCard
                {
                    cardType = cards[pick].cardType,
                    id = cards[pick].id,
                    sinnerId = cards[pick].cardType == LimtoCardType.Personality
                        ? (TryPersonalityOwner(cards[pick].id, out var owner) ? owner : cards[pick].sinnerId)
                        : SinnerOf(cards[pick].id),
                    sync = cards[pick].sync,
                    outcome = option.type == LimtoRewardOptionType.ChangePersonality
                        ? "CHANGE" : "NEW",
                    refundShard = 0,
                });
                break;
            }
            case LimtoRewardOptionType.Shard:
                ApplyOption(run, option, req.targetSinnerIds);
                break;
            default:
                ApplyOption(run, option, req.targetSinnerIds);
                break;
        }
        return null;
    }

    private void SyncUp(RunState run, List<int>? targets, int amount)
    {
        var cap = Math.Max(1, _tables.Dials.Scenario.MaxSync);
        var pool = targets is { Count: > 0 }
            ? run.sinners.Where(s => targets.Contains(s.sinnerId))
            : run.sinners.Where(s => s.personalityId != 0);
        foreach (var sinner in pool)
        {
            var before = sinner.sync;
            sinner.sync = Math.Clamp(sinner.sync + amount, 0, cap);
            if (sinner.sync != before)
                _outcome.syncUps.Add(new WireSyncUpRecord
                {
                    sinnerId = sinner.sinnerId, fromSync = before, toSync = sinner.sync,
                });
        }
    }

    /// <summary>
    /// EVENT handling, both stages.
    ///
    /// Stage 1: choosing an option banks its hardship (the `TwoAxis` model gives every option
    /// `{axis: hp|dmg, percent}`). If the row's option has a target-pick effect, stage 2 opens
    /// as another EVENT pending carrying `eventPick` with the candidate list — the corpus
    /// shows SINNER / SWAP / KEYWORD / EGO / PERSONALITY. Otherwise the choice resolves here.
    ///
    /// The trailing empty option is the skip: it draws a `skipPenaltyList` row.
    /// </summary>
    private Reply AcceptEvent(RunState run, ReqSelectChoice req, int optionIndex)
    {
        var pending = run.pending!;
        var options = pending.eventOptions ?? new List<WireEventOptionView>();
        if (optionIndex < 0 || optionIndex >= options.Count)
            return Reply.Fail(LimtoError.InvalidState, $"option {optionIndex} out of range");

        // Stage 2: the pending already carries the pick from stage 1.
        if (pending.eventPick is { } pick)
        {
            ApplyEventPick(run, pending, pick, req.selectedIndexes ?? new List<int>());
            FinishChoice(run);

            // `PackKeyword` asks for a keyword and *then* opens a pack of it.
            var pickedRow = FindEventRow(pending.eventId);
            if (pickedRow is not null && pick.optionIndex is { } oi
                && oi >= 0 && oi < pickedRow.optionList.Count
                && OpensPack(pickedRow.optionList[oi]))
            {
                var band = Math.Clamp(run.section, 1, 6);
                var pack = PickPackForReward(run,
                    new WireRewardPack { minGrade = 1, maxGrade = band }, null);
                run.pending = BuildPack(run, pending.roomId, pack, 0);
                run.seq++;
            }
            return ChoiceReply(run);
        }

        var option = options[optionIndex];
        var row = FindEventRow(pending.eventId);
        var chosen = row is not null && optionIndex < row.optionList.Count
            ? row.optionList[optionIndex]
            : null;

        if (option.hardship is { } hardship && chosen is not null)
        {
            run.hardships.Add(new WireHardship
            {
                eventId = pending.eventId ?? 0, axis = hardship.axis, percent = hardship.percent,
            });
        }
        else if (chosen is null)
        {
            // Skip option: `skipPenaltyList` is a weighted random drawback.
            ApplySkipPenalty(run);
            FinishChoice(run);
            return ChoiceReply(run);
        }

        if (chosen is not null && ApplyBossOption(run, chosen, pending))
        {
            FinishChoice(run);
            return ChoiceReply(run);
        }

        var spec = chosen is null ? null : EventPickFor(run, chosen, optionIndex);
        if (spec is not null)
        {
            pending.eventOptions = options;
            pending.eventPick = spec;
            run.seq++;
            return ChoiceReply(run);
        }

        if (chosen is not null) ApplyEventEffect(run, chosen);

        // `PackRandom` / `PackKeyword` / `PackGradeOpen` open a pack on the event's own room;
        // the corpus shows EVENT -> PACK as the next pending in 110 captured transitions.
        if (chosen is not null && OpensPack(chosen))
        {
            var band = Math.Clamp(run.section, 1, 6);
            var pack = PickPackForReward(run, new WireRewardPack { minGrade = 1, maxGrade = band }, null);
            run.pending = BuildPack(run, pending.roomId, pack, 0);
            run.seq++;
            return ChoiceReply(run);
        }

        FinishChoice(run);
        return ChoiceReply(run);
    }

    /// <summary>
    /// Boss-event options: `FinalBoss` picks the final encounter, `BossStageUnlock` opens the
    /// next stage, `BossDecline` refuses. Returns true when the option was a boss option (so
    /// the caller skips the generic path).
    ///
    /// Placement follows `SectionRules.BOSS_EVENT`: a stage room is a NEW/REPLACED room next
    /// to the segment's REST, so `PlaceBossEventRoom` retypes a NORMAL room at distance 1 from
    /// that REST (falling back to the nearest NORMAL) in the stage's own section.
    /// </summary>
    private bool ApplyBossOption(RunState run, EventOptionRow option, WirePendingChoice pending)
    {
        switch (option.effect)
        {
            case "FinalBoss" when option.finalBossKey is { Length: > 0 } key:
                run.finalBossKey = key;
                run.bossChoice = new WireBossChoice { eventId = pending.eventId ?? 0 };
                RetagFinalBoss(run, key);
                if (option.segmentBossKey is { Length: > 0 } segmentKey)
                    ApplySegmentBossOverride(run, segmentKey, option.segmentBossSegment ?? 0);
                if (option.segmentSetPoolKey is { Length: > 0 } poolKey)
                {
                    run.sectionSetPoolKey = poolKey;
                    run.sectionSetPoolSection = option.segmentSetPoolSegment ?? run.section;
                }
                return true;

            case "BossStageUnlock":
            {
                var want = option.unlockStage ?? 0;
                if (want > 0 && HasBossClears(run, option.requiredBossClears))
                {
                    run.bossStageUnlocked = Math.Max(run.bossStageUnlocked, want);
                    run.bossChoice = new WireBossChoice { eventId = pending.eventId ?? 0 };
                    PlaceBossEventRoom(run, want);
                }
                return true;
            }

            case "BossDecline":
                run.bossDeclined = true;
                run.bossChoice = new WireBossChoice { eventId = pending.eventId ?? 0 };
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Why an option cannot be taken, in the two words the wire uses: `LOCKED` (its
    /// prerequisite is missing — `missingBossKeys` says which boss) and `NOT_ENOUGH_REROLL`
    /// (it spends a reroll chance and the run has none). Null when the option is available.
    /// </summary>
    private string? BlockReasonFor(RunState run, EventOptionRow option,
        out List<string>? missingBossKeys)
    {
        missingBossKeys = null;

        var unmet = option.requiredBossClears?
            .Where(key => run.bossClearsAtStart.FirstOrDefault(b => b.bossKey == key)
                          is not { state: "CLEAR" })
            .ToList();
        if (unmet is { Count: > 0 })
        {
            missingBossKeys = unmet;
            return BlockReason.Locked;
        }

        // `RerollToGeneric` and the pack-grade opener both spend one reroll chance: 34 of the
        // captured event-8 states have exactly those two options blocked with this reason.
        var spendsReroll = option.effect is "RerollToGeneric" or "PackGradeOpen";
        if (spendsReroll && run.rerollChance <= 0) return BlockReason.NotEnoughReroll;

        // Recruiting needs a free slot: `RosterCapBySegment` is the same cap `TakePersonality`
        // enforces, so the option must read as blocked rather than silently do nothing.
        if (option.effect is { } eff && eff.StartsWith("Recruit", StringComparison.Ordinal)
            && run.sinners.Count(s => s.personalityId != 0) >= RosterCap(run))
            return BlockReason.Locked;

        // A pick whose candidate list would be empty is unplayable.
        if (option.effect is { Length: > 0 } effect
            && EventPickFor(run, option, 0) is { } pick
            && (pick.ids is not { Count: > 0 } && pick.keys is not { Count: > 0 }))
            return BlockReason.Locked;

        return null;
    }

    /// <summary>Event effects that hand the player a pack instead of a flat resource.</summary>
    private static bool OpensPack(EventOptionRow option) => option.effect
        is "PackRandom" or "PackKeyword" or "PackGradeOpen";

    /// <summary>Records that the run met a final boss without clearing it yet.</summary>
    private static void MarkBossEncounter(RunState run, string? bossKey)
    {
        if (string.IsNullOrEmpty(bossKey)) return;
        var row = run.bossClearsAtStart.FirstOrDefault(b => b.bossKey == bossKey);
        if (row is null)
            run.bossClearsAtStart.Add(new WireBossClear { bossKey = bossKey, state = "ENCOUNTER", count = 0 });
    }

    /// <summary>Records a final-boss clear; the account record picks it up on Acquire.</summary>
    private static void MarkBossClear(RunState run, string? bossKey)
    {
        if (string.IsNullOrEmpty(bossKey)) return;
        var row = run.bossClearsAtStart.FirstOrDefault(b => b.bossKey == bossKey);
        if (row is null)
            run.bossClearsAtStart.Add(new WireBossClear { bossKey = bossKey, state = "CLEAR", count = 1 });
        else
        {
            row.state = "CLEAR";
            row.count += 1;
        }
    }

    private bool HasBossClears(RunState run, List<string>? keys)
    {
        if (keys is not { Count: > 0 }) return true;
        foreach (var key in keys)
        {
            var clear = run.bossClearsAtStart.FirstOrDefault(b => b.bossKey == key);
            if (clear is null || clear.state != "CLEAR") return false;
        }
        return true;
    }

    /// <summary>Points the final-boss room at the chosen encounter's enemy set.</summary>
    private void RetagFinalBoss(RunState run, string key)
    {
        if (run.map is null) return;
        var row = (_tables.Main?.finalBossList ?? new List<FinalBossRow>())
            .FirstOrDefault(b => string.Equals(b.key, key, StringComparison.Ordinal));
        var room = run.map.rooms.FirstOrDefault(r => r.type == LimtoRoomType.FinalBoss);
        if (room is null) return;
        room.bossKey = key;
        if (row is not null) room.enemySetId = row.enemySetId;
    }

    /// <summary>`sectionBossOverrides`: a final-boss key can also be installed as a *segment*
    /// boss (`segmentBossKey`/`segmentBossSegment`), which the wire reports as
    /// `{bossKey, section}` and shows as that section's boss enemy set.</summary>
    private void ApplySegmentBossOverride(RunState run, string key, int section)
    {
        if (run.map is null || section <= 0) return;
        var row = (_tables.Main?.finalBossList ?? new List<FinalBossRow>())
            .FirstOrDefault(b => string.Equals(b.key, key, StringComparison.Ordinal));
        if (row is null) return;

        run.sectionBossOverrides.RemoveAll(o => o.section == section);
        run.sectionBossOverrides.Add(new WireSectionBossOverride { bossKey = key, section = section });

        var room = run.map.rooms.FirstOrDefault(r => r.section == section
            && (r.type == LimtoRoomType.SectionBoss || r.type == LimtoRoomType.FinalBoss));
        if (room is null) return;
        room.bossKey = key;
        room.enemySetId = row.enemySetId;
    }

    /// <summary>Places a stage's boss-event room next to the segment's REST, per
    /// `SectionRules.BOSS_EVENT.placement` (distance 1, REPLACE a NORMAL room).</summary>
    private void PlaceBossEventRoom(RunState run, int stage)
    {
        if (run.map is null) return;
        var rule = (_tables.Dials.Map.SectionRules ?? new List<SectionRule>())
            .FirstOrDefault(r => string.Equals(r.type, "BOSS_EVENT", StringComparison.Ordinal)
                                 && r.stage == stage);
        var section = rule?.sections is { Count: 2 } s ? s[0] : run.section;

        var rest = run.map.rooms.FirstOrDefault(r => r.section == section
                                                     && r.type == LimtoRoomType.Rest);
        var dist = rest is null ? null : run.map.Distances(rest.id);

        List<RunRoom> Pool(Func<RunRoom, bool> keep) => run.map.rooms
            .Where(r => r.section == section && keep(r))
            .OrderBy(r => dist is not null && dist.TryGetValue(r.id, out var d) ? d : int.MaxValue)
            .ThenBy(r => r.id)
            .ToList();

        // Same fallback as generation: a NORMAL room is preferred, but a section that the rule
        // pass filled with ELITE/TEMPTATION still has to host the gated stage room.
        var candidates = Pool(r => r.type == LimtoRoomType.Normal);
        if (candidates.Count == 0)
            candidates = Pool(r => r.type is LimtoRoomType.Elite or LimtoRoomType.Temptation
                                         or LimtoRoomType.Event);
        if (candidates.Count == 0) return;

        var target = candidates[0];
        target.type = LimtoRoomType.Event;
        target.eventStage = stage;
        target.enemySetId = null;
        target.packGrade = null;
        target.packs.Clear();

    }

    private EventRow? FindEventRow(int? eventId) =>
        eventId is { } id
            ? (_tables.Main?.eventList ?? new List<EventRow>()).FirstOrDefault(e => e.id == id)
            : null;

    /// <summary>Maps an event option's `effect` onto the pick kind the client renders.</summary>
    private WireEventPick? EventPickFor(RunState run, EventOptionRow option, int optionIndex)
    {
        var effect = option.effect ?? "";
        if (EventPickKinds.KindFor(effect) is not { } kind) return null;
        var count = option.count ?? 1;

        var candidates = Math.Max(1, (int)(option.candidates ?? count));
        var pick = new WireEventPick { kind = kind, optionIndex = optionIndex, ids = new List<int>() };

        switch (kind)
        {
            case "KEYWORD":
                // The keyword pool is the catalog's own keyword set; ties follow the dial order.
                pick.keys = KeywordPool(run).Take(candidates).ToList();
                break;
            case "SINNER":
                // The corpus is unambiguous here: SINNER picks carry *sinner* ids
                // (11, 4, 1, 10, ...), not personality ids.
                pick.ids = run.sinners.Where(s => s.personalityId != 0)
                    .Select(s => s.sinnerId).Take(candidates).ToList();
                break;
            case "SWAP":
            {
                var drawn = DrawCards(run, candidates);
                pick.ids = drawn.Select(c => c.id).ToList();
                break;
            }
            case "EGO":
            {
                var owned = run.sinners.Where(s => s.egos is { Count: > 0 })
                    .SelectMany(s => s.egos!).Select(e => e.egoId).ToHashSet();
                pick.ids = (_tables.Catalog?.egoIds ?? new List<int>())
                    .Where(id => !owned.Contains(id)).Take(Math.Max(1, candidates)).ToList();
                break;
            }
            case "PERSONALITY" when effect.StartsWith("Recruit", StringComparison.Ordinal):
            {
                // Recruitment offers *new* personalities, and the pick carries the keyword
                // they share (the corpus shows `keyword` on exactly the PERSONALITY picks).
                var keyword = run.Rng.Pick(KeywordPool(run).ToList());
                pick.keyword = keyword;
                var roster = run.sinners.Where(s => s.personalityId != 0)
                    .Select(s => s.personalityId).ToHashSet();
                // A sinner can hold only one personality, so a recruit must be for a sinner who
                // has none yet — otherwise the "join" would silently be a replacement.
                var takenSinners = run.sinners.Where(s => s.personalityId != 0)
                    .Select(s => s.sinnerId).ToHashSet();
                pick.ids = (_tables.Catalog?.personalityList ?? new List<PersonalityRow>())
                    .Where(p => p.keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)
                                && !roster.Contains(p.personalityId)
                                && !takenSinners.Contains(SinnerOf(p.personalityId)))
                    .Select(p => p.personalityId)
                    .Take(Math.Max(1, candidates))
                    .ToList();
                break;
            }
            default:
                pick.ids = run.sinners.Where(s => s.personalityId != 0)
                    .Select(s => s.personalityId).Take(candidates).ToList();
                break;
        }
        return pick;
    }

    private List<string> KeywordPool(RunState run)
    {
        var order = _tables.Dials.Reward.KeywordPoolTieOrder;
        if (order is { Count: > 0 }) return new List<string>(order);
        return (_tables.Catalog?.personalityList ?? new List<PersonalityRow>())
            .SelectMany(p => p.keywords)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    private void ApplyEventPick(RunState run, WirePendingChoice pending, WireEventPick pick,
        List<int> selected)
    {
        if (selected.Count == 0 && pick.ids is { Count: > 0 } && pick.kind is "SINNER" or "PERSONALITY")
            selected = new List<int> { 0 };
        foreach (var idx in selected)
        {
            switch (pick.kind)
            {
                case "EGO":
                {
                    var ids = pick.ids;
                    if (ids is null || idx < 0 || idx >= ids.Count) continue;
                    EquipEgo(run, new WirePackCard
                    {
                        cardType = LimtoCardType.Ego, id = ids[idx], sinnerId = SinnerOf(ids[idx]),
                    });
                    break;
                }
                case "KEYWORD":
                {
                    // A keyword pick raises every roster member that carries it.
                    var keys = pick.keys;
                    if (keys is null || idx < 0 || idx >= keys.Count) continue;
                    var keyword = keys[idx];
                    foreach (var sinner in run.sinners.Where(s => s.personalityId != 0))
                    {
                        var labels = LabelsOf(sinner.personalityId);
                        if (labels is null) continue;
                        if (!labels.Value.Keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase))
                            continue;
                        var before = sinner.sync;
                        sinner.sync = Math.Clamp(sinner.sync + 1, 0, MaxSync);
                        if (sinner.sync != before)
                            _outcome.syncUps.Add(new WireSyncUpRecord
                            {
                                sinnerId = sinner.sinnerId, fromSync = before, toSync = sinner.sync,
                            });
                    }
                    break;
                }
                case "SWAP":
                {
                    var ids = pick.ids;
                    if (ids is null || idx < 0 || idx >= ids.Count) continue;
                    var card = new WirePackCard
                    {
                        cardType = LimtoCardType.Personality, id = ids[idx], sinnerId = SinnerOf(ids[idx]),
                        sync = 1,
                    };
                    TakePersonality(run, card, null);
                    break;
                }
                case "PERSONALITY":
                {
                    var ids = pick.ids;
                    if (ids is null || idx < 0 || idx >= ids.Count) continue;
                    var sinner = run.sinners.FirstOrDefault(s => s.personalityId == ids[idx]);
                    if (sinner is null)
                    {
                        // Not on the roster: this is a recruitment, so the pick must join.
                        TakePersonality(run, new WirePackCard
                        {
                            cardType = LimtoCardType.Personality, id = ids[idx],
                            sinnerId = SinnerOf(ids[idx]), sync = 1,
                        }, null);
                        continue;
                    }
                    var before = sinner.sync;
                    sinner.sync = Math.Clamp(sinner.sync + _tables.Dials.Scenario.GenericSyncAmount,
                        0, Math.Max(1, _tables.Dials.Scenario.MaxSync));
                    _outcome.syncUps.Add(new WireSyncUpRecord
                    {
                        sinnerId = sinner.sinnerId, fromSync = before, toSync = sinner.sync,
                    });
                    break;
                }
                case "SINNER":
                {
                    // `SwapAffiliation*`: the picked *sinner* has their personality replaced by
                    // one from a different association.
                    var ids = pick.ids;
                    if (ids is null || idx < 0 || idx >= ids.Count) continue;
                    var sinner = run.sinners.FirstOrDefault(s => s.sinnerId == ids[idx]);
                    if (sinner is null || sinner.personalityId == 0) continue;
                    var current = LabelsOf(sinner.personalityId);
                    var roster = run.sinners.Select(s => s.personalityId).ToHashSet();
                    var pool = (_tables.Catalog?.personalityList ?? new List<PersonalityRow>())
                        .Where(p => !roster.Contains(p.personalityId))
                        .Where(p => SinnerOf(p.personalityId) == sinner.sinnerId)
                        .Where(p => current is null || !p.associations.Intersect(
                            current.Value.Associations, StringComparer.OrdinalIgnoreCase).Any())
                        .ToList();
                    if (pool.Count == 0) continue;
                    var next = run.Rng.Pick(pool);
                    var from = sinner.personalityId;
                    sinner.personalityId = next.personalityId;
                    sinner.sync = 1;
                    run.packStats.replaceCount++;
                    run.replaceHistory.Add(new WireReplaceHistory
                    {
                        sinnerId = sinner.sinnerId, cardType = LimtoCardType.Personality,
                        fromId = from, toId = next.personalityId,
                    });
                    _outcome.swaps.Add(new WireSwap
                    {
                        sinnerId = sinner.sinnerId, fromPersonalityId = from,
                        fromSync = 1, personalityId = next.personalityId, sync = sinner.sync,
                    });
                    break;
                }
                default:
                    break;
            }
        }
        pending.eventPick = null;
    }

    /// <summary>Positive side of an event option that needs no target pick.</summary>
    private void ApplyEventEffect(RunState run, EventOptionRow option)
    {
        var effect = option.effect ?? "";
        if (effect.Contains("RerollToGeneric", StringComparison.Ordinal))
        {
            var ratio = Math.Max(1, _tables.Dials.Events.RerollToGenericRatio);
            if (run.rerollChance > 0)
            {
                run.rerollChance--;
                run.packStats.rerollChanceSpent++;
            }
            run.universalShard += Math.Max(0, run.rerollChance / ratio);
            return;
        }
        if (effect.Contains("Pack", StringComparison.Ordinal))
        {
            // PACK_GRADE_OPEN / PACK_RANDOM / PACK_KEYWORD resolve into a PACK choice; the
            // caller opens it through the normal pack path. Only the grade opener costs a
            // reroll chance (the wire blocks exactly it and RerollToGeneric with
            // NOT_ENOUGH_REROLL).
            if (effect == "PackGradeOpen" && run.rerollChance > 0)
            {
                run.rerollChance--;
                run.packStats.rerollChanceSpent++;
            }
            return;
        }
        if (effect.StartsWith("SyncUpRandom", StringComparison.Ordinal))
        {
            var pool = run.sinners.Where(s => s.personalityId != 0).ToList();
            if (pool.Count == 0) return;
            var target = run.Rng.Pick(pool);
            SyncUp(run, new List<int> { target.sinnerId }, option.count ?? 1);
        }
    }

    private void ApplySkipPenalty(RunState run)
    {
        var rows = _tables.Main?.skipPenaltyList;
        if (rows is not { Count: > 0 }) return;
        var idx = run.Rng.WeightedIndex(rows.Select(r => Math.Max(0, r.weight)).ToList());
        if (idx < 0) return;
        var row = rows[idx];
        switch (row.kind)
        {
            case "MentalAll":
                foreach (var sinner in run.sinners.Where(s => s.personalityId != 0))
                    sinner.mp = ClampMp(sinner.mp - row.amount);
                break;
            case "MentalRandom":
            {
                var pool = run.sinners.Where(s => s.personalityId != 0).ToList();
                if (pool.Count == 0) break;
                for (var i = 0; i < Math.Max(1, row.count); i++)
                {
                    var target = run.Rng.Pick(pool);
                    target.mp = ClampMp(target.mp - row.amount);
                }
                break;
            }
            case "FragmentGeneric":
                run.universalShard = Math.Max(0, run.universalShard - row.amount);
                break;
            // Hp*/Attack*/Clash* penalties target battle stats this server does not track;
            // the client applies them from `baseline` data. Recorded in docs/DRIFT.md.
            default:
                break;
        }
    }

    private void FinishChoice(RunState run)
    {
        run.pending = null;
        run.status = LimtoRunStatus.Explore;
        run.seq++;
        Reveal(run);
    }

    // ── vision ────────────────────────────────────────────────────────────────

    private static void Reveal(RunState run)
    {
        RevealRoom(run, run.currentRoomId);
        if (run.map is null) return;
        foreach (var next in run.map.Neighbours(run.currentRoomId)) RevealRoom(run, next);
    }

    private static void RevealRoom(RunState run, int roomId)
    {
        if (run.map?.Room(roomId) is null) return;
        if (!run.revealedRoomIds.Contains(roomId)) run.revealedRoomIds.Add(roomId);
    }

    private static WireRoomPack ClonePack(WireRoomPack p) => new()
    {
        packId = p.packId, grade = p.grade,
        personalityCards = p.personalityCards, personalityKeep = p.personalityKeep,
        egoCards = p.egoCards, egoKeep = p.egoKeep,
    };

    // ── rewards ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The run's payout. Solved from 479 captured acquires: the list is a single
    /// `ITEM 20051` whose `num` equals `passExp.acquiredExp` (checked across every section),
    /// and it is omitted entirely when that is 0. A first final clear additionally appends
    /// `sectionClearRewardList` (the `USERBANNER_RECORD` row) — the table is explicit about
    /// it even though the corpus (all second-plus clears) never shows one.
    /// </summary>
    private List<WireElement> RewardsFor(RunState run)
    {
        var rewards = new List<WireElement>();
        if (PassExp(run, 0).acquiredExp > 0)
            rewards.Add(new WireElement { type = "ITEM", id = RewardItemId, num = PassExp(run, 0).acquiredExp });

        if (run.status == LimtoRunStatus.EndClear)
        {
            foreach (var row in _tables.Main?.sectionClearRewardList ?? new List<SectionClearRewardRow>())
            {
                if (row.section > SectionCount) continue;
                rewards.AddRange(row.rewardList.Select(CloneElement));
            }
        }
        return rewards;
    }

    /// <summary>`20051` — the id every captured Limto payout uses (479/479).</summary>
    private const int RewardItemId = 20051;

    private static WireElement CloneElement(WireElement e) => new()
    {
        type = e.type, id = e.id, num = e.num,
        tags = e.tags is null ? null : new List<string>(e.tags),
    };

    /// <summary>
    /// `passExp`, solved from the corpus (docs/DRIFT.md): `battleExp = 2·normal + 5·elite +
    /// 10·boss`, `bonusExp = ceil(battleExp · 2/5)`, `acquired = battle + bonus`. This
    /// reproduces every dominant (battle, bonus) pair in every section exactly; the residual
    /// ±1..3 on ~8% of samples is unmodelled (likely retried battles) — see DRIFT D-12.
    /// </summary>
    private WirePassExp PassExp(RunState run, int rewardCount)
    {
        _ = rewardCount;
        var battleExp = 2 * run.normalWinCount + 5 * run.eliteWinCount + 10 * run.bossWinCount;
        var bonusExp = (int)Math.Ceiling(battleExp * 2.0 / 5.0);
        var acquired = battleExp + bonusExp;
        return new WirePassExp
        {
            battleExp = battleExp,
            bonusExp = bonusExp,
            acquiredExp = acquired,
            weeklyExp = acquired,
            weeklyLimit = WeeklyExpLimit,
        };
    }
}
