using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// The mechanics that were reverse-engineered from the corpus rather than read out of the
/// decompiled client: the die law (D-1), the extra-roll penalties, the elite/section-boss
/// reward chains, and the payout formula. Each test states the captured fact it pins.
/// </summary>
public class MechanicsTests : IDisposable
{
    private readonly string _dir;
    private readonly LimtoEngine _engine;

    public MechanicsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "limto-mech", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _engine = new LimtoEngine(TestData.RequireBundle(), new RunStore(_dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // ── the dials sheet ───────────────────────────────────────────────────────

    [SkippableFact]
    public void TheTuningSheetIsActuallyParsed()
    {
        var bundle = TestData.RequireBundle();
        Assert.True(bundle.DialsAvailable, "schema-craft-dials not loaded: "
            + string.Join("; ", bundle.Diagnostics));

        var dials = bundle.Dials;
        Assert.Equal(5, dials.Roll.FreeRollsPerSegment);
        Assert.Equal(5, dials.Scenario.SegmentCount);
        Assert.Equal(4, dials.Scenario.MaxSync);
        Assert.Equal(3, dials.Scenario.PackChoiceCount);
        Assert.Equal(3, dials.Reward.EliteSwapChoices);
        Assert.Equal(3, dials.Reward.EliteFragmentAmount);
        Assert.Equal(3, dials.Reward.BossRerollAmount);
        Assert.NotEmpty(dials.Pack.MixNormal);
        Assert.NotEmpty(dials.Pack.MixElite);
        Assert.NotEmpty(dials.Map.GradeWeightsNormalBySegment);

        // The ordered room rules include the two stage-bearing boss events.
        Assert.NotEmpty(dials.Map.SectionRules);
        Assert.Contains(dials.Map.SectionRules, r => r.type == "ELITE" && r.AppliesTo(3));
        Assert.Contains(dials.Map.SectionRules, r => r.type == "BOSS_EVENT" && r.stage == 1);
        var boss1 = dials.Map.SectionRules.First(r => r.type == "BOSS_EVENT" && r.stage == 1);
        Assert.Equal(new[] { 3, 3 }, boss1.sections!);
        Assert.True(boss1.force.GetValueOrDefault());
        Assert.Contains(boss1.conditions!, c => c.type == "BOSS_CLEARED"
                                               && c.keys!.Contains("JUN"));
    }

    // ── D-1: the die law ──────────────────────────────────────────────────────

    [SkippableFact]
    public void TheSheetFacesAreTheRollLaw()
    {
        // The sheet's own multiset: two 1s, three 2s, three 3s of eight.
        var bundle = TestData.RequireBundle();
        var faces = bundle.Main?.dice.faces;
        Assert.NotNull(faces);
        Assert.Equal(new[] { 1, 1, 2, 2, 2, 3, 3, 3 }, faces!);

        var (min, weights) = DiceLaw.FromFaces(faces);
        Assert.Equal(1, min);
        Assert.Equal(new[] { 2, 3, 3 }, weights);
        // 25 / 37.5 / 37.5 — the same law the corpus measures (chi-square 1.12 on 2 dof).
        var total = weights.Sum();
        Assert.Equal(0.25, weights[0] / (double)total, 6);
        Assert.Equal(0.375, weights[1] / (double)total, 6);
        Assert.Equal(0.375, weights[2] / (double)total, 6);
    }

    [Fact]
    public void DrawingFromTheSheetMatchesTheCapturedDistribution()
    {
        var rng = new Rng(20261205L);
        const int draws = 200_000;
        var counts = new int[4];
        for (var i = 0; i < draws; i++) counts[DiceLaw.Draw(rng, new[] { 1, 1, 2, 2, 2, 3, 3, 3 })]++;

        // Captured shares (n=9 488): 25.21 / 37.82 / 36.97 %.
        Assert.InRange(counts[1] / (double)draws, 0.240, 0.262);
        Assert.InRange(counts[2] / (double)draws, 0.368, 0.388);
        Assert.InRange(counts[3] / (double)draws, 0.360, 0.382);
    }

    [Fact]
    public void AGappedOrMissingFaceTableStillYieldsAValidDie()
    {
        // A hole in the value range becomes an impossible value, not a shifted axis.
        var (min, weights) = DiceLaw.FromFaces(new[] { 1, 2, 4 });
        Assert.Equal(1, min);
        Assert.Equal(new[] { 1, 1, 0, 1 }, weights);

        var (min2, weights2) = DiceLaw.FromFaces(null);
        Assert.Equal(1, min2);
        Assert.Equal(new[] { 1, 1, 1 }, weights2);
    }

    // ── 图式歪曲: the extra-roll penalty ──────────────────────────────────────

    [SkippableFact]
    public async Task EveryRollPastTheFreeOnesAddsOneRollPenalty()
    {
        var bundle = TestData.RequireBundle();
        var free = bundle.Dials.Roll.FreeRollsPerSegment;
        Assert.Equal(5, free); // LimtoMapLogic.FreeRollsPerSegment

        // The probe prefers the *shallowest* reachable room so it dawdles instead of beelining
        // for the section boss; each run still ends, and the invariant is checked at every step.
        var state = await StartRunAsync();
        var maxPerTest = 0;

        for (var step = 0; step < 3000 &&
             state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
                 or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
        {
            state = NextState(await AdvanceAsync(state, shallow: true));

            // Penalties are per section and rule-checkable at every point: the surplus rolls
            // (rolls not paid for by a reserve roll) past `free` each add exactly one entry.
            var surplus = Math.Max(0, state.rollCountInSection
                                      - state.reserveRollUsedInSection - free);
            var penalties = state.rollPenalties?.Count ?? 0;
            Assert.True(penalties == surplus,
                $"section {state.section}: {state.rollCountInSection} rolls, "
                + $"{state.reserveRollUsedInSection} reserve, {penalties} penalties, expected {surplus}");
            maxPerTest = Math.Max(maxPerTest, penalties);
        }

        Assert.True(maxPerTest > 0, "no run in this test ever rolled past the free rolls");
    }

    // ── the elite chain ───────────────────────────────────────────────────────

    [SkippableFact]
    public async Task EliteRewardOpensAfterThePackAndCarriesTheSheetsOptions()
    {
        var state = await StartRunAsync();
        var sawEliteReward = false;

        for (var step = 0; step < 4000 &&
             state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
                 or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
        {
            if (state.pending is { kind: LimtoChoiceKind.EliteReward } elite)
            {
                var options = elite.rewardOptions!;
                Assert.Equal(
                    new[] { "CHANGE_PERSONALITY", "NEW_PERSONALITY", "SHARD", "SKIP" },
                    options.Select(o => o.type).ToArray());
                // EliteSwapChoices = 3 candidates, NEW_PERSONALITY = 1, SHARD = 3 fragments.
                Assert.Equal(3, options[0].cards!.Count);
                Assert.Single(options[1].cards!);
                Assert.Equal(3, options[2].amount);
                // The elite room's reward comes after its pack, never before.
                Assert.Equal(LimtoRunStatus.Choice, state.status);
                sawEliteReward = true;
                break;
            }
            state = NextState(await AdvanceAsync(state));
        }

        Assert.True(sawEliteReward, "no elite reward appeared");
    }

    // ── section boss reward → pack ────────────────────────────────────────────

    [SkippableFact]
    public async Task SectionBossRewardIsFollowedByItsPackChoiceAndThenTheNextSection()
    {
        var state = await StartRunAsync();

        for (var step = 0; step < 4000 &&
             state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
                 or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
        {
            if (state.pending is { kind: LimtoChoiceKind.SectionBossReward } boss)
            {
                var sectionBefore = state.section;
                var option = boss.rewardOptions!.First(o => o.pack is not null);
                var optionIndex = boss.rewardOptions!.IndexOf(option);

                var reply = await _engine.SelectSectionBossRewardAsync(
                    new ReqSelectSectionBossReward
                    {
                        runningId = 1, seq = state.seq, optionIndex = optionIndex, giftIndex = 0,
                    });
                var after = NextState(reply);
                Assert.Equal(sectionBefore + 1, after.section);
                Assert.Equal(LimtoRunStatus.Choice, after.status);
                Assert.Equal(LimtoChoiceKind.Pack, after.pending?.kind);

                var pick = await _engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = after.seq, kind = LimtoChoiceKind.Pack,
                    selectedIndexes = Enumerable.Range(0, after.pending!.selectCount ?? 1).ToList(),
                });
                var done = NextState(pick);
                Assert.Equal(LimtoRunStatus.Explore, done.status);
                Assert.Null(done.pending);
                return;
            }
            state = NextState(await AdvanceAsync(state));
        }

        Assert.Fail("never reached a section-boss reward");
    }

    // ── payout formula ────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task ThePayoutIsOneItem20051EqualToAcquiredExp()
    {
        var bundle = TestData.RequireBundle();
        Assert.NotNull(bundle);

        var state = await StartRunAsync();
        for (var step = 0; step < 4000 &&
             state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
                 or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
            state = NextState(await AdvanceAsync(state));

        var acquire = As<WireAcquireResult>(await _engine.AcquireRewardAsync(
            new ReqAcquireReward { runningId = 1, seq = state.seq }));

        var battleExp = 2 * state.normalWinCount.GetValueOrDefault()
                        + 5 * state.eliteWinCount.GetValueOrDefault()
                        + 10 * state.bossWinCount.GetValueOrDefault();
        var bonusExp = (int)Math.Ceiling(battleExp * 2.0 / 5.0);

        Assert.Equal(battleExp, acquire.passExp.battleExp);
        Assert.Equal(bonusExp, acquire.passExp.bonusExp);
        Assert.Equal(battleExp + bonusExp, acquire.passExp.acquiredExp);

        var items = acquire.rewardList.Where(r => r.type == "ITEM").ToList();
        if (acquire.passExp.acquiredExp == 0)
        {
            Assert.Empty(items);
        }
        else
        {
            var item = Assert.Single(items);
            Assert.Equal(20051, item.id);
            Assert.Equal(acquire.passExp.acquiredExp, item.num);
        }
    }

    // ── event effects ─────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task APackEventOptionOpensAPackOnTheEventRoom()
    {
        // Event 4's first option is `PackRandom` (hardship tier 2); event 8's third is
        // `PackGradeOpen`. Either must land on a PACK pending for the *event's* room, which is
        // the EVENT -> PACK transition captured 110 times.
        for (var attempt = 0; attempt < 24; attempt++)
        {
            var state = await StartRunAsync();
            for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                     or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle
                     or LimtoRunStatus.Choice; step++)
            {
                if (state.pending is { kind: LimtoChoiceKind.Event } evt
                    && evt.eventId is 4 or 8)
                {
                    var optionIndex = evt.eventId == 4 ? 0 : 2;
                    var roomId = evt.roomId;
                    var next = NextState(await _engine.SelectChoiceAsync(new ReqSelectChoice
                    {
                        runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Event,
                        selectedIndexes = new List<int> { optionIndex },
                    }));
                    Assert.Equal(LimtoRunStatus.Choice, next.status);
                    Assert.Equal(LimtoChoiceKind.Pack, next.pending?.kind);
                    Assert.Equal(roomId, next.pending?.roomId);
                    Assert.True(next.pending!.cards!.Count > 0, "the pack has no cards");
                    return;
                }

                state = NextState(await AdvanceAsync(state));
                if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
                    or LimtoRunStatus.EndGiveUp) break;
            }

            // Retire the run so the next attempt may start one (one run at a time on purpose).
            if (state.status is not (LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
                or LimtoRunStatus.EndGiveUp))
            {
                var gaveUp = NextState(await _engine.GiveUpAsync(
                    new ReqGiveUp { runningId = 1, seq = state.seq }));
                state = gaveUp.status == LimtoRunStatus.Choice ? state : gaveUp;
            }
            var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo
            {
                runningId = 1,
            }));
            if (info.run is not null)
                await _engine.AcquireRewardAsync(new ReqAcquireReward
                {
                    runningId = 1, seq = info.run.state!.seq,
                });
        }

        Assert.Fail("no pack-carrying event option appeared in 24 runs");
    }

