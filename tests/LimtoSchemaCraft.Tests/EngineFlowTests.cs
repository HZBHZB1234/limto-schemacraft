using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Drives whole runs through the real engine. This is the test that catches the class of
/// bug that matters most: a state machine that cannot be advanced past some phase, which in
/// the live game shows up as the client spinning on resync.
/// </summary>
public class EngineFlowTests : IDisposable
{
    private readonly string _dir;
    private readonly LimtoEngine _engine;

    public EngineFlowTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "limto-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _engine = new LimtoEngine(TestData.RequireBundle(), new RunStore(_dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static T As<T>(Reply reply) where T : class
    {
        Assert.True(reply.Ok, $"expected ok, got error {reply.ErrorCode}: {reply.ErrorMessage}");
        return Assert.IsType<T>(reply.Result);
    }

    /// <summary>A manual formation the client itself would allow: 4 distinct sinners whose
    /// costs fit `manualBudget` (6) and the `manualTopCostMaxCount` rule. The old hard-coded
    /// fixture cost 10, which the wire's own budget rejects.</summary>
    private static List<int> LegalManualFormation()
    {
        var catalog = TestData.RequireBundle().Catalog!.personalityList;
        return catalog
            .GroupBy(p => LimtoSchemaCraft.Game.LimtoEngine.SinnerOf(p.personalityId))
            .Select(g => g.OrderBy(p => p.cost).ThenBy(p => p.personalityId).First())
            .OrderBy(p => p.cost)
            .ThenBy(p => p.personalityId)
            .Take(4)
            .Select(p => p.personalityId)
            .ToList();
    }

