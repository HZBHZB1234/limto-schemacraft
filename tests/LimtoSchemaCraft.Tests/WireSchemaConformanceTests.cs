using System.Text.Json;
using System.Text.Json.Nodes;
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;
using Xunit;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Protocol conformance against the capture corpus.
///
/// `data/wire-schema.json` is generated from 51 981 real LimtoChess responses
/// (`tools/limto_wireschema.py`): for every endpoint and every object path it records the key
/// set the official server actually sent there. A serialized response from this plugin must
/// never introduce a key at a path the real server never used — that is the class of bug
/// (an invented field, a renamed one, a DTO that kept a null) no round-trip test can see,
/// because we would be checking our own output against itself.
///
/// The test plays a full run through every endpoint, so all response shapes get exercised.
/// </summary>
public sealed class WireSchemaConformanceTests
{
    private static JsonObject LoadSchema()
    {
        var path = Path.Combine(FindRepoRoot(), "data", "wire-schema.json");
        Assert.True(File.Exists(path), $"missing wire schema fixture: {path}");
        var node = JsonNode.Parse(File.ReadAllText(path))!;
        return node["endpoints"]!.AsObject();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "limto-schemacraft.slnx")) ||
                Directory.Exists(Path.Combine(dir.FullName, "src")) &&
                Directory.Exists(Path.Combine(dir.FullName, "data")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    [SkippableFact]
    public async Task EveryResponseShapeUsesOnlyFieldsTheRealServerSends()
    {
        var bundle = TestData.RequireBundle();
        var schema = LoadSchema();
        var dir = Path.Combine(Path.GetTempPath(), "limto-wire-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new RunStore(dir);
            var engine = new LimtoEngine(bundle, store);
            var seen = new HashSet<string>();

            void Check(string endpoint, object? result)
            {
                if (result is null) return;
                var shape = schema[endpoint];
                Assert.True(shape is not null, $"endpoint {endpoint} is not in the corpus schema");
                var objects = shape!["objects"]!.AsObject();
                var json = JsonNode.Parse(LimtoJson.Serialize(result))!;
                Walk(json, "", endpoint, objects, seen);
            }

            var info = await engine.GetInfoAsync(new ReqGetInfo { runningId = 1 });
            Assert.True(info.Ok, info.ErrorMessage);
            Check("GetLimtoChessInfo", info.Result);

            var auto = await engine.RollAutoSelectAsync(new ReqRollAutoSelect { runningId = 1 });
            if (auto.Ok) Check("RollLimtoChessAutoSelect", auto.Result);

            var start = await engine.StartAsync(new ReqStart
            {
                runningId = 1, isAutoSelect = true, deckId = 1, startPersonalityIds = new List<int>(),
            });
            Assert.True(start.Ok, start.ErrorMessage);
            Check("StartLimtoChess", start.Result);

            var state = ((WireStartResult)start.Result!).run!.state!;
            for (var guard = 0; guard < 6000; guard++)
            {
                if (state.status is LimtoRunStatus.EndClear or LimtoRunStatus.EndFail
                    or LimtoRunStatus.EndGiveUp) break;

                if (state.temptation is not null)
                {
                    var t = await engine.SelectTemptationAsync(new ReqSelectTemptation
                    {
                        runningId = 1, seq = state.seq, isAccept = false, slotIndex = 0,
                    });
                    if (t.Ok) Check("SelectLimtoChessTemptation", t.Result);
                    state = NextState(t);
                    continue;
                }

                var pending = state.pending;
                if (state.status == LimtoRunStatus.Choice && pending is not null)
                {
                    switch (pending.kind)
                    {
                        case LimtoChoiceKind.SectionBossReward:
                        {
                            var r = await engine.SelectSectionBossRewardAsync(
                                new ReqSelectSectionBossReward
                                {
                                    runningId = 1, seq = state.seq, optionIndex = 0, giftIndex = 0,
                                });
                            if (r.Ok) Check("SelectLimtoChessSectionBossReward", r.Result);
                            state = NextState(r);
                            continue;
                        }
                        case LimtoChoiceKind.Pack:
                        {
                            var r = await engine.RerollPackCardAsync(new ReqRerollPackCard
                            {
                                runningId = 1, seq = state.seq, cardIndex = 0,
                            });
                            if (r.Ok) Check("RerollLimtoChessPackCard", r.Result);
                            if (r.Ok) state = NextState(r);

                            var take = (pending.selectCount ?? 1) > 0
                                ? Enumerable.Range(0, Math.Min(pending.selectCount ?? 1,
                                    pending.cards?.Count ?? 0)).ToList()
                                : new List<int>();
                            var c = await engine.SelectChoiceAsync(new ReqSelectChoice
                            {
                                runningId = 1, seq = state.seq, kind = LimtoChoiceKind.Pack,
                                selectedIndexes = take, shardIndexes = new List<int>(),
                                targetSinnerIds = new List<int>(), targetGiftIds = new List<int>(),
                                cardIndex = 0, rosterDropSinnerIds = new List<int>(),
                            });
                            if (c.Ok) Check("SelectLimtoChessChoice", c.Result);
                            state = NextState(c);
                            continue;
                        }
                        case LimtoChoiceKind.PackOffer:
                        {
                            var r = await engine.RerollPackAsync(new ReqRerollPack
                            {
                                runningId = 1, seq = state.seq, index = 0,
                            });
                            if (r.Ok) Check("RerollLimtoChessPack", r.Result);
                            if (r.Ok) state = NextState(r);

                            var c = await engine.SelectChoiceAsync(new ReqSelectChoice
                            {
                                runningId = 1, seq = state.seq, kind = LimtoChoiceKind.PackOffer,
                                selectedIndexes = new List<int> { 0 },
                            });
                            if (c.Ok) Check("SelectLimtoChessChoice", c.Result);
                            state = NextState(c);
                            continue;
                        }
                        default:
                        {
                            var c = await engine.SelectChoiceAsync(new ReqSelectChoice
                            {
                                runningId = 1, seq = state.seq, kind = pending.kind,
                                selectedIndexes = new List<int> { 0 },
                                shardIndexes = new List<int>(),
                                rosterDropSinnerIds = new List<int>(),
                                cardIndex = 0,
                            });
                            if (c.Ok) Check("SelectLimtoChessChoice", c.Result);
                            state = NextState(c);
                            continue;
                        }
                    }
                }

                if (state.status == LimtoRunStatus.InBattle)
                {
                    var r = await engine.EndBattleAsync(new ReqEndBattle
                    {
                        runningId = 1, seq = state.seq, isWin = true,
                        mpList = new List<ReqMpReport>(), damageList = new List<ReqDamageReport>(),
                        formationOrder = new List<ReqFormationOrder>(), retryCount = 0,
                        isGiveUp = false,
                    });
                    if (r.Ok) Check("EndLimtoChessBattle", r.Result);
                    state = NextState(r);
                    continue;
                }

                if (state.status == LimtoRunStatus.MoveSelect && state.lastRoll is not null)
                {
                    // A roll also lists rooms already entered; walking into one is a no-op
                    // corridor, so prefer a fresh room or this probe burns the section's rolls.
                    var target = state.lastRoll.reachableRoomIds
                        .FirstOrDefault(id => !state.visitedRoomIds.Contains(id), -1);
                    if (target == -1) target = state.lastRoll.reachableRoomIds.FirstOrDefault(-1);
                    var r = await engine.MoveAsync(new ReqMove
                    {
                        runningId = 1, seq = state.seq, roomId = target,
                    });
                    if (r.Ok) Check("MoveLimtoChessRoom", r.Result);
                    state = NextState(r);
                    continue;
                }

                var roll = await engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = state.seq });
                if (roll.Ok) Check("RollLimtoChessDice", roll.Result);
                state = NextState(roll);
            }

            var report = await engine.GetReportAsync(new ReqGetReport { runningId = 1 });
            Assert.True(report.Ok, report.ErrorMessage);
            Check("GetLimtoChessReport", report.Result);

            var acquire = await engine.AcquireRewardAsync(new ReqAcquireReward
            {
                runningId = 1, seq = state.seq,
            });
            Assert.True(acquire.Ok, acquire.ErrorMessage);
            Check("AcquireLimtoChessReward", acquire.Result);

            // Sanity: the run really did reach the end, so the shapes above are complete.
            Assert.Contains(state.status, new[]
            {
                LimtoRunStatus.EndClear, LimtoRunStatus.EndFail, LimtoRunStatus.EndGiveUp,
            });
            Assert.True(seen.Count > 40, $"only {seen.Count} object shapes exercised");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static void Walk(JsonNode node, string path, string endpoint, JsonObject objects,
        HashSet<string> seen)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                if (objects[path] is not JsonObject known)
                    throw new Xunit.Sdk.XunitException(
                        $"{endpoint}: object path '{path}' never appears in the corpus");
                var allowed = known["keys"]!.AsArray().Select(k => k!.GetValue<string>())
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var (key, _) in obj)
                {
                    if (!allowed.Contains(key))
                        throw new Xunit.Sdk.XunitException(
                            $"{endpoint}: '{path}' carries key '{key}', which the real server "
                            + $"never sends there (allowed: {string.Join(", ", allowed.OrderBy(k => k))})");
                }
                seen.Add(endpoint + "|" + path);
                foreach (var (key, value) in obj)
                {
                    if (value is null) continue;
                    Walk(value, path.Length == 0 ? key : path + "." + key, endpoint, objects, seen);
                }
                break;
            }
            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is null) continue;
                    Walk(item, path, endpoint, objects, seen);
                }
                break;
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
}