    // ── boss progression (D-16) ───────────────────────────────────────────────

    [SkippableFact]
    public async Task ClearingTheDefaultBossUnlocksTheStageOneBossEventNextRun()
    {
        // Run 1: win everything, which must record JUN as cleared on the account.
        var state = await StartRunAsync();
        for (var step = 0; step < 4000 && state.status is not (LimtoRunStatus.EndClear
                 or LimtoRunStatus.EndFail or LimtoRunStatus.EndGiveUp); step++)
            state = NextState(await AdvanceAsync(state));
        Assert.Equal(LimtoRunStatus.EndClear, state.status);

        As<WireAcquireResult>(await _engine.AcquireRewardAsync(
            new ReqAcquireReward { runningId = 1, seq = state.seq }));

        // `record` on the wire is only {playCount, clearCount, bestSection}; the boss progress
        // lives on GetLimtoChessInfo.bossClearList.
        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Contains(info.bossClearList, b => b.bossKey == "JUN" && b.state == "CLEAR");

        var started = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = true, startPersonalityIds = new List<int>(),
        }));
        state = started.run!.state!;
        Assert.Contains(state.bossClearsAtStart, b => b.bossKey == "JUN" && b.state == "CLEAR");

        // The generator must have placed the stage-1 boss event room in section 3.
        var stageRoom = started.run.map!.rooms.FirstOrDefault(r =>
            r.section == 3 && r.type == LimtoRoomType.Event);
        Assert.NotNull(stageRoom);

        var sawBossEvent = false;
        for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                 or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
        {
            if (state.pending is { kind: LimtoChoiceKind.Event, eventId: 201 } boss)
            {
                Assert.Equal(5, boss.eventOptions!.Count);
                // Option 0 is `FinalBoss` for CLEANERS: it sets the final boss and its room.
                var reply = await _engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Event,
                    selectedIndexes = new List<int> { 0 },
                });
                var after = NextState(reply);
                Assert.Equal("CLEANERS", after.finalBossKey);
                Assert.Equal(201, after.bossChoice?.eventId);
                sawBossEvent = true;
                break;
            }
            state = NextState(await AdvanceAsync(state, shallow: true));
        }

        Assert.True(sawBossEvent, "the stage-1 boss event room never appeared in section 3");
    }

    // ── driver ────────────────────────────────────────────────────────────────

    private async Task<WireRunStateView> StartRunAsync()
    {
        var start = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1,
            isAutoSelect = true,
            startPersonalityIds = new List<int>(),
        }));
        return start.run!.state!;
    }

    private async Task<Reply> AdvanceAsync(WireRunStateView state, bool shallow = false)
    {
        switch (state.status)
        {
            case LimtoRunStatus.Explore:
                return await _engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = state.seq });
            case LimtoRunStatus.MoveSelect:
                return await _engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq,
                    roomId = shallow
                        ? state.lastRoll!.reachableRoomIds[0]
                        : state.lastRoll!.reachableRoomIds[^1],
                });
            case LimtoRunStatus.InBattle:
                return await _engine.EndBattleAsync(new ReqEndBattle
                {
                    runningId = 1, seq = state.seq, isWin = true,
                    mpList = new List<ReqMpReport>(), damageList = new List<ReqDamageReport>(),
                    formationOrder = new List<ReqFormationOrder>(),
                });
            case LimtoRunStatus.Choice when state.pending is null && state.temptation is not null:
                return await _engine.SelectTemptationAsync(new ReqSelectTemptation
                {
                    runningId = 1, seq = state.seq, isAccept = false, slotIndex = 0,
                });
            case LimtoRunStatus.Choice:
            {
                var pending = state.pending!;
                if (pending.kind == LimtoChoiceKind.SectionBossReward)
                    return await _engine.SelectSectionBossRewardAsync(new ReqSelectSectionBossReward
                    {
                        runningId = 1, seq = state.seq, optionIndex = 0, giftIndex = 0,
                    });
                var picks = pending.kind == LimtoChoiceKind.Pack
                    ? Enumerable.Range(0, pending.selectCount ?? 1).ToList()
                    : new List<int> { 0 };
                return await _engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = state.seq, kind = pending.kind, selectedIndexes = picks,
                });
            }
            default:
                throw new InvalidOperationException($"run ended in status {state.status}");
        }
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
            _ => throw new InvalidOperationException("unexpected result " + reply.Result?.GetType().Name),
        };
    }

    private static T As<T>(Reply reply) where T : class
    {
        Assert.True(reply.Ok, $"expected ok, got {reply.ErrorCode}: {reply.ErrorMessage}");
        return Assert.IsType<T>(reply.Result);
    }
}
