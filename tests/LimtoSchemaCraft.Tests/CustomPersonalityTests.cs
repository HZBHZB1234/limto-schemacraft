using System.Text.Json;
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Lethe mods add custom identities (<c>custom_limbus_data/personality/*.json</c>). The client
/// builds its SchemaCraft catalogue from the live static tables, so those ids reach
/// StartLimtoChess; the server only has official tables. These tests pin the server-side
/// discovery, pricing and roster mapping of the custom identities.
/// </summary>
public class CustomPersonalityTests : IDisposable
{
    private readonly string _dir;

    public CustomPersonalityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "limto-custom-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static string WriteMod(string root, string dirName, string configJson,
        params (string relativePath, string content)[] files)
    {
        var modDir = Path.Combine(root, dirName);
        Directory.CreateDirectory(modDir);
        if (configJson is not null) File.WriteAllText(Path.Combine(modDir, "config.json"), configJson);
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(modDir, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return modDir;
    }

    // ── discovery / parsing ───────────────────────────────────────────────────

    [Fact]
    public void LoadParsesEnabledModsAndSkipsDisabledBrokenOrInvalidEntries()
    {
        var root = Path.Combine(_dir, "mods");
        Directory.CreateDirectory(root);

        WriteMod(root, "ModA", """{"modName":"ModA"}""",
            ("custom_limbus_data/personality/Hiro.json", """
                {"list":[
                  {"id":104970,"characterId":4,"rank":3,
                   "skillKeywordList":["Laceration","Combustion"],
                   "associationList":["Witch","WitchIsland"]},
                  {"id":900002,"characterId":0}
                ]}
                """));

        WriteMod(root, "ModDisabled", """{"modName":"DISABLED_ModDisabled"}""",
            ("custom_limbus_data/personality/D.json", """{"list":[{"id":900003,"characterId":1}]}"""));

        WriteMod(root, "ModMissingDep", """{"modName":"ModMissingDep","dependenciesList":["DoesNotExist"]}""",
            ("custom_limbus_data/personality/D.json", """{"list":[{"id":900008,"characterId":1}]}"""));

        WriteMod(root, "ModExcluded", """{"modName":"ModExcluded","excludedFilesList":["Skip.json"]}""",
            ("custom_limbus_data/personality/Skip.json", """{"list":[{"id":900004,"characterId":1}]}"""));

        WriteMod(root, "ModBroken", """{"modName":"ModBroken"}""",
            ("custom_limbus_data/personality/Bad.json", "{not json"));

        WriteMod(root, "ModHidden", """{"modName":"ModHidden"}""",
            ("custom_limbus_data/personality/H.json", """{"list":[{"id":900006,"characterId":1,"hidden":true}]}"""));

        WriteMod(root, "ModOfficialCollision", """{"modName":"ModOfficialCollision"}""",
            ("custom_limbus_data/personality/O.json", """{"list":[{"id":10101,"characterId":1}]}"""));

        WriteMod(root, "ModNested", """{"modName":"Mod Nested"}""",
            ("custom_limbus_data/personality/part2/Deep.json",
                """{"list":[{"id":900005,"characterId":7,"rank":1,"season":0}]}"""));

        var warnings = new List<string>();
        var index = CustomPersonalityIndex.Load(root,
            officialIds: new HashSet<int> { 10101 },
            warn: warnings.Add);

        Assert.Equal(2, index.Count);
        Assert.Equal(new[] { 104970, 900005 }, index.All.Select(r => r.personalityId).ToArray());

        var hiro = index.Find(104970)!;
        Assert.Equal(4, hiro.characterId);
        Assert.Equal(3, hiro.rank);
        Assert.Equal(0, hiro.season);
        Assert.Equal(2, hiro.cost);
        Assert.Equal("ModA", hiro.mod);
        Assert.Equal(new[] { "Laceration", "Combustion" }, hiro.keywords);
        Assert.Equal(new[] { "Witch", "WitchIsland" }, hiro.associations);

        // Mod Nested only loads because "Mod Nested" is the modName; the dependency key
        // lookup uses the underscore-normalized name, exactly like Lethe's modDict.
        var nested = index.Find(900005)!;
        Assert.Equal(7, nested.characterId);
        Assert.Equal("Mod_Nested", nested.mod);
        Assert.Equal(0, nested.cost); // rank 1, season 0 -> 3 - 2 - 1

        Assert.Contains(warnings, w => w.Contains("10101", StringComparison.Ordinal));
        Assert.Null(index.Find(900002));
        Assert.Null(index.Find(900003));
        Assert.Null(index.Find(900004));
        Assert.Null(index.Find(900006));
        Assert.Null(index.Find(900008));
    }

    [Fact]
    public void DuplicateIdsAcrossModsKeepTheFirstInOrdinalOrder()
    {
        var root = Path.Combine(_dir, "mods");
        WriteMod(root, "A_First", """{"modName":"A_First"}""",
            ("custom_limbus_data/personality/P.json", """{"list":[{"id":900010,"characterId":2}]}"""));
        WriteMod(root, "B_Second", """{"modName":"B_Second"}""",
            ("custom_limbus_data/personality/P.json", """{"list":[{"id":900010,"characterId":9}]}"""));

        var index = CustomPersonalityIndex.Load(root);
        Assert.Equal(1, index.Count);
        Assert.Equal(2, index.Find(900010)!.characterId);
        Assert.Equal("A_First", index.Find(900010)!.mod);
    }

    [Fact]
    public void MissingModsRootYieldsAnEmptyIndex()
    {
        Assert.True(CustomPersonalityIndex.Load(Path.Combine(_dir, "nope")).IsEmpty);
        Assert.True(CustomPersonalityIndex.Load(null).IsEmpty);
        Assert.True(CustomPersonalityIndex.Empty.IsEmpty);
    }

    // ── cost formula ──────────────────────────────────────────────────────────

    [Fact]
    public void CostMatchesTheClientCurve()
    {
        // Custom mods normally omit updatedDate, giving bucket 0 (base 3); season is
        // regular when omitted (0). Rank deltas are [-2,-1,0].
        Assert.Equal(2, PersonalityCost.For(104970, 4, 3, 0, 0));   // rank 3, regular
        Assert.Equal(1, PersonalityCost.For(900001, 4, 2, 0, 0));   // rank 2, regular
        Assert.Equal(0, PersonalityCost.For(900002, 4, 1, 0, 0));   // rank 1, regular

        // Non-regular (season != 0) skips RegularCostDelta.
        Assert.Equal(5, PersonalityCost.For(11633, 2, 3, 8000, 20260305)); // bucket 6 -> base 5
        Assert.Equal(3, PersonalityCost.For(900003, 2, 3, 8000, 0));      // bucket 0 -> base 3

        // Bucket boundaries follow SeasonStartDates (>= starts the next bucket).
        Assert.Equal(3, PersonalityCost.For(900004, 1, 3, 1, 20240321));
        Assert.Equal(4, PersonalityCost.For(900005, 1, 3, 1, 20240328));
        Assert.Equal(6, PersonalityCost.For(900006, 1, 3, 1, 20260917));

        // The sinner's LCB default is always LcbCost, regardless of its metadata.
        Assert.Equal(0, PersonalityCost.For(10401, 4, 3, 8, 20260924));

        // Clamped into [MinCost, MaxCost] from the dials.
        var raised = new CatalogDials { MaxCost = 4 };
        Assert.Equal(4, PersonalityCost.For(900007, 1, 3, 1, 20260917, raised));
    }

    [SkippableFact]
    public void CostFormulaMatchesEveryOfficialCatalogueRow()
    {
        var root = TestData.Root;
        Skip.If(root is null, "static data not found");
        var bundle = TestData.RequireBundle();
        var personalityDir = Path.Combine(root!, "static-data", "personality");
        Skip.IfNot(Directory.Exists(personalityDir), "personality table not available");

        var rows = new Dictionary<int, (int characterId, int rank, int season, int updatedDate)>();
        foreach (var file in Directory.EnumerateFiles(personalityDir, "*.json", SearchOption.AllDirectories))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("list", out var list)
                || list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in list.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id)) continue;
                var characterId = item.TryGetProperty("characterId", out var c) && c.TryGetInt32(out var cv) ? cv : 0;
                var rank = item.TryGetProperty("rank", out var r) && r.TryGetInt32(out var rv) ? rv : 0;
                var season = item.TryGetProperty("season", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
                var updated = item.TryGetProperty("updatedDate", out var u) && u.TryGetInt32(out var uv) ? uv : 0;
                rows[id] = (characterId, rank, season, updated);
            }
        }

        var dials = bundle.CostDials;
        var checkedRows = 0;
        var mismatches = new List<string>();
        foreach (var p in bundle.Catalog!.personalityList)
        {
            if (!rows.TryGetValue(p.personalityId, out var meta)) continue;
            checkedRows++;
            var calc = PersonalityCost.For(p.personalityId, meta.characterId, meta.rank, meta.season,
                meta.updatedDate, dials);
            if (calc != p.cost)
                mismatches.Add($"{p.personalityId}: catalog {p.cost}, formula {calc}");
        }

        Assert.True(checkedRows > 100, $"only {checkedRows} official rows had personality metadata");
        Assert.True(mismatches.Count == 0, string.Join("; ", mismatches));
    }

    // ── engine: start / roster ────────────────────────────────────────────────

    private LimtoEngine NewEngine(CustomPersonalityIndex custom) =>
        new(TestData.RequireBundle(), new RunStore(Path.Combine(_dir, "store")), custom: custom);

    private static CustomPersonalityRow Row(int id, int characterId, int cost,
        params (string key, string value)[] labels)
    {
        var row = new CustomPersonalityRow
        {
            personalityId = id,
            characterId = characterId,
            cost = cost,
            rank = 3,
            mod = "Test",
        };
        foreach (var (key, value) in labels)
            if (key == "keyword") row.keywords.Add(value);
            else if (key == "association") row.associations.Add(value);
        return row;
    }

    private static readonly int[] OfficialFill = { 10101, 10201, 10301 };

    [SkippableFact]
    public async Task ManualFormationWithCustomPersonalityStartsAndFillsTheRealSinnerSlot()
    {
        var bundle = TestData.RequireBundle();
        var custom = CustomPersonalityIndex.FromRows(new[] { Row(104970, 4, 2) });
        var engine = new LimtoEngine(bundle, new RunStore(Path.Combine(_dir, "store")), custom: custom);

        var ids = OfficialFill.Concat(new[] { 104970 }).ToList();
        var reply = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false, startPersonalityIds = ids,
        });
        Assert.True(reply.Ok, $"start failed: {reply.ErrorCode} {reply.ErrorMessage}");
        var state = Assert.IsType<WireStartResult>(reply.Result).run!.state!;

        var slot = state.sinners.Single(s => s.sinnerId == 4);
        Assert.Equal(104970, slot.personalityId);
        Assert.Equal(1, slot.sync);
        Assert.Equal(0, slot.mp);
        Assert.True(slot.order > 0);
        Assert.Single(slot.egos!);
        Assert.Equal(20401, slot.egos![0].egoId);
        Assert.Equal(3, slot.egos[0].level);

        // Official slots still use the official id -> sinner mapping.
        Assert.Equal(10101, state.sinners.Single(s => s.sinnerId == 1).personalityId);
        Assert.Equal(10201, state.sinners.Single(s => s.sinnerId == 2).personalityId);
        Assert.Equal(10301, state.sinners.Single(s => s.sinnerId == 3).personalityId);
    }

    [SkippableFact]
    public async Task UnknownPersonalityIsStillRejected()
    {
        var engine = NewEngine(CustomPersonalityIndex.FromRows(new[] { Row(104970, 4, 2) }));
        var reply = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false,
            startPersonalityIds = OfficialFill.Concat(new[] { 999999 }).ToList(),
        });
        Assert.False(reply.Ok);
        Assert.Equal(LimtoError.InvalidState, reply.ErrorCode);
        Assert.Contains("unknown personality", reply.ErrorMessage);
    }

    [SkippableFact]
    public async Task CustomPersonalityCostCountsAgainstTheManualBudget()
    {
        var bundle = TestData.RequireBundle();
        var official = bundle.Catalog!.personalityList
            .First(p => p.cost > 0 && LimtoEngine.SinnerOf(p.personalityId) != 4);
        // Make the pair exceed manualBudget (6) by exactly one point.
        var customCost = 6 - official.cost + 1;
        var engine = new LimtoEngine(bundle, new RunStore(Path.Combine(_dir, "store")),
            custom: CustomPersonalityIndex.FromRows(new[] { Row(190001, 4, customCost) }));

        var reply = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false,
            startPersonalityIds = new List<int> { official.personalityId, 190001 },
        });
        Assert.False(reply.Ok);
        Assert.Equal(LimtoError.InvalidState, reply.ErrorCode);
        Assert.Contains("budget", reply.ErrorMessage);
    }

    [SkippableFact]
    public async Task TwoPersonalitiesForTheSameSinnerAreRejected()
    {
        var bundle = TestData.RequireBundle();
        var officialFor4 = bundle.Catalog!.personalityList
            .First(p => LimtoEngine.SinnerOf(p.personalityId) == 4);
        var engine = new LimtoEngine(bundle, new RunStore(Path.Combine(_dir, "store")),
            custom: CustomPersonalityIndex.FromRows(new[] { Row(190002, 4, 0) }));

        var reply = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false,
            startPersonalityIds = new List<int> { officialFor4.personalityId, 190002 },
        });
        Assert.False(reply.Ok);
        Assert.Equal(LimtoError.InvalidState, reply.ErrorCode);
        Assert.Contains("same sinner", reply.ErrorMessage);
    }

    [SkippableFact]
    public async Task CustomPersonalityWithAnOutOfRangeCharacterIdIsTreatedAsUnknown()
    {
        var engine = NewEngine(CustomPersonalityIndex.FromRows(new[] { Row(190003, 13, 0) }));
        var reply = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false,
            startPersonalityIds = OfficialFill.Concat(new[] { 190003 }).ToList(),
        });
        Assert.False(reply.Ok);
        Assert.Equal(LimtoError.InvalidState, reply.ErrorCode);
        Assert.Contains("unknown personality", reply.ErrorMessage);
    }

    // ── engine: full run with a custom starting identity ─────────────────────

    [SkippableFact]
    public async Task ARunWithACustomStartingPersonalityCanBeFinished()
    {
        var bundle = TestData.RequireBundle();
        var custom = CustomPersonalityIndex.FromRows(new[]
        {
            Row(104970, 4, 2, ("keyword", "Laceration"), ("association", "Witch")),
        });
        var engine = new LimtoEngine(bundle, new RunStore(Path.Combine(_dir, "store")), custom: custom);

        var start = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false,
            startPersonalityIds = OfficialFill.Concat(new[] { 104970 }).ToList(),
        });
        Assert.True(start.Ok, $"start failed: {start.ErrorCode} {start.ErrorMessage}");
        var state = Assert.IsType<WireStartResult>(start.Result).run!.state!;
        Assert.Equal(104970, state.sinners.Single(s => s.sinnerId == 4).personalityId);

        var steps = 0;
        while (state.status is LimtoRunStatus.Explore or LimtoRunStatus.MoveSelect
               or LimtoRunStatus.InBattle or LimtoRunStatus.Choice)
        {
            Assert.True(steps++ < 4000, "run did not terminate");
            var reply = await AdvanceAsync(engine, state);
            Assert.True(reply.Ok, $"step failed: {reply.ErrorCode} {reply.ErrorMessage}");
            var next = NextState(reply);
            Assert.True(next.seq > state.seq, $"seq did not advance: {state.seq} -> {next.seq}");
            state = next;
        }

        Assert.Contains(state.status,
            new[] { LimtoRunStatus.EndClear, LimtoRunStatus.EndFail, LimtoRunStatus.EndGiveUp });

        // Report + acquire must handle a roster that carried (or replaced) a custom id.
        var reportReply = await engine.GetReportAsync(new ReqGetReport { runningId = 1 });
        Assert.True(reportReply.Ok, $"report failed: {reportReply.ErrorCode} {reportReply.ErrorMessage}");

        var acquire = await engine.AcquireRewardAsync(new ReqAcquireReward
        {
            runningId = 1, seq = state.seq,
        });
        Assert.True(acquire.Ok, $"acquire failed: {acquire.ErrorCode} {acquire.ErrorMessage}");
        Assert.Equal(1, Assert.IsType<WireAcquireResult>(acquire.Result).record.playCount);
    }

    private static WireRunStateView NextState(Reply reply) => reply.Result switch
    {
        WireRollDiceResult r => r.state!,
        WireMoveResult r => r.state!,
        WireEndBattleResult r => r.state!,
        WireChoiceResult r => r.state!,
        WireOutcomeResult r => r.state!,
        _ => throw new InvalidOperationException("unexpected result type " + reply.Result?.GetType().Name),
    };

    private static async Task<Reply> AdvanceAsync(LimtoEngine engine, WireRunStateView state)
    {
        switch (state.status)
        {
            case LimtoRunStatus.Explore:
                return await engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = state.seq });

            case LimtoRunStatus.MoveSelect:
                var reachable = state.lastRoll!.reachableRoomIds;
                Assert.NotEmpty(reachable);
                var fresh = reachable.Where(id => !state.visitedRoomIds.Contains(id)).ToList();
                var target = fresh.Count > 0 ? fresh[^1] : reachable[^1];
                return await engine.MoveAsync(new ReqMove
                {
                    runningId = 1, seq = state.seq, roomId = target,
                });

            case LimtoRunStatus.InBattle:
                return await engine.EndBattleAsync(new ReqEndBattle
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
                    return await engine.SelectTemptationAsync(new ReqSelectTemptation
                    {
                        runningId = 1, seq = state.seq, isAccept = false, slotIndex = 0,
                    });
                }

                var pending = state.pending;
                Assert.NotNull(pending);
                if (pending!.kind == LimtoChoiceKind.SectionBossReward)
                {
                    return await engine.SelectSectionBossRewardAsync(new ReqSelectSectionBossReward
                    {
                        runningId = 1, seq = state.seq, optionIndex = 0, giftIndex = 0,
                    });
                }

                var picks = pending.kind == LimtoChoiceKind.Pack
                    ? Enumerable.Range(0, pending.selectCount ?? 1).ToList()
                    : new List<int> { 0 };
                return await engine.SelectChoiceAsync(new ReqSelectChoice
                {
                    runningId = 1, seq = state.seq, kind = pending.kind, selectedIndexes = picks,
                });

            default:
                throw new InvalidOperationException($"run ended in status {state.status}");
        }
    }
}
