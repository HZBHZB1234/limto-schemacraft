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

    private readonly StaticBundle _tables;
    private readonly RunStore _store;
    private readonly MapGenerator _maps;
    private readonly IRewardSink _rewards;
    private readonly Func<DateTimeOffset> _clock;

    public LimtoEngine(StaticBundle tables, RunStore store, IRewardSink? rewards = null,
        Func<DateTimeOffset>? clock = null)
    {
        _tables = tables;
        _store = store;
        _maps = new MapGenerator(tables);
        _rewards = rewards ?? new NoopRewardSink();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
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
        if (snap.record.autoSelectChanceLeft <= 0)
            return Reply.Fail(LimtoError.InvalidState, "no automatic rolls left today");

        var rng = new Rng((ulong)Environment.TickCount64 ^ (ulong)snap.record.decks.Count);
        var picks = PickStarterPersonalities(rng, 4);
        if (picks.Count == 0) return Reply.Fail(LimtoError.ConfigError, "no personalities in static data");

        snap.record.autoSelectChanceLeft--;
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
        if (picked.Count == 0) picked = PickStarterPersonalities(new Rng(_clock().ToUnixTimeMilliseconds()), 4);
        if (picked.Count == 0) return Reply.Fail(LimtoError.ConfigError, "no starter personalities");

        var seed = Random.Shared.Next(1, int.MaxValue);
        var rng = new Rng(seed);
        var map = _maps.Generate(rng);
        if (map is null || map.rooms.Count == 0) return Reply.Fail(LimtoError.MapFailed, "map generation failed");

        var run = new RunState
        {
            runningId = req.runningId == 0 ? 1 : req.runningId,
            seed = seed,
            rngState = rng.State,
            status = LimtoRunStatus.Explore,
            seq = 1,
            section = 1,
            currentRoomId = map.startRoomId,
            isAutoSelect = req.isAutoSelect,
            sectionSetPoolSection = 1,
            startDate = Iso(_clock()),
            map = map,
        };
        run.visitedRoomIds.Add(map.startRoomId);
        Reveal(run);
        run.sinners = BuildRoster(rng, picked, _tables.Main?.start.sync ?? 1);
        run.finalBossKey = _tables.DefaultFinalBoss()?.key;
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
            run.clientSeed = Random.Shared.Next(1, int.MaxValue);
            run.lastRoll = new WireLastRoll
            {
                value = value,
                reachableRoomIds = Reachable(run, value),
            };
            run.rollCountInSection++;
            run.stats.rollCount++;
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
                map = Projection.Map(run.map),
                vision = Projection.Vision(run),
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

            run.currentRoomId = room.id;
            run.section = Math.Clamp(room.section, 1, SectionCount);
            if (!run.visitedRoomIds.Contains(room.id)) run.visitedRoomIds.Add(room.id);
            run.lastRoll = null;
            run.seq++;

            switch (room.type)
            {
                case LimtoRoomType.Normal:
                case LimtoRoomType.Elite:
                case LimtoRoomType.SectionBoss:
                case LimtoRoomType.FinalBoss:
                    run.status = LimtoRunStatus.InBattle;
                    run.currentBattle = new WireCurrentBattle
                    {
                        roomId = room.id,
                        roomType = room.type,
                        eliteEffects = room.eliteEffects,
                        retryCount = 0,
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
                    run.status = LimtoRunStatus.Explore;
                    break;
            }

            Reveal(run);
            return Reply.Of(new WireMoveResult
            {
                state = Projection.State(run),
                map = Projection.Map(run.map),
                vision = Projection.Vision(run),
            });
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

            if (!req.isWin || req.isGiveUp)
            {
                if (req.isGiveUp)
                {
                    run.status = LimtoRunStatus.EndGiveUp;
                }
                else if (req.retryCount < Math.Max(1, _tables.Main?.map.maxRetry > 0
                             ? Math.Min(3, _tables.Main!.map.maxRetry) : 3))
                {
                    // The client reports its own retry counter; mirror it and stay in battle.
                    run.currentBattle.retryCount = req.retryCount + 1;
                    run.rerollCountInBattle++;
                    run.seq++;
                    return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
                }
                else
                {
                    run.status = LimtoRunStatus.EndFail;
                }

                run.currentBattle = null;
                run.seq++;
                return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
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
                    run.status = LimtoRunStatus.EndClear;
                    run.currentBattle = null;
                    run.seq++;
                    return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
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
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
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
                    return Reply.Of(new WireChoiceResult
                    {
                        state = Projection.State(run),
                        map = run.map is null ? null : Projection.Map(run.map),
                        vision = Projection.Vision(run),
                    });
                case LimtoChoiceKind.Event:
                    ApplyEventOption(run, run.pending, selected.FirstOrDefault(-1));
                    FinishChoice(run);
                    return Reply.Of(new WireChoiceResult
                    {
                        state = Projection.State(run),
                        map = run.map is null ? null : Projection.Map(run.map),
                        vision = Projection.Vision(run),
                    });
                case LimtoChoiceKind.EliteReward:
                    if (ApplyRewardOption(run, run.pending.rewardOptions, selected.FirstOrDefault(-1)) is { } eliteFail)
                        return eliteFail;
                    FinishChoice(run);
                    return Reply.Of(new WireChoiceResult
                    {
                        state = Projection.State(run),
                        map = run.map is null ? null : Projection.Map(run.map),
                        vision = Projection.Vision(run),
                    });
                default:
                    return Reply.Fail(LimtoError.InvalidState, $"unsupported choice kind {kind}");
            }
        }, ct).ConfigureAwait(false);
    }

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
        run.pending = BuildPack(run, pending.roomId, chosen);
        run.seq++;
        return Reply.Of(new WireChoiceResult
        {
            state = Projection.State(run),
            map = run.map is null ? null : Projection.Map(run.map),
            vision = Projection.Vision(run),
        });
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

        FinishChoice(run);
        return Reply.Of(new WireChoiceResult
        {
            state = Projection.State(run),
            map = run.map is null ? null : Projection.Map(run.map),
            vision = Projection.Vision(run),
        });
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

            ApplyOption(run, options[req.optionIndex], req.targetSinnerIds);
            run.pending = null;
            run.section = Math.Min(SectionCount, run.section + 1);
            run.sectionSetPoolSection = run.section;
            run.rollCountInSection = 0;
            run.reserveRollUsedInSection = 0;
            run.status = LimtoRunStatus.Explore;
            run.seq++;
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
        }, ct).ConfigureAwait(false);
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
            return Reply.Of(new WireChoiceResult
            {
                state = Projection.State(run),
                map = run.map is null ? null : Projection.Map(run.map),
                vision = Projection.Vision(run),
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
            sinner.shard += gain;
            run.packStats.universalShardGained++;
            run.seq++;
            return Reply.Of(new WireEndBattleResult { state = Projection.State(run) });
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
            foreach (var idx in targets)
            {
                if (idx < 0 || idx >= cards.Count) continue;
                cards[idx] = DrawCard(run, label.packId, cards[idx].cardType, cards[idx].sinnerId);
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
                .Where(s => s.personalityId != 0 && s.egos.Count > 0).Select(s => s.sinnerId).ToList(),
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
        var reached = run.status == LimtoRunStatus.EndClear ? SectionCount + 1 : run.section;

        snap.record.playCount++;
        if (run.status == LimtoRunStatus.EndClear) snap.record.clearCount++;
        snap.record.bestSection = Math.Max(snap.record.bestSection,
            run.status == LimtoRunStatus.EndClear ? SectionCount : run.section);
        snap.record.autoSelectBonusCount += 1;
        snap.record.autoSelectChanceLeft += 1;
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
        var reply = body(snap.run);
        if (!reply.Ok) return reply; // nothing persisted: the request is a no-op

        snap.run.SyncRng();
        await _store.SaveAsync(snap, ct).ConfigureAwait(false);
        return reply;
    }

    private void RolloverDay(StoreSnapshot snap)
    {
        var today = _clock().UtcDateTime.ToString("yyyy-MM-dd");
        if (snap.record.day == today) return;
        snap.record.day = today;
        snap.record.autoSelectChanceLeft = 3 + snap.record.autoSelectBonusCount;
    }

    private static bool IsEnded(int status) =>
        status is LimtoRunStatus.EndClear or LimtoRunStatus.EndFail or LimtoRunStatus.EndGiveUp;

    private int ClampMp(int mp) => Math.Clamp(mp, _tables.MentalMin, _tables.MentalMax);

    // ── roster ────────────────────────────────────────────────────────────────

    /// <summary>sinnerId from a personality/EGO id: `id / 100 % 100`. Verified against the
    /// captured roster (10310→3, 10402→4, 11210→12, 20301→3).</summary>
    public static int SinnerOf(int id) => id / 100 % 100;

    private List<int> PickStarterPersonalities(Rng rng, int count)
    {
        var catalog = _tables.Catalog;
        if (catalog is null) return new List<int>();
        var pool = catalog.personalityList.Where(p => p.cost <= 4).ToList();
        if (pool.Count == 0) pool = catalog.personalityList.ToList();

        var used = new HashSet<int>();
        var picked = new List<int>();
        for (var guard = 0; guard < 400 && picked.Count < count; guard++)
        {
            var row = rng.Pick(pool);
            var sinner = SinnerOf(row.personalityId);
            if (!used.Add(sinner)) continue;
            picked.Add(row.personalityId);
        }
        return picked;
    }

    private static List<int> PickFromDecks(RunRecord record, int deckId)
    {
        if (record.decks.Count == 0) return new List<int>();
        var deck = deckId > 0
            ? record.decks.FirstOrDefault(d => d.deckId == deckId)
            : record.decks[^1];
        return deck?.personalityIds.ToList() ?? new List<int>();
    }

    private List<WireSinnerSlot> BuildRoster(Rng rng, List<int> personalityIds, int sync)
    {
        var sinners = new List<WireSinnerSlot>();
        var sinnerIds = _tables.Main?.sinnerIds is { Count: > 0 } ids
            ? ids
            : Enumerable.Range(1, 12).ToList();
        var bySinner = new Dictionary<int, int>();
        foreach (var pid in personalityIds)
        {
            var sinner = SinnerOf(pid);
            if (sinner <= 0) continue;
            bySinner.TryAdd(sinner, pid);
        }

        var order = 1;
        foreach (var sinnerId in sinnerIds)
        {
            var slot = new WireSinnerSlot
            {
                sinnerId = sinnerId,
                personalityId = bySinner.TryGetValue(sinnerId, out var pid) ? pid : 0,
                sync = bySinner.ContainsKey(sinnerId) ? sync : 0,
                mp = 0,
                order = bySinner.ContainsKey(sinnerId) ? order++ : 0,
            };
            if (slot.personalityId != 0)
            {
                slot.egos.Add(new WireEgoSlot
                {
                    egoId = 20000 + sinnerId * 100 + 1,
                    level = 3,
                });
            }
            sinners.Add(slot);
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
    /// Draws one die face.
    ///
    /// NOTE the honest gap recorded in docs/DRIFT.md: `dice.faces` = [1,1,2,2,2,3,3,3] implies
    /// 37.5/37.5/25 but the corpus (n=9350) shows 25.2/37.9/36.9. Until that is explained the
    /// table is authoritative and the divergence is documented rather than papered over.
    /// </summary>
    private int DrawDiceValue(RunState run)
    {
        var faces = _tables.Main?.dice.faces;
        if (faces is { Count: > 0 })
        {
            return faces[run.Rng.NextInt(faces.Count)];
        }
        return 1 + run.Rng.NextInt(3);
    }

    private static List<int> Reachable(RunState run, int value)
    {
        if (run.map is null) return new List<int>();
        var dist = run.map.Distances(run.currentRoomId);
        var candidates = dist
            .Where(kv => kv.Key != run.currentRoomId)
            .Where(kv => !run.visitedRoomIds.Contains(kv.Key) || run.map.IsBoss(kv.Key))
            .ToList();

        var reachable = candidates
            .Where(kv => kv.Value <= value)
            .Select(kv => kv.Key)
            .OrderBy(id => id)
            .ToList();
        if (reachable.Count > 0) return reachable;

        // Progress guarantee: a dead end must still offer the nearest unvisited room,
        // otherwise a run can stall in a corner and the client has nothing to send.
        var nearest = candidates.Where(kv => !run.visitedRoomIds.Contains(kv.Key)).ToList();
        if (nearest.Count > 0)
        {
            var min = nearest.Min(kv => kv.Value);
            return nearest.Where(kv => kv.Value == min).Select(kv => kv.Key).OrderBy(id => id).ToList();
        }

        return run.map.Neighbours(run.currentRoomId).ToList();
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
            packs = Enumerable.Range(0, Calibration.RoomPackCount)
                .Select(_ => new WireRoomPack
                {
                    packId = 101, grade = grade, personalityCards = 3, personalityKeep = 1,
                    egoCards = 2, egoKeep = 1,
                }).ToList();
        }

        var offers = new List<int>();
        var pool = Enumerable.Range(0, packs.Count).ToList();
        run.Rng.Shuffle(pool);
        offers.AddRange(pool.Take(Math.Min(Calibration.OfferCount, pool.Count)));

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

    private WirePendingChoice BuildPack(RunState run, int roomId, WireRoomPack chosen)
    {
        var cards = new List<WirePackCard>();
        for (var i = 0; i < chosen.personalityCards; i++)
            cards.Add(DrawCard(run, chosen.packId, LimtoCardType.Personality, null));
        for (var i = 0; i < chosen.egoCards; i++)
            cards.Add(DrawCard(run, chosen.packId, LimtoCardType.Ego, null));

        var slots = cards.Select(c => new WirePackCardSlot { kind = cardSlotKind(c) }).ToList();

        return new WirePendingChoice
        {
            kind = LimtoChoiceKind.Pack,
            roomId = roomId,
            selectCount = chosen.personalityKeep + chosen.egoKeep,
            egoSelectCount = chosen.egoKeep,
            packLabel = new WirePackLabel { packId = chosen.packId, grade = chosen.grade },
            cards = cards,
            packDraw = chosen,
            cardSlotRerollCost = 1,
            cardSlots = slots,
        };

        static string cardSlotKind(WirePackCard c) =>
            c.cardType == LimtoCardType.Ego ? "EGO" : "LABEL";
    }

    private WirePendingChoice BuildRest(RunState run, RunRoom room)
    {
        var options = (_tables.Main?.restOptionList ?? new List<RewardOptionRow>())
            .Select(ToOption).ToList();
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

    private WirePendingChoice BuildEvent(RunState run, RunRoom room)
    {
        var section = room.section;
        var pool = (_tables.Main?.eventList ?? new List<EventRow>())
            .Where(e => e.minSection <= section && section <= e.maxSection)
            .ToList();
        var row = pool.Count > 0 ? run.Rng.Pick(pool) : null;

        var options = new List<WireEventOptionView>();
        if (row is not null)
        {
            foreach (var opt in row.optionList)
            {
                var view = new WireEventOptionView();
                if (opt.hardshipTier is { } tier) view.hardship = MakeHardship(section, tier);
                options.Add(view);
            }
        }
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
        var options = row?.optionList.Select(ToOption).ToList() ?? new List<WireRewardOption>();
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

    private WireTemptation BuildTemptation(RunState run, RunRoom room)
    {
        var row = (_tables.Main?.temptationList ?? new List<TemptationRow>())
            .FirstOrDefault(t => t.sections.Contains(room.section));
        var slots = new List<WireTemptationSlot>();
        if (row is not null)
        {
            foreach (var slot in row.slotList)
            {
                var wire = new WireTemptationSlot { kind = slot.kind, rollCost = slot.rollCost };
                if (!string.Equals(slot.kind, "EMPTY_SINNER", StringComparison.OrdinalIgnoreCase))
                {
                    wire.cards = new List<WirePackCard>
                    {
                        DrawCard(run, 101, LimtoCardType.Personality, null),
                    };
                }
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

    private static WireRewardOption ToOption(RewardOptionRow row) => new()
    {
        type = row.type,
        targetCount = row.targetCount,
        amount = row.amount,
        maxTargetSync = row.maxTargetSync,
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

    private WirePackCard DrawCard(RunState run, int packId, string cardType, int? keepSinner)
    {
        var def = _tables.PackDefinition(packId);
        if (cardType == LimtoCardType.Ego)
        {
            var egos = _tables.Catalog?.egoIds ?? new List<int>();
            var egoId = egos.Count > 0 ? run.Rng.Pick(egos) : 20101;
            return new WirePackCard
            {
                cardType = LimtoCardType.Ego,
                id = egoId,
                sinnerId = SinnerOf(egoId),
            };
        }

        var candidates = _tables.Catalog?.personalityList ?? new List<PersonalityRow>();
        if (def is not null && string.Equals(def.labelKind, "KEYWORD", StringComparison.OrdinalIgnoreCase))
        {
            var matched = candidates
                .Where(p => p.keywords.Contains(def.labelCode, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (matched.Count > 0) candidates = matched;
        }
        else if (def is not null && string.Equals(def.labelKind, "ASSOCIATION", StringComparison.OrdinalIgnoreCase))
        {
            var matched = candidates
                .Where(p => p.associations.Contains(def.labelCode, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (matched.Count > 0) candidates = matched;
        }

        if (candidates.Count == 0) candidates = new List<PersonalityRow> { new() { personalityId = 10101 } };
        var row = keepSinner is { } sinner
            ? candidates.FirstOrDefault(p => SinnerOf(p.personalityId) == sinner) ?? run.Rng.Pick(candidates)
            : run.Rng.Pick(candidates);

        return new WirePackCard
        {
            cardType = LimtoCardType.Personality,
            id = row.personalityId,
            sinnerId = SinnerOf(row.personalityId),
            sync = 1,
        };
    }

    private void TakePersonality(RunState run, WirePackCard card, List<int>? dropSinnerIds)
    {
        var sinnerId = card.sinnerId ?? SinnerOf(card.id);
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId)
                   ?? run.sinners.FirstOrDefault(s => s.personalityId == 0);
        if (slot is null) return;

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
        if (slot.egos.Count == 0)
            slot.egos.Add(new WireEgoSlot { egoId = 20000 + slot.sinnerId * 100 + 1, level = 3 });
        if (slot.order == 0)
            slot.order = run.sinners.Count(s => s.order > 0) + 1;
    }

    private static void ConvertToShard(RunState run, WirePackCard card)
    {
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == (card.sinnerId ?? SinnerOf(card.id)));
        if (slot is not null) slot.shard += 1;
    }

    private static void EquipEgo(RunState run, WirePackCard card)
    {
        var sinnerId = card.sinnerId ?? SinnerOf(card.id);
        var slot = run.sinners.FirstOrDefault(s => s.sinnerId == sinnerId);
        if (slot is null) return;
        if (slot.egos.Any(e => e.egoId == card.id)) return;
        slot.egos.Add(new WireEgoSlot { egoId = card.id, level = _unownedLevel });
    }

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
                    if (sinner is not null) sinner.shard += amount;
                }
                break;
            case LimtoRewardOptionType.GiftEnhance:
                if (run.gifts.Count > 0) run.gifts[0].enhance += amount;
                break;
            default:
                // SKIP / CHANGE_PERSONALITY / NEW_PERSONALITY carry a pack; resolving the pack
                // pick needs the client's card choice, which these endpoints don't carry, so
                // the run simply continues. Recorded in docs/DRIFT.md.
                break;
        }
    }

    private static void SyncUp(RunState run, List<int>? targets, int amount)
    {
        var pool = targets is { Count: > 0 }
            ? run.sinners.Where(s => targets.Contains(s.sinnerId))
            : run.sinners.Where(s => s.personalityId != 0);
        foreach (var sinner in pool)
            sinner.sync = Math.Clamp(sinner.sync + amount, 0, MaxSync);
    }

    private void ApplyEventOption(RunState run, WirePendingChoice pending, int index)
    {
        var options = pending.eventOptions ?? new List<WireEventOptionView>();
        if (index < 0 || index >= options.Count) return;
        var option = options[index];
        if (option.hardship is { } hardship)
        {
            run.hardships.Add(new WireHardship
            {
                eventId = pending.eventId ?? 0, axis = hardship.axis, percent = hardship.percent,
            });
            run.choicePenalties ??= new List<WireChoicePenalty>();
            run.choicePenalties.Add(new WireChoicePenalty
            {
                eventId = pending.eventId ?? 0, kind = hardship.axis ?? "hp",
                amount = (int)(hardship.percent ?? 0), isConsumed = true,
            });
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

    private List<WireElement> RewardsFor(RunState run)
    {
        var reached = run.status == LimtoRunStatus.EndClear ? SectionCount : Math.Max(1, run.section);
        var rewards = new List<WireElement>();
        foreach (var row in _tables.Main?.sectionClearRewardList ?? new List<SectionClearRewardRow>())
        {
            if (row.section > reached) continue;
            rewards.AddRange(row.rewardList.Select(CloneElement));
        }
        return rewards;
    }

    private static WireElement CloneElement(WireElement e) => new()
    {
        type = e.type, id = e.id, num = e.num,
        tags = e.tags is null ? null : new List<string>(e.tags),
    };

    private WirePassExp PassExp(RunState run, int rewardCount)
    {
        var battleExp = 3 * run.normalWinCount + 5 * run.eliteWinCount + 8 * run.bossWinCount;
        var bonusExp = 5 * Math.Max(1, run.section);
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
