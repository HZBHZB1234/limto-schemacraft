using System.Reflection;
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// A personality (and every EGO in its slot) must stay in the row of the sinner encoded in its
/// id. Recruiting into an empty row used to reuse the first free row and seed that row's base
/// EGO, leaving e.g. 10402 in sinnerId=1 with Yi Sang's 20101.
/// </summary>
public class RosterIdentityTests
{
    private static int Owner(int id) => LimtoEngine.SinnerOf(id);

    private static void TakePersonality(LimtoEngine engine, RunState run, WirePackCard card) =>
        typeof(LimtoEngine)
            .GetMethod("TakePersonality", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(engine, new object?[] { run, card, null });

    private static void EquipEgo(LimtoEngine engine, RunState run, WirePackCard card) =>
        typeof(LimtoEngine)
            .GetMethod("EquipEgo", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(engine, new object?[] { run, card });

    private static async Task<(LimtoEngine Engine, RunStore Store, StoreSnapshot Snap)> StartAsync(string dir)
    {
        var bundle = TestData.RequireBundle();
        var catalog = bundle.Catalog!.personalityList;
        var target = catalog.FirstOrDefault(p => p.personalityId == 10402)
                     ?? catalog.First(p => Owner(p.personalityId) == 4);
        // Leave both sinner 1's row and the target's row empty, so the buggy first-empty lookup
        // picks a row that does not belong to the recruited personality.
        var lineup = catalog
            .Where(p => Owner(p.personalityId) != 1 && Owner(p.personalityId) != Owner(target.personalityId))
            .GroupBy(p => Owner(p.personalityId))
            .Select(g => g.OrderBy(p => p.cost).ThenBy(p => p.personalityId).First())
            .OrderBy(p => p.cost).ThenBy(p => p.personalityId)
            .Take(4).Select(p => p.personalityId).ToList();

        var store = new RunStore(dir);
        var engine = new LimtoEngine(bundle, store);
        var started = await engine.StartAsync(new ReqStart
        {
            runningId = 1, isAutoSelect = false, startPersonalityIds = lineup,
        });
        Assert.True(started.Ok, $"{started.ErrorCode}: {started.ErrorMessage}");
        return (engine, store, await store.LoadAsync());
    }

    [SkippableFact]
    public async Task RecruitingANewPersonalityUsesThatSinnersOwnEmptyRow()
    {
        var dir = Path.Combine(Path.GetTempPath(), "limto-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var (engine, _, snap) = await StartAsync(dir);
            var run = snap.run!;
            var targetId = 10402;
            var targetSinner = Owner(targetId);
            var before = run.sinners.First(s => s.sinnerId == targetSinner);
            var strayBefore = run.sinners.First(s => s.sinnerId == 1);
            Assert.Equal(0, before.personalityId);
            Assert.Equal(0, strayBefore.personalityId);

            TakePersonality(engine, run, new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = targetId, sinnerId = targetSinner, sync = 1,
            });

            var home = run.sinners.Single(s => s.sinnerId == targetSinner);
            Assert.Equal(targetId, home.personalityId);
            Assert.Equal(20000 + targetSinner * 100 + 1, Assert.Single(home.egos!).egoId);
            Assert.Equal(0, run.sinners.Single(s => s.sinnerId == 1).personalityId);
            Assert.Empty(run.sinners.Single(s => s.sinnerId == 1).egos!);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [SkippableFact]
    public async Task StaleCardSinnerHintsCannotCrossPersonalityOrEgoSlots()
    {
        var dir = Path.Combine(Path.GetTempPath(), "limto-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var (engine, _, snap) = await StartAsync(dir);
            var run = snap.run!;
            var targetId = 10402;
            var targetSinner = Owner(targetId);

            // Both cards deliberately lie about their sinnerId (1). The id is authoritative.
            TakePersonality(engine, run, new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = targetId, sinnerId = 1, sync = 1,
            });
            EquipEgo(engine, run, new WirePackCard
            {
                cardType = LimtoCardType.Ego,
                id = 20402, sinnerId = 1,
            });

            var home = run.sinners.Single(s => s.sinnerId == targetSinner);
            var stray = run.sinners.Single(s => s.sinnerId == 1);
            Assert.Equal(targetId, home.personalityId);
            Assert.Equal(20402, Assert.Single(home.egos!, e => e.egoId == 20402).egoId);
            Assert.DoesNotContain(home.egos!, e => Owner(e.egoId) != targetSinner);
            Assert.Equal(0, stray.personalityId);
            Assert.Empty(stray.egos!);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [SkippableFact]
    public async Task LegacyCrossSlotSaveIsRepairedOnInfoAndBeforeTheNextMutation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "limto-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var (engine, store, snap) = await StartAsync(dir);
            var run = snap.run!;
            var targetId = 10402;
            var targetSinner = Owner(targetId);

            // Reproduce the bytes the buggy code wrote: Ryoshu's 10402 in sinner 1's row with
            // Yi Sang's base EGO 20101; her real row is empty. Duplicate the same id in the home
            // row with a foreign EGO too to cover the dedupe / clean-up path.
            var wrong = run.sinners.Single(s => s.sinnerId == 1);
            wrong.personalityId = targetId; wrong.sync = 2; wrong.order = 5;
            wrong.egos = new List<WireEgoSlot> { new() { egoId = 20101, level = 3 } };
            var home = run.sinners.Single(s => s.sinnerId == targetSinner);
            home.personalityId = targetId; home.sync = 2; home.order = 6;
            home.egos = new List<WireEgoSlot>
            {
                new() { egoId = 20000 + targetSinner * 100 + 1, level = 4 },
                new() { egoId = 20101, level = 3 },
            };
            await store.SaveAsync(snap);

            var info = await engine.GetInfoAsync(new ReqGetInfo());
            Assert.True(info.Ok, $"{info.ErrorCode}: {info.ErrorMessage}");
            var shown = Assert.IsType<WireGetInfoResult>(info.Result);
            var shownWrong = shown.run!.state!.sinners.Single(s => s.sinnerId == 1);
            var shownHome = shown.run!.state!.sinners.Single(s => s.sinnerId == targetSinner);
            Assert.Equal(0, shownWrong.personalityId);
            Assert.Equal(targetId, shownHome.personalityId);
            Assert.Equal(20000 + targetSinner * 100 + 1, Assert.Single(shownHome.egos!).egoId);

            // A normal request persists the normalized roster (WithRunAsync runs before its body).
            var roll = await engine.RollDiceAsync(new ReqRollDice { runningId = 1, seq = shown.run!.state!.seq });
            Assert.True(roll.Ok, $"{roll.ErrorCode}: {roll.ErrorMessage}");
            var saved = (await store.LoadAsync()).run!;
            Assert.Equal(0, saved.sinners.Single(s => s.sinnerId == 1).personalityId);
            Assert.Equal(targetId, saved.sinners.Single(s => s.sinnerId == targetSinner).personalityId);
            Assert.Equal(20000 + targetSinner * 100 + 1,
                Assert.Single(saved.sinners.Single(s => s.sinnerId == targetSinner).egos!).egoId);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [SkippableFact]
    public void ANewRecruitGetsTheNextFreeOrderNotACountBasedDuplicate()
    {
        // Five members with gaps in their order numbers (as happens after drops/battle
        // formation changes); a six/7th member must not reuse an occupied order number.
        // The card also carries a deliberately stale sinnerId hint: only its id owns it.
        var dir = Path.Combine(Path.GetTempPath(), "limto-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var bundle = TestData.RequireBundle();
            var engine = new LimtoEngine(bundle, new RunStore(dir));
            var run = new RunState { runningId = 1, section = 5 };
            for (var sinnerId = 1; sinnerId <= 12; sinnerId++)
                run.sinners.Add(new WireSinnerSlot { sinnerId = sinnerId });
            var owned = new[]
            {
                (sinnerId: 2, personalityId: 10216, order: 1),
                (sinnerId: 3, personalityId: 10316, order: 2),
                (sinnerId: 4, personalityId: 10403, order: 3),
                (sinnerId: 7, personalityId: 10717, order: 6),
                (sinnerId: 8, personalityId: 10813, order: 7),
            };
            foreach (var (sinnerId, personalityId, order) in owned)
            {
                var s = run.sinners.First(x => x.sinnerId == sinnerId);
                s.personalityId = personalityId;
                s.order = order;
            }

            var card = new WirePackCard
            {
                cardType = LimtoCardType.Personality,
                id = 11213,
                sinnerId = 1, // stale hint: 11213 belongs to sinner 12
                sync = 1,
            };
            TakePersonality(engine, run, card);

            var home = run.sinners.Single(s => s.sinnerId == 12);
            Assert.Equal(11213, home.personalityId);
            Assert.Equal(8, home.order);
            Assert.Equal(0, run.sinners.Single(s => s.sinnerId == 1).personalityId);
            Assert.Equal(0, run.sinners.Single(s => s.sinnerId == 1).order);
            Assert.Equal(6, run.sinners.Where(s => s.personalityId != 0)
                .Select(s => s.order).Distinct().Count());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
