using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Structural invariants of the generator. Every rule asserted here was verified on the
/// captured corpus first (785 maps); these tests keep the generator from drifting away from
/// them, and they run 300 maps each so a rare bad path cannot hide.
/// </summary>
public class MapGeneratorTests
{
    private const int Samples = 300;

    private static IEnumerable<RunMap> Maps()
    {
        var bundle = TestData.RequireBundle();
        var generator = new MapGenerator(bundle);
        for (var seed = 1; seed <= Samples; seed++)
        {
            yield return generator.Generate(new Rng(seed));
        }
    }

    [SkippableFact]
    public void AlwaysHasFiveSections_BandsAdjacent_RoomsInsideOwnRect()
    {
        var failures = new List<string>();
        foreach (var map in Maps())
        {
            if (map.sectionAreas.Count != 5) failures.Add($"sections={map.sectionAreas.Count}");
            if (map.sectionBossRoomIds.Count != 5) failures.Add($"bosses={map.sectionBossRoomIds.Count}");

            for (var i = 1; i < map.sectionAreas.Count; i++)
            {
                var a = map.sectionAreas[i - 1];
                var b = map.sectionAreas[i];
                var adjacent = a.x + a.width == b.x || b.x + b.width == a.x
                               || a.y + a.height == b.y || b.y + b.height == a.y;
                if (!adjacent) failures.Add($"sections {i}/{i + 1} not adjacent");
            }

            foreach (var room in map.rooms)
            {
                var area = map.sectionAreas[room.section - 1];
                if (room.x < area.x || room.x >= area.x + area.width
                    || room.y < area.y || room.y >= area.y + area.height)
                    failures.Add($"room {room.id} outside section {room.section} rect");
            }
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures.Take(8)));
    }

    [SkippableFact]
    public void EverySectionHasExactlyOneRestAndOneBoss()
    {
        foreach (var map in Maps())
        {
            for (var section = 1; section <= 5; section++)
            {
                var rooms = map.rooms.Where(r => r.section == section).ToList();
                Assert.Equal(1, rooms.Count(r => r.type == LimtoRoomType.Rest));
                var bossType = section == 5 ? LimtoRoomType.FinalBoss : LimtoRoomType.SectionBoss;
                Assert.Equal(1, rooms.Count(r => r.type == bossType));
            }
            Assert.Single(map.rooms, r => r.type == LimtoRoomType.Start);
        }
    }

    [SkippableFact]
    public void RoomsPerSectionStayInTheObservedSupport()
    {
        var observed = new Dictionary<int, HashSet<int>>
        {
            [1] = new() { 8, 9, 10 },
            [2] = new() { 7, 8, 9 },
            [3] = new() { 7, 8, 9, 10 },
            [4] = new() { 7, 8, 9 },
            [5] = new() { 7, 8, 9 },
        };
        foreach (var map in Maps())
        {
            for (var section = 1; section <= 5; section++)
            {
                var count = map.rooms.Count(r => r.section == section);
                Assert.True(observed[section].Contains(count),
                    $"section {section} has {count} rooms: "
                    + string.Join(",", map.rooms.Where(r => r.section == section)
                        .Select(r => $"{r.id}:{r.type}@{r.x},{r.y}")));
            }
        }
    }

    [SkippableFact]
    public void GraphIsConnected_DegreeCapped_BossIsDeepest()
    {
        foreach (var map in Maps())
        {
            var reachable = map.Distances(map.startRoomId);
            Assert.Equal(map.rooms.Count, reachable.Count);

            foreach (var room in map.rooms)
                Assert.True(map.Neighbours(room.id).Count() <= 4,
                    $"room {room.id} degree {map.Neighbours(room.id).Count()}");

            for (var section = 1; section <= 5; section++)
            {
                var rooms = map.rooms.Where(r => r.section == section).ToList();
                var bossId = map.sectionBossRoomIds[section - 1];
                var localDepths = LocalDepths(map, rooms);
                Assert.True(localDepths.Values.Max() == localDepths[bossId],
                    $"section {section}: boss {bossId} ({map.Room(bossId)?.type}) depth "
                    + $"{localDepths.GetValueOrDefault(bossId)}, max "
                    + $"{localDepths.Values.Max()} at room "
                    + $"{localDepths.OrderByDescending(kv => kv.Value).First().Key} "
                    + string.Join(",", rooms.Select(r => $"{r.id}:{r.type}@d{localDepths.GetValueOrDefault(r.id)}")));
            }
        }
    }

    private static Dictionary<int, int> LocalDepths(RunMap map, List<RunRoom> rooms)
    {
        // BFS restricted to the section, starting at its shallowest room.
        var set = rooms.Select(r => r.id).ToHashSet();
        var start = rooms.OrderBy(r => r.depth).First().id;
        var dist = new Dictionary<int, int> { [start] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in map.Neighbours(cur))
            {
                if (!set.Contains(next) || dist.ContainsKey(next)) continue;
                dist[next] = dist[cur] + 1;
                queue.Enqueue(next);
            }
        }
        return dist;
    }

    [SkippableFact]
    public void SameSeedProducesTheSameMap()
    {
        var bundle = TestData.RequireBundle();
        var generator = new MapGenerator(bundle);
        for (var seed = 1; seed <= 20; seed++)
        {
            var a = generator.Generate(new Rng(seed));
            var b = generator.Generate(new Rng(seed));
            Assert.Equal(a.rooms.Count, b.rooms.Count);
            Assert.Equal(a.links.Count, b.links.Count);
            for (var i = 0; i < a.rooms.Count; i++)
            {
                Assert.Equal(a.rooms[i].x, b.rooms[i].x);
                Assert.Equal(a.rooms[i].y, b.rooms[i].y);
                Assert.Equal(a.rooms[i].type, b.rooms[i].type);
                Assert.Equal(a.rooms[i].enemySetId, b.rooms[i].enemySetId);
            }
        }
    }

    [SkippableFact]
    public void PackRoomsCarrySixPacks_WhoseMixesAreRowsOfTheDialsSheet()
    {
        var bundle = TestData.RequireBundle();
        var mixes = bundle.Dials.Pack.MixNormal
            .Concat(bundle.Dials.Pack.MixElite)
            .Where(m => m.Count >= 4)
            .Select(m => (m[0], m[1], m[2], m[3]))
            .ToHashSet();
        Assert.NotEmpty(mixes);

        foreach (var map in Maps().Take(60))
        {
            foreach (var room in map.rooms)
            {
                if (room.type is not (LimtoRoomType.Normal or LimtoRoomType.Elite))
                {
                    Assert.Empty(room.packs);
                    continue;
                }
                Assert.Equal(6, room.packs.Count);
                foreach (var pack in room.packs)
                {
                    // Every pack must be one of the sheet's mix rows: (personalityCards,
                    // personalityKeep, egoCards, egoKeep) — not a ceil() reconstruction.
                    Assert.Contains(
                        (pack.personalityCards, pack.personalityKeep, pack.egoCards, pack.egoKeep),
                        mixes);
                }
            }
        }
    }

    [SkippableFact]
    public void EveryPackRollsItsOwnGrade_AndOnlyAtAGradeItDefines()
    {
        // Captured `PACK_OFFER`s: only 3.7% of rooms have all six packs on one grade (55% have
        // two, 39% three), and a pack is offered only at a grade its own `gradeList` lists
        // (46 439 / 46 440). The per-pack marginal is the segment row of the dials.
        var bundle = TestData.RequireBundle();
        var bySection = new Dictionary<int, Dictionary<int, int>>();
        var packsBySection = new Dictionary<int, int>();
        var rooms = 0;
        var mixedRooms = 0;

        foreach (var map in Maps())
        {
            foreach (var room in map.rooms)
            {
                if (room.type is not (LimtoRoomType.Normal or LimtoRoomType.Elite)) continue;
                if (room.packs.Count == 0) continue;
                rooms++;
                if (room.packs.Select(p => p.grade).Distinct().Count() > 1) mixedRooms++;
                foreach (var pack in room.packs)
                {
                    var def = bundle.PackDefinition(pack.packId);
                    Assert.NotNull(def);
                    Assert.Contains(def!.gradeList, g => g.grade == pack.grade);
                    if (!bySection.TryGetValue(room.section, out var counts))
                        bySection[room.section] = counts = new Dictionary<int, int>();
                    counts[pack.grade] = counts.GetValueOrDefault(pack.grade) + 1;
                    packsBySection[room.section] = packsBySection.GetValueOrDefault(room.section) + 1;
                }
            }
        }

        // Rooms do mix grades: the corpus has 96% mixed, so anything below 80% means the room
        // is back to one grade for all six packs.
        Assert.True(mixedRooms > rooms * 0.8, $"only {mixedRooms}/{rooms} rooms mix pack grades");

        foreach (var (section, counts) in bySection)
        {
            var weights = bundle.Dials.Map.GradeWeightsNormalBySegment[
                Math.Clamp(section, 1, bundle.Dials.Map.GradeWeightsNormalBySegment.Count) - 1];
            var total = weights.Sum();
            var n = packsBySection[section];
            for (var grade = 1; grade <= 6; grade++)
            {
                var want = weights[grade - 1] / (double)total;
                var got = counts.GetValueOrDefault(grade) / (double)n;
                Assert.True(Math.Abs(got - want) < 0.08,
                    $"s{section} grade {grade}: {got:P1} vs dial {want:P1}");
            }
        }
    }

    [SkippableFact]
    public void EnemySetsComeFromTheCatalogPoolForTheirRoomTypeAndSection()
    {
        var bundle = TestData.RequireBundle();
        foreach (var map in Maps().Take(40))
        {
            foreach (var room in map.rooms)
            {
                if (room.enemySetId is null) continue;
                if (room.type == LimtoRoomType.FinalBoss)
                {
                    Assert.Equal(bundle.DefaultFinalBoss()?.enemySetId, room.enemySetId);
                    continue;
                }
                var pool = bundle.EnemySetsFor(room.type, room.section);
                if (pool.Count == 0) pool = bundle.EnemySetsFor(LimtoRoomType.Normal, room.section);
                Assert.Contains(room.enemySetId, pool);
            }
        }
    }
}