    private async Task<int> StartRunAsync(bool autoSelect = false)
    {
        var start = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1,
            isAutoSelect = autoSelect,
            startPersonalityIds = autoSelect ? null : LegalManualFormation(),
        }));
        Assert.NotNull(start.run);
        Assert.Equal(5, start.run!.map!.sectionAreas!.Count);
        return start.run.state!.seq;
    }

    private async Task<Reply> AdvanceAsync(WireRunStateView state)
    {
        switch (state.status)
        {
            case LimtoRunStatus.Explore:
                return await _engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = state.seq });

            case LimtoRunStatus.MoveSelect:
                var reachable = state.lastRoll!.reachableRoomIds;
                Assert.NotEmpty(reachable);
                // A player heads deeper into the section; room ids are emitted in depth
                // order within a band, so the highest id available is the deepest choice.
                // A roll also legitimately lists rooms already entered, so prefer a fresh one.
                var fresh = reachable.Where(id => !state.visitedRoomIds.Contains(id)).ToList();
                var target = fresh.Count > 0 ? fresh[^1] : reachable[^1];
                return await _engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq, roomId = target,
                });

            case LimtoRunStatus.InBattle:
                return await _engine.EndBattleAsync(new ReqEndBattle
                {
                    runningId = 1,
                    seq = state.seq,
                    isWin = true,
                    mpList = state.sinners.Where(s => s.personalityId != 0)
                        .Select(s => new ReqMpReport { sinnerId = s.sinnerId, mp = 5 }).ToList(),
                    damageList = state.sinners.Where(s => s.personalityId != 0)
                        .Select(s => new ReqDamageReport
                        {
                            personalityId = s.personalityId, dealtDamage = 100,
                            takenDamage = 10, clashWinCount = 3, clashCount = 4,
                        }).ToList(),
                    formationOrder = state.sinners.Where(s => s.personalityId != 0)
                        .Select(s => new ReqFormationOrder { sinnerId = s.sinnerId, order = s.order })
                        .ToList(),
                });

            case LimtoRunStatus.Choice:
                if (state.pending is null && state.temptation is not null)
                {
                    // A temptation room offers no pending; the client resolves it through
                    // the dedicated endpoint. Declining is always legal.
                    return await _engine.SelectTemptationAsync(new ReqSelectTemptation
                    {
                        runningId = 1, seq = state.seq, isAccept = false, slotIndex = 0,
                    });
                }

                var pending = state.pending;
                Assert.NotNull(pending);
                if (pending!.kind == LimtoChoiceKind.SectionBossReward)
                {
                    return await _engine.SelectSectionBossRewardAsync(new ReqSelectSectionBossReward
                    {
                        runningId = 1, seq = state.seq, optionIndex = 0, giftIndex = 0,
                    });
                }

                var picks = pending.kind == LimtoChoiceKind.Pack
                    ? Enumerable.Range(0, pending.selectCount ?? 1).ToList()
                    : new List<int> { 0 };
                return await _engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = state.seq, kind = pending.kind, selectedIndexes = picks,
                });

            default:
                throw new InvalidOperationException($"run ended in status {state.status}");
        }
    }

    [SkippableFact]
    public async Task AWholeRunCanBePlayedToTheEndAndRewarded()
    {
        await StartRunAsync();

        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.NotNull(info.run);
        var state = info.run!.state!;
        var maxSectionsSeen = 1;
        var steps = 0;

        while (state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
               or LimtoRunStatus.InBattle or LimtoRunStatus.Choice)
        {
            Assert.True(steps++ < 4000, "run did not terminate");
            var reply = await AdvanceAsync(state);
            var next = NextState(reply);
            Assert.True(next.seq > state.seq, $"seq did not advance: {state.seq} -> {next.seq}");
            state = next;
            maxSectionsSeen = Math.Max(maxSectionsSeen, state.section);
        }

        // The loop only stops on an end state, and a won final boss is the only way to
        // reach terminal without giving up.
        Assert.Contains(state.status,
            new[] { LimtoRunStatus.EndClear, LimtoRunStatus.EndFail, LimtoRunStatus.EndGiveUp });

        var acquire = As<WireAcquireResult>(await _engine.AcquireRewardAsync(new ReqAcquireReward
        {
            runningId = 1, seq = state.seq,
        }));
        Assert.Equal(state.status, acquire.status);
        Assert.Equal(1, acquire.record.playCount);

        var after = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Null(after.run);
        Assert.Equal(1, after.record.playCount);
        Assert.True(maxSectionsSeen >= 2, $"only reached section {maxSectionsSeen}");
    }

    private static WireRunStateView NextState(Reply reply)
    {
        Assert.True(reply.Ok, $"step failed: {reply.ErrorCode} {reply.ErrorMessage}");
        return reply.Result switch
        {
            WireRollDiceResult r => r.state!,
            WireMoveResult r => r.state!,
            WireEndBattleResult r => r.state!,
            WireChoiceResult r => r.state!,
            WireOutcomeResult r => r.state!,
            _ => throw new InvalidOperationException("unexpected result type " + reply.Result?.GetType().Name),
        };
    }

    [SkippableFact]
    public async Task SectionBossRewardAdvancesTheSection()
    {
        await StartRunAsync();
        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        var state = info.run!.state!;

        // Walk until the first section-boss reward shows up.
        for (var i = 0; i < 4000 && state.status is not (LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
                 or LimtoRunStatus.EndGiveUp); i++)
        {
            if (state.status == LimtoRunStatus.Choice
                && state.pending?.kind == LimtoChoiceKind.SectionBossReward)
            {
                var before = state.section;

                // The dedicated endpoint is the ONLY legal way to resolve it.
                var wrong = await _engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = state.seq,
                    kind = LimtoChoiceKind.SectionBossReward,
                    selectedIndexes = new List<int> { 0 },
                });
                Assert.False(wrong.Ok);
                Assert.Equal(LimtoError.InvalidState, wrong.ErrorCode);

                var reply = await _engine.SelectSectionBossRewardAsync(new ReqSelectSectionBossReward
                {
                    runningId = 1, seq = state.seq, optionIndex = 0, giftIndex = 0,
                });
                var after = NextState(reply);
                Assert.Equal(before + 1, after.section);
                // The reward's own `pack` opens a PACK choice next (1116/1116 captured
                // transitions); the run returns to EXPLORE once that pack is resolved.
                Assert.Equal(LimtoRunStatus.Choice, after.status);
                Assert.Equal(LimtoChoiceKind.Pack, after.pending?.kind);
                return;
            }
            state = NextState(await AdvanceAsync(state));
        }
        Assert.Fail($"never reached a section-boss reward (ended at status {state.status}, "
                    + $"section {state.section}, pending {state.pending?.kind ?? "-"})");
    }

    [SkippableFact]
    public async Task StaleSeqIsRejectedAndNothingIsPersisted()
    {
        var seq = await StartRunAsync();
        var reply = await _engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = seq + 10 });
        Assert.False(reply.Ok);
        Assert.Equal(LimtoError.SeqMismatch, reply.ErrorCode);

        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Equal(seq, info.run!.state!.seq);
        Assert.Equal(LimtoRunStatus.Explore, info.run.state.status);
    }

    [SkippableFact]
    public async Task SecondStartIsRefusedWhileARunIsInProgress()
    {
        await StartRunAsync();
        var again = await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false, startPersonalityIds = new List<int> { 10310 },
        });
        Assert.False(again.Ok);
        Assert.Equal(LimtoError.RunExists, again.ErrorCode);
    }

    [SkippableFact]
    public async Task AutoSelectConsumesChanneledRollsAndFeedsStart()
    {
        var before = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Equal(3, before.autoSelectChanceLeft);

        var rolled = As<WireRollAutoSelectResult>(await _engine.RollAutoSelectAsync(
            new ReqRollAutoSelect { runningId = 1 }));
        Assert.Equal(2, rolled.autoSelectChanceLeft);
        Assert.NotEmpty(rolled.autoSelectPreview.decks);
        var deckId = rolled.autoSelectPreview.decks[^1].deckId;

        var start = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = true, deckId = deckId,
        }));
        Assert.Equal(4, start.run!.state!.sinners.Count(s => s.personalityId != 0));
    }

    [SkippableFact]
    public async Task GiveUpThenAcquireKeepsTheRecord()
    {
        await StartRunAsync();
        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        var state = info.run!.state!;

        var gaveUp = NextState(await _engine.GiveUpAsync(new ReqGiveUp
        {
            runningId = 1, seq = state.seq,
        }));
        Assert.Equal(LimtoRunStatus.EndGiveUp, gaveUp.status);

        var acquire = As<WireAcquireResult>(await _engine.AcquireRewardAsync(new ReqAcquireReward
        {
            runningId = 1, seq = gaveUp.seq,
        }));
        Assert.Equal(LimtoRunStatus.EndGiveUp, acquire.status);
        Assert.Equal(1, acquire.reachedSection);
        Assert.Equal(1, acquire.record.playCount);

        var after = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Null(after.run);
        Assert.Equal(1, after.record.bestSection);
    }
}
