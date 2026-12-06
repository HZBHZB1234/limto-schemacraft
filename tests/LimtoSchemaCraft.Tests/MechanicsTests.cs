using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Static;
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

    // ── static-data layouts ───────────────────────────────────────────────────

    [SkippableFact]
    public void BothStaticDataLayoutsLoad()
    {
        var bundle = TestData.RequireBundle();
        var source = Path.Combine(TestData.Root, "static-data");
        if (!Directory.Exists(source)) Directory.CreateDirectory(source);

        var tables = new[]
        {
            "schema-craft", "schema-craft-catalog", "schema-craft-dials", "schema-craft-enemy-set",
        };

        // A real game install materialises every table as one flat file next to 2 200 others:
        //   <root>/StaticData/static-data/schema-craft.json
        // while this repo stages them grouped:
        //   <root>/StaticData/static-data/schema-craft/schema-craft.json
        // Both must load, otherwise the plugin only works on a developer checkout.
        var flat = Path.Combine(Path.GetTempPath(), "limto-flat-" + Guid.NewGuid().ToString("N"),
            "StaticData", "static-data");
        Directory.CreateDirectory(flat);
        try
        {
            foreach (var table in tables)
            {
                var grouped = Path.Combine(source, table, table + ".json");
                if (!File.Exists(grouped)) continue;
                File.Copy(grouped, Path.Combine(flat, table + ".json"), overwrite: true);
            }

            // `StaticBundle.Load` wants the folder that *contains* `static-data`.
            // The host points STATIC_DATA_DIR at `PortableLethe\static`, which holds
            // `StaticData\static-data\<table>.json`; the checkout points it at
            // `OpenLethe.Resources\StaticData`, which holds `static-data\<table>\<table>.json`.
            // Probe the host shape too, since that is what a real game install looks like.
            var hostRoot = Path.GetDirectoryName(Path.GetDirectoryName(flat))!;
            var hostLoaded = LimtoSchemaCraft.Static.StaticBundle.Load(hostRoot);
            Assert.NotNull(hostLoaded.Main);
            Assert.NotNull(hostLoaded.Catalog);
            Assert.True(hostLoaded.DialsAvailable,
                "the dial sheet did not load from the host layout (static/StaticData/static-data): "
                + string.Join("; ", hostLoaded.Diagnostics));

            var loaded = LimtoSchemaCraft.Static.StaticBundle.Load(Path.GetDirectoryName(flat)!);
            Assert.NotNull(loaded.Main);
            Assert.NotNull(loaded.Catalog);
            Assert.True(loaded.DialsAvailable,
                "the dial sheet did not load from the flat layout: "
                + string.Join("; ", loaded.Diagnostics));
            Assert.NotEmpty(loaded.Main!.eventList);
            Assert.NotEmpty(loaded.Catalog!.personalityList);
        }
        finally
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(flat))!,
                    recursive: true);
            }
            catch (IOException)
            {
                // temp dir cleanup is best-effort
            }
        }

        _ = bundle;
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
        // Keep the map so the walk can deliberately step into an elite room: they are optional
        // side rooms, so a beeline for the boss never visits one.
        var started = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = true, startPersonalityIds = new List<int>(),
        }));
        var state = started.run!.state!;
        var eliteRooms = started.run.map!.rooms
            .Where(r => r.type == LimtoRoomType.Elite)
            .Select(r => r.id)
            .ToHashSet();
        var sawEliteReward = false;

        for (var step = 0; step < 4000 &&
             state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
                 or LimtoRunStatus.InBattle or LimtoRunStatus.Choice; step++)
        {
            if (state.status == LimtoRunStatus.MoveSelect
                && state.lastRoll!.reachableRoomIds.FirstOrDefault(eliteRooms.Contains) is var eliteRoom
                && eliteRooms.Contains(eliteRoom))
            {
                state = NextState(await _engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq, roomId = eliteRoom,
                }));
                continue;
            }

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

    [SkippableFact]
    public void TheEffectToPickKindMappingCoversTheWholeSheetVocabulary()
    {
        // Every effect that appears in the client's event table, mapped to the kind the wire
        // shows for it (null = the option resolves without a target pick).
        var expected = new Dictionary<string, string?>
        {
            ["SwapCostUpPick"] = EventPickKinds.Swap,
            ["SyncUpPick"] = EventPickKinds.Personality,
            ["SwapPick"] = EventPickKinds.Swap,
            ["RecruitPick"] = EventPickKinds.Personality,
            ["SwapAffiliationPick"] = EventPickKinds.Sinner,
            ["SwapAffiliationRandom"] = null,
            ["SwapAllRandomCostUp"] = null,
            ["SwapOnePick"] = EventPickKinds.Swap,
            ["EgoPick"] = EventPickKinds.Ego,
            ["EgoKeywordPick"] = EventPickKinds.Keyword,
            ["RerollToGeneric"] = null,
            ["SyncUpRandom"] = null,
            ["PackRandom"] = null,
            ["PackKeyword"] = EventPickKinds.Keyword,
            ["PackGradeOpen"] = null,
            ["FinalBoss"] = null,
            ["BossStageUnlock"] = null,
            ["BossDecline"] = null,
        };

        // The table's own vocabulary must be entirely covered: no effect may fall through to
        // an accidental default.
        var sheet = TestData.RequireBundle().Main!.eventList
            .SelectMany(e => e.optionList)
            .Select(o => o.effect)
            .Where(e => !string.IsNullOrEmpty(e))
            .Distinct()
            .ToList();
        Assert.NotEmpty(sheet);
        foreach (var effect in sheet)
        {
            Assert.True(expected.ContainsKey(effect), "unmapped effect in the sheet: " + effect);
            Assert.Equal(expected[effect], EventPickKinds.KindFor(effect));
        }
    }

    // ── tier 1/2: roster cap, event picks, block reasons, pack pools ──────────

    [SkippableFact]
    public async Task TheRosterNeverGrowsPastTheSegmentsCap()
    {
        var bundle = TestData.RequireBundle();
        var caps = bundle.Dials.Scenario.RosterCapBySegment;
        Assert.NotEmpty(caps);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var state = await StartRunAsync();
            for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                     or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle
                     or LimtoRunStatus.Choice; step++)
            {
                var filled = state.sinners.Count(s => s.personalityId != 0);
                var cap = caps[Math.Clamp(state.section - 1, 0, caps.Count - 1)];
                Assert.True(filled <= cap,
                    $"section {state.section} holds {filled} sinners but the cap is {cap}");
                state = NextState(await AdvanceAsync(state));
            }
            await RetireRunAsync(state);
        }
    }

    [SkippableFact]
    public async Task EventPicksUseTheWireVocabularyAndActuallyApply()
    {
        var seen = new HashSet<string>();
        var optionCursor = 0;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var state = await StartRunAsync();
            for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                     or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle
                     or LimtoRunStatus.Choice; step++)
            {
                // Stage 1: alternate between the two real options so both halves of every row
                // are exercised (option 0 of the affiliation row is the no-pick variant).
                if (state.pending is { kind: LimtoChoiceKind.Event, eventPick: null } stageOne)
                {
                    var opts = stageOne.eventOptions ?? new List<WireEventOptionView>();
                    var want = optionCursor++ % 2;
                    if (want >= opts.Count || opts[want].blockReason is not null) want = 0;
                    state = NextState(await _engine.SelectChoiceAsync(new ReqSelectChoice
                    {
                        runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Event,
                        selectedIndexes = new List<int> { want },
                    }));
                    continue;
                }

                if (state.pending is { kind: LimtoChoiceKind.Event, eventPick: { } pick })
                {
                    seen.Add(pick.kind ?? "?");

                    if (pick.kind == "SINNER")
                    {
                        // The corpus sends sinner ids here (11, 4, 1, 10 ...), never personality ids.
                        Assert.NotEmpty(pick.ids!);
                        Assert.All(pick.ids!, id => Assert.InRange(id, 1, 12));
                        Assert.All(pick.ids!, id => Assert.Contains(state.sinners,
                            s => s.sinnerId == id));
                    }

                    if (pick.kind == "PERSONALITY" && pick.keyword is not null)
                    {
                        // A recruitment offer: candidates share the keyword and are new.
                        Assert.NotEmpty(pick.ids!);
                        Assert.All(pick.ids!, id => Assert.DoesNotContain(state.sinners,
                            s => s.personalityId == id));
                        Assert.All(pick.ids!, id => Assert.Contains(
                            TestData.RequireBundle().Personality(id)?.keywords ?? new List<string>(),
                            k => string.Equals(k, pick.keyword, StringComparison.OrdinalIgnoreCase)));

                        var caps = TestData.RequireBundle().Dials.Scenario.RosterCapBySegment;
                        var cap = caps[Math.Clamp(state.section - 1, 0, caps.Count - 1)];
                        var before = state.sinners.Count(s => s.personalityId != 0);
                        var after = NextState(await _engine.SelectChoiceAsync(new ReqSelectChoice
                        {
                            runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Event,
                            selectedIndexes = new List<int> { 0 },
                        }));
                        var now = after.sinners.Count(s => s.personalityId != 0);
                        // At the segment cap the option is blocked (BlockReason LOCKED) and the
                        // pick must not sneak anyone past it.
                        if (before < cap)
                            Assert.True(now == before + 1,
                                $"recruiting joined nobody: {before} -> {now} (cap {cap})");
                        else
                            Assert.Equal(before, now);
                        state = after;
                        continue;
                    }

                    if (pick.kind == "EGO")
                    {
                        var before = state.sinners.Sum(s => s.egos?.Count ?? 0);
                        var after = NextState(await _engine.SelectChoiceAsync(new ReqSelectChoice
                        {
                            runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Event,
                            selectedIndexes = new List<int> { 0 },
                        }));
                        var now = after.sinners.Sum(s => s.egos?.Count ?? 0);
                        Assert.True(now >= before + 1, $"the EGO pick equipped nothing: {before} -> {now}");
                        state = after;
                        continue;
                    }
                }

                state = NextState(await AdvanceAsync(state));
            }
            await RetireRunAsync(state);
            if (seen.Contains("SINNER") && seen.Contains("EGO") && seen.Contains("SWAP")) break;
        }

        // SINNER picks only come from the affiliation rows (sections 3-4), so a short scan can
        // legitimately miss them; when one does show up its ids are checked above.
        Assert.True(seen.Count >= 2, "only saw event picks of kinds: " + string.Join(",", seen));
    }

    [SkippableFact]
    public async Task PackCardsComeFromThePackPoolOrTheCatalogue()
    {
        // A pack is not "only its own pool": the guaranteed LABEL slots are the pack's own
        // cards, but a free REST slot is 30% label / 70% whole catalogue (measured), and an
        // E.G.O slot is always from the pack's own E.G.O list. What must never happen is a
        // personality id that is not in the catalogue at all, or an E.G.O outside the pool.
        var bundle = TestData.RequireBundle();
        var odds = new PackOdds(bundle);
        var catalogue = bundle.Catalog!.personalityList.Select(p => p.personalityId).ToHashSet();
        var checkedPacks = 0;

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var state = await StartRunAsync();
            for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                     or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle
                     or LimtoRunStatus.Choice; step++)
            {
                if (state.pending is { kind: LimtoChoiceKind.Pack, cards: { Count: > 0 } } pack)
                {
                    var def = bundle.PackDefinition(pack.packLabel!.packId);
                    if (def is { personalityIds.Count: > 0 })
                    {
                        var pool = def.personalityIds.ToHashSet();
                        var egos = def.egoIds.ToHashSet();
                        for (var i = 0; i < pack.cards.Count; i++)
                        {
                            var card = pack.cards[i];
                            if (card.cardType == LimtoCardType.Ego)
                            {
                                if (egos.Count > 0) Assert.Contains(card.id, egos);
                                continue;
                            }
                            Assert.Contains(card.id, catalogue);
                            if (i < pack.cardSlots!.Count && pack.cardSlots[i].kind == "LABEL")
                                Assert.Contains(card.id, pool);
                        }
                        // Every LABEL slot carries a card that really has the pack's label.
                        foreach (var (card, slot) in pack.cards.Zip(pack.cardSlots!))
                        {
                            if (slot.kind != "LABEL" || card.cardType != LimtoCardType.Personality)
                                continue;
                            Assert.True(odds.MatchesLabel(def, bundle.Personality(card.id)!));
                        }
                        checkedPacks++;
                    }
                }
                state = NextState(await AdvanceAsync(state));
            }
            await RetireRunAsync(state);
            if (checkedPacks > 20) break;
        }

        Assert.True(checkedPacks > 0, "no pack with its own pool was opened");
    }

    // ── reachability, temptation, pack labels ─────────────────────────────────

    [SkippableFact]
    public async Task ARollOffersExactlyTheRoomsWithinItsValue()
    {
        // Captured rolls (10 172): every non-boss roll offered `{d <= value}` inside the current
        // section and nothing else (8 982/8 982); every roll made while standing on a section
        // boss offered only the *next* section's rooms within `value` (1 190/1 190).
        //
        // A probe can run out of room before it has fought a section boss (the cheapest roll is
        // not guaranteed to happen), so keep going over several runs until both shapes are seen.
        var roomRolls = 0;
        var bossRolls = 0;

        for (var attempt = 0; attempt < 6 && (roomRolls < 20 || bossRolls == 0); attempt++)
        {
            if (attempt > 0)
            {
                var live = As<WireGetInfoResult>(
                    await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 })).run?.state;
                if (live is not null) await RetireRunAsync(live);
            }

            var state = await StartRunAsync();
            var map = As<WireGetInfoResult>(
                await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 })).run!.map!;
            var byId = map.rooms.ToDictionary(r => r.id);

            for (var step = 0; step < 800; step++)
            {
                if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndGiveUp
                    or LimtoRunStatus.EndFail) break;

                var before = state;
                state = NextState(await AdvanceAsync(state));
                if (before.status != LimtoRunStatus.Explore) continue;

                var origin = byId[before.currentRoomId];
                var rolled = state.lastRoll!;
                var targetSection = origin.type == LimtoRoomType.SectionBoss
                    ? origin.section + 1
                    : origin.section;

                var dist = Distances(map, origin.id);
                var pure = dist
                    .Where(kv => kv.Key != origin.id && kv.Value <= rolled.value)
                    .Where(kv => byId[kv.Key].section == targetSection)
                    .Select(kv => kv.Key)
                    .OrderBy(id => id)
                    .ToList();
                // An all-visited set is a stall: the engine then answers the nearest unvisited
                // room instead (every captured roll had at least one unvisited option).
                var expected = pure;
                if (pure.All(id => before.visitedRoomIds.Contains(id)))
                {
                    var freshNearest = dist
                        .Where(kv => kv.Key != origin.id && byId[kv.Key].section == targetSection)
                        .Where(kv => !before.visitedRoomIds.Contains(kv.Key))
                        .ToList();
                    if (freshNearest.Count > 0)
                    {
                        var nearest = freshNearest.Min(kv => kv.Value);
                        expected = freshNearest
                            .Where(kv => kv.Value == nearest)
                            .Select(kv => kv.Key)
                            .OrderBy(id => id)
                            .ToList();
                    }
                }

                Assert.True(expected.SequenceEqual(rolled.reachableRoomIds),
                    $"roll from room {origin.id} ({origin.type}, section {origin.section}) "
                    + $"value {rolled.value}: expected [{string.Join(", ", expected)}], "
                    + $"got [{string.Join(", ", rolled.reachableRoomIds)}]");
                if (origin.type == LimtoRoomType.SectionBoss) bossRolls++;
                else roomRolls++;
            }
        }

        Assert.True(roomRolls >= 20, $"only {roomRolls} plain room rolls were checked");
        Assert.True(bossRolls > 0, "no roll from a section boss was checked");
    }

    [SkippableFact]
    public async Task MovingBackIntoAVisitedRoomIsJustACorridor()
    {
        // 453/453 captured moves onto an already-visited room answer status 1 EXPLORE — no
        // battle, no reward — whatever the room type was the first time.
        var state = await StartRunAsync();

        for (var step = 0; step < 400; step++)
        {
            if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndGiveUp
                or LimtoRunStatus.EndFail) break;

            if (state.status == LimtoRunStatus.MoveSelect)
            {
                var back = state.lastRoll!.reachableRoomIds
                    .FirstOrDefault(id => id != state.currentRoomId
                                          && state.visitedRoomIds.Contains(id));
                if (back != 0)
                {
                    var moved = NextState(await _engine.MoveAsync(new ReqMove
                    {
                        runningId = 1, seq = state.seq, roomId = back,
                    }));
                    Assert.Equal(LimtoRunStatus.Explore, moved.status);
                    Assert.Null(moved.currentBattle);
                    Assert.Null(moved.pending);
                    Assert.Null(moved.temptation);
                    return;
                }
            }

            state = NextState(await AdvanceAsync(state));
        }

        Assert.Fail("no roll ever offered a room that had already been visited");
    }

    [SkippableFact]
    public async Task ALostBattleSurvivesTwoRetriesAndTheThirdOneEndsTheRun()
    {
        // Captured losses: retryCount 0 and 1 keep the run IN_BATTLE with `currentBattle`
        // still open (retryCount bumped), retryCount 2 answers END_FAIL (286 / 83 / 30 samples).
        var state = await StartRunAsync();

        for (var step = 0; step < 400 && state.status != LimtoRunStatus.InBattle; step++)
        {
            if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndGiveUp
                or LimtoRunStatus.EndFail) break;
            state = NextState(await AdvanceAsync(state));
        }
        Assert.Equal(LimtoRunStatus.InBattle, state.status);

        for (var retry = 0; retry <= 2; retry++)
        {
            state = NextState(await _engine.EndBattleAsync(new ReqEndBattle
            {
                runningId = 1,
                seq = state.seq,
                isWin = false,
                retryCount = retry,
                mpList = new List<ReqMpReport>(),
                damageList = new List<ReqDamageReport>(),
                formationOrder = new List<ReqFormationOrder>(),
            }));

            if (retry < 2)
            {
                Assert.Equal(LimtoRunStatus.InBattle, state.status);
                Assert.NotNull(state.currentBattle);
                Assert.Equal(retry + 1, state.currentBattle!.retryCount);
            }
            else
            {
                Assert.Equal(LimtoRunStatus.EndFail, state.status);
                Assert.Null(state.currentBattle);
            }
        }
    }

    [SkippableFact]
    public async Task TemptationSlotsCarryTwoCards()
    {
        // Temptation rooms only exist in sections 3-5, so a run that ends early may never show
        // one; try a handful of runs before giving up.
        for (var run = 0; run < 4; run++)
        {
            if (run > 0)
            {
                var live = As<WireGetInfoResult>(
                    await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 })).run?.state;
                if (live is not null) await RetireRunAsync(live);
            }

            var state = await StartRunAsync();
            var sections = As<WireGetInfoResult>(
                await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 })).run!.map!;
            var temptationRooms = sections.rooms
                .Where(r => r.type == LimtoRoomType.Temptation)
                .Select(r => r.id)
                .ToHashSet();
            if (temptationRooms.Count == 0) continue;

            for (var step = 0; step < 400; step++)
            {
                if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndGiveUp
                    or LimtoRunStatus.EndFail) break;

                if (state.temptation is { slots.Count: > 0 })
                {
                    foreach (var slot in state.temptation.slots)
                    {
                        Assert.Equal(2, slot.cards.Count);
                        Assert.All(slot.cards, card =>
                        {
                            Assert.Equal("PERSONALITY", card.cardType);
                            Assert.NotEqual(0, card.id);
                            Assert.NotEqual(0, card.sinnerId);
                        });
                        Assert.Equal(2, slot.cards.Select(c => c.id).Distinct().Count());
                    }
                    return;
                }

                if (state.status == LimtoRunStatus.MoveSelect)
                {
                    var reachable = state.lastRoll!.reachableRoomIds;
                    var target = reachable.FirstOrDefault(temptationRooms.Contains);
                    // No temptation in reach: head for a fresh room (a roll also lists rooms
                    // already entered, and bouncing between them would burn the section's
                    // 30-roll budget).
                    if (target == 0)
                        target = reachable.FirstOrDefault(id => !state.visitedRoomIds.Contains(id));
                    state = NextState(await _engine.MoveAsync(new ReqMove
                    {
                        runningId = 1, seq = state.seq,
                        roomId = target != 0 ? target : reachable[^1],
                    }))!;
                    continue;
                }
                state = NextState(await AdvanceAsync(state))!;
            }
        }
        Assert.Fail("no temptation room was reached in four runs");
    }

    [SkippableFact]
    public void RoomPackLabelsFollowTheCorpusMix()
    {
        var bundle = TestData.RequireBundle();
        var generator = new LimtoSchemaCraft.Gen.MapGenerator(bundle);
        var kind = new Dictionary<string, int>();
        var total = 0;
        for (var i = 0; i < 200; i++)
        {
            var map = generator.Generate(new LimtoSchemaCraft.Gen.Rng(5000 + i * 7919L));
            foreach (var room in map.rooms.Where(r => r.packs is { Count: > 0 }))
            foreach (var pack in room.packs!)
            {
                var def = bundle.Catalog!.packDefinitionList
                    .FirstOrDefault(d => d.id == pack.packId);
                var label = def?.labelKind ?? "?";
                kind[label] = kind.GetValueOrDefault(label) + 1;
                total++;
            }
        }

        // Measured on the corpus: KEYWORD 71.6%, ASSOCIATION 22.3%, SINNER 6.0%.
        double Share(string label) => 100.0 * kind.GetValueOrDefault(label) / total;
        Assert.InRange(Share("KEYWORD"), 62.0, 82.0);
        Assert.InRange(Share("ASSOCIATION"), 13.0, 31.0);
        Assert.InRange(Share("SINNER"), 2.0, 12.0);
    }

    // ── deck cost, starting EGOs, manual validation ───────────────────────────

    [SkippableFact]
    public async Task EveryAutomaticDeckCostsExactlyTheAutoBudget()
    {
        var cost = TestData.RequireBundle().Catalog!.personalityList
            .ToDictionary(p => p.personalityId, p => p.cost);

        // The client greys out a deck whose total cost is not `autoBudget`; all 1 758 captured
        // decks cost exactly 10 with 4 cards. Three rolls is the daily pool, and every one of
        // them must be legal.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var rolled = As<WireRollAutoSelectResult>(
                await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 }));
            var ids = rolled.autoSelectPreview.personalityIds;
            Assert.Equal(4, ids.Count);
            Assert.Equal(4, ids.Distinct().Count());
            Assert.All(ids, id => Assert.Contains(id, cost.Keys));
            Assert.Equal(10, ids.Sum(id => cost[id]));
            Assert.All(ids, id => Assert.NotEqual(0, LimtoEngine.SinnerOf(id)));
        }
    }

    [SkippableFact]
    public async Task TheStartingRosterCarriesTheBaseEgoOnEveryFilledSlot()
    {
        var started = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = true, startPersonalityIds = new List<int>(),
        }));
        var sinners = started.run!.state!.sinners;
        Assert.Equal(12, sinners.Count);

        foreach (var sinner in sinners)
        {
            Assert.NotNull(sinner.egos);
            if (sinner.personalityId == 0)
            {
                Assert.Empty(sinner.egos!);
                continue;
            }
            Assert.Single(sinner.egos!);
            Assert.Equal(20000 + sinner.sinnerId * 100 + 1, sinner.egos![0].egoId);
            Assert.Equal(3, sinner.egos![0].level);
        }

        var filled = sinners.Count(s => s.personalityId != 0);
        Assert.Equal(4, filled);
    }

    [SkippableFact]
    public async Task AManualFormationIsValidatedAgainstTheWireBudget()
    {
        var bundle = TestData.RequireBundle();
        var catalog = bundle.Catalog!.personalityList;

        async Task<Reply> Start(IEnumerable<int> ids) => await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false, startPersonalityIds = ids.ToList(),
        });

        // Too many cards: manualMaxCount is 4.
        var tooMany = catalog.Where(p => p.cost == 0).Take(5).Select(p => p.personalityId);
        var r1 = await Start(tooMany);
        Assert.False(r1.Ok);
        Assert.Equal(LimtoError.InvalidState, r1.ErrorCode);

        // Over budget: manualBudget is 6.
        var expensive = catalog.Where(p => p.cost <= 3).OrderByDescending(p => p.cost)
            .Take(4).Select(p => p.personalityId).ToList();
        Assert.True(expensive.Select(id => catalog.First(p => p.personalityId == id).cost)
            .Sum() > 6, "the test fixture is not over budget");
        var r2 = await Start(expensive);
        Assert.False(r2.Ok);
        Assert.Equal(LimtoError.InvalidState, r2.ErrorCode);

        // A legal formation of 3 cheap cards starts a run.
        var legal = catalog.OrderBy(p => p.cost).Take(3).Select(p => p.personalityId).ToList();
        var r3 = await Start(legal);
        Assert.True(r3.Ok, $"legal formation refused: {r3.ErrorCode} {r3.ErrorMessage}");
        var started = As<WireStartResult>(r3);
        var roster = started.run!.state!.sinners.Where(s => s.personalityId != 0).ToList();
        Assert.Equal(legal.Count, roster.Count);
        Assert.All(roster, s => Assert.Contains(s.personalityId, legal));
        await RetireRunAsync(started.run.state!);
    }

    // ── automatic starter deck: daily rolls + bonus rolls ─────────────────────

    [SkippableFact]
    public async Task AutoSelectSpendsTheDailyRollsThenTheBonusRolls()
    {
        var dials = TestData.RequireBundle().Dials.Scenario;
        var perDay = Math.Max(0, dials.AutoFormationRollsPerDay);
        Assert.True(perDay > 0, "the sheet grants no daily automatic rolls");

        var start = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Equal(perDay, start.autoSelectChanceLeft);
        Assert.Equal(0, start.autoSelectBonusCount);

        // Roll until the daily pool is gone; the count must come from the sheet, not a literal.
        for (var i = 0; i < perDay; i++)
        {
            var rolled = As<WireRollAutoSelectResult>(
                await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 }));
            Assert.Equal(perDay - i - 1, rolled.autoSelectChanceLeft);
            Assert.Equal(0, rolled.autoSelectBonusCount);
            Assert.Equal(4, rolled.autoSelectPreview.personalityIds.Count);
        }

        // Nothing left: the client's Available() is 0 too, so refusing is correct here.
        var refused = await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 });
        Assert.False(refused.Ok);

        // A cleared run grants bonus rolls, and those must be spendable while the daily pool
        // stays empty — that is the case the button used to die on.
        var state = await StartRunAsync();
        for (var step = 0; step < 4000 && state.status is LimtoRunStatus.Explore
                 or LimtoRunStatus.MoveSelect or LimtoRunStatus.InBattle
                 or LimtoRunStatus.Choice; step++)
            state = NextState(await AdvanceAsync(state));
        As<WireAcquireResult>(await _engine.AcquireRewardAsync(
            new ReqAcquireReward { runningId = 1, seq = state.seq }));

        var after = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        Assert.Equal(0, after.autoSelectChanceLeft);
        Assert.True(after.autoSelectBonusCount > 0,
            "a cleared run granted no bonus automatic rolls");
        Assert.True(after.autoSelectBonusCount <= Math.Max(0, dials.AutoFormationBonusMax),
            $"bonus {after.autoSelectBonusCount} exceeds AutoFormationBonusMax");

        var bonus = after.autoSelectBonusCount;
        for (var i = 0; i < bonus; i++)
        {
            var rolled = As<WireRollAutoSelectResult>(
                await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 }));
            Assert.Equal(0, rolled.autoSelectChanceLeft);
            Assert.Equal(bonus - i - 1, rolled.autoSelectBonusCount);
        }

        // Both pools are empty now, and only now may the roll be refused.
        var exhausted = await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 });
        Assert.False(exhausted.Ok);
        Assert.Equal(LimtoError.InvalidState, exhausted.ErrorCode);
    }

    [SkippableFact]
    public async Task StartingWithAStaleDeckIdUsesTheNewestDeck()
    {
        var first = As<WireRollAutoSelectResult>(
            await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 }));
        var second = As<WireRollAutoSelectResult>(
            await _engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 }));
        var newest = second.autoSelectPreview.personalityIds;

        // deckId 999 was never rolled: the run must use the newest deck, not a fresh random roll.
        var started = As<WireStartResult>(await _engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = true, deckId = 999,
            startPersonalityIds = new List<int>(),
        }));
        var roster = started.run!.state!.sinners
            .Where(s => s.personalityId != 0)
            .Select(s => s.personalityId)
            .ToList();
        Assert.Equal(newest.Count, roster.Count);
        Assert.All(roster, id => Assert.Contains(id, newest));
        _ = first;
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
            // Walk over the stage room specifically: a shallow walk can end the run without
            // stepping into it, which says nothing about the placement we are testing.
            if (state.status == LimtoRunStatus.MoveSelect
                && state.lastRoll!.reachableRoomIds.Contains(stageRoom!.id))
            {
                state = NextState(await _engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq, roomId = stageRoom.id,
                }));
                continue;
            }

            state = NextState(await AdvanceAsync(state, shallow: true));
        }

        Assert.True(sawBossEvent, "the stage-1 boss event room was placed but never entered");
    }


    // ── pack odds (docs/PACK-ODDS.md) ─────────────────────────────────────────

    [SkippableFact]
    public void TheCostLinesOfAPackAreTheOnesTheTipPrints()
    {
        // `LimtoPackLogic.ValueWeights` over `LimtoPackDials`: these are the numbers the pack
        // tip shows, so they are pinned literally (a dial change must show up here).
        var tables = TestData.RequireBundle();
        var odds = new PackOdds(tables);
        var expected = new[]
        {
            new[] { 0.7010, 0.2920, 0.0070, 0.0, 0.0, 0.0 },
            new[] { 0.2051, 0.6634, 0.1274, 0.0040, 0.0, 0.0 },
            new[] { 0.1062, 0.1644, 0.6612, 0.0657, 0.0025, 0.0 },
            new[] { 0.0, 0.1508, 0.2219, 0.5683, 0.0558, 0.0032 },
            new[] { 0.0, 0.0, 0.2379, 0.1951, 0.4937, 0.0732 },
            new[] { 0.0, 0.0, 0.0, 0.3383, 0.1686, 0.4930 },
        };
        for (var grade = 1; grade <= 6; grade++)
        {
            var weights = odds.TierWeights(grade);
            for (var tier = 0; tier < PackOdds.TopCost; tier++)
                Assert.True(Math.Abs(weights[tier] - expected[grade - 1][tier]) < 0.0006,
                    $"grade {grade} COST tier {tier + 1}: {weights[tier]:P3} vs {expected[grade - 1][tier]:P3}");
        }

        // And the draw honours them: an evenly stocked pool must come out at those shares.
        var pool = new List<PersonalityRow>();
        for (var tier = 1; tier <= PackOdds.TopCost; tier++)
            for (var i = 0; i < 40; i++)
                pool.Add(new PersonalityRow { personalityId = tier * 1000 + i, cost = tier });

        for (var grade = 1; grade <= 6; grade++)
        {
            var weights = odds.TierWeights(grade);
            var rng = new Rng(grade * 7919L);
            var counts = new int[PackOdds.TopCost];
            const int draws = 40_000;
            for (var i = 0; i < draws; i++)
            {
                var row = odds.DrawPersonality(rng, pool, grade)!;
                counts[PackOdds.TierOf(row.cost) - 1]++;
            }
            for (var tier = 0; tier < PackOdds.TopCost; tier++)
                Assert.True(Math.Abs(counts[tier] / (double)draws - weights[tier]) < 0.015,
                    $"grade {grade} tier {tier + 1} drawn {counts[tier] / (double)draws:P2} "
                    + $"vs printed {weights[tier]:P2}");
        }
    }

    [SkippableFact]
    public void EveryPackShipsItsGuaranteeAsLabelSlots()
    {
        // Captured packs: a keyword pack always carries exactly min(3, personalityCards) LABEL
        // slots in random positions, an affiliation pack one, a sinner pack none; the rest are
        // REST, E.G.O cards are EGO slots, and no personality ever repeats inside a pack.
        var tables = TestData.RequireBundle();
        var odds = new PackOdds(tables);
        var packs = new List<WirePendingChoice>();
        var state = StartRunAsync().GetAwaiter().GetResult();
        for (var step = 0; step < 900 && packs.Count < 10; step++)
        {
            if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
                or LimtoRunStatus.EndGiveUp) break;
            if (state.status == LimtoRunStatus.Choice && state.pending?.kind == LimtoChoiceKind.Pack)
                packs.Add(state.pending);
            state = NextState(AdvanceAsync(state).GetAwaiter().GetResult());
        }

        Assert.NotEmpty(packs);
        foreach (var pack in packs)
        {
            var def = tables.PackDefinition(pack.packLabel!.packId);
            var grade = pack.packLabel.grade;
            var personalityCards = pack.packDraw!.personalityCards;
            var labelSlots = pack.cardSlots!.Count(s => s.kind == "LABEL");
            var restSlots = pack.cardSlots!.Count(s => s.kind == "REST");
            var egoSlots = pack.cardSlots!.Count(s => s.kind == "EGO");

            Assert.Equal(pack.packDraw.egoCards, egoSlots);
            Assert.Equal(personalityCards, labelSlots + restSlots);
            var guarantee = Math.Min(odds.Guarantee(def, grade), personalityCards);
            Assert.Equal(guarantee, labelSlots);

            var personalityIds = new List<int>();
            for (var i = 0; i < pack.cards!.Count; i++)
            {
                var card = pack.cards[i];
                if (card.cardType != LimtoCardType.Personality) continue;
                personalityIds.Add(card.id);
                if (pack.cardSlots[i].kind != "LABEL") continue;
                var row = tables.Personality(card.id)!;
                Assert.True(odds.MatchesLabel(def!, row),
                    $"pack {def!.id} g{grade}: LABEL slot carries {card.id}, which is not {def.labelCode}");
            }
            Assert.Equal(personalityIds.Count, personalityIds.Distinct().Count());
        }

        Assert.Contains(packs, p => tables.PackDefinition(p.packLabel!.packId)!.labelKind == "KEYWORD");
    }

    [SkippableFact]
    public void TheEgoTiersOfAPackFollowTheCorpusTable()
    {
        // The dials ship only grade 2's E.G.O row; `Calibration.EgoTierByPackGrade` is the six-row
        // table read back off the wire (g1 63/36/1 … g6 0/0/56/43).
        var tables = TestData.RequireBundle();
        var odds = new PackOdds(tables);
        var pool = tables.EgoTier.Keys.OrderBy(id => id).ToList();
        Assert.NotEmpty(pool);

        for (var grade = 1; grade <= 6; grade++)
        {
            var want = Calibration.EgoTierByPackGrade[grade - 1];
            var rng = new Rng(1000 + grade);
            var counts = new int[5];
            const int draws = 20_000;
            for (var i = 0; i < draws; i++)
            {
                var tier = odds.TierOfEgo(odds.DrawEgo(rng, null, grade));
                counts[Math.Clamp(tier - 1, 0, 4)]++;
            }
            for (var tier = 0; tier < 5; tier++)
                Assert.True(Math.Abs(counts[tier] / (double)draws - want[tier]) < 0.025,
                    $"grade {grade} E.G.O tier {tier + 1} drawn {counts[tier] / (double)draws:P2} "
                    + $"vs measured {want[tier]:P2}");
        }
    }


    private async Task RetireRunAsync(WireRunStateView state)
    {
        if (state.status is not (LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
            or LimtoRunStatus.EndGiveUp))
        {
            var reply = await _engine.GiveUpAsync(new ReqGiveUp { runningId = 1, seq = state.seq });
            if (reply.Ok) state = NextState(reply);
        }

        var info = As<WireGetInfoResult>(await _engine.GetInfoAsync(new ReqGetInfo { runningId = 1 }));
        if (info.run is null) return;
        await _engine.AcquireRewardAsync(new ReqAcquireReward
        {
            runningId = 1, seq = info.run.state!.seq,
        });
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
            {
                // A roll also lists rooms already entered (the real server does), so a probe that
                // must make progress prefers a fresh room; `shallow` keeps the old dawdle mode.
                var reachable = state.lastRoll!.reachableRoomIds;
                var fresh = reachable.Where(id => !state.visitedRoomIds.Contains(id)).ToList();
                var pick = fresh.Count > 0
                    ? (shallow ? fresh[0] : fresh[^1])
                    : (shallow ? reachable[0] : reachable[^1]);
                return await _engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq, roomId = pick,
                });
            }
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

    /// <summary>Unweighted BFS over the wire map (mirrors <c>RunMap.Distances</c>).</summary>
    private static Dictionary<int, int> Distances(WireMap map, int from)
    {
        var dist = new Dictionary<int, int> { [from] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var link in map.links)
            {
                var next = link.a == cur ? link.b : link.b == cur ? link.a : -1;
                if (next < 0 || dist.ContainsKey(next)) continue;
                dist[next] = dist[cur] + 1;
                queue.Enqueue(next);
            }
        }
        return dist;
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
