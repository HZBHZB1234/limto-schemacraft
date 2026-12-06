using System.Text.Json;
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Gen;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Tests;

/// <summary>
/// Distribution gate: our generator against the measured corpus.
///
/// `data/calibration.json` is produced by tools/limto_calibrate.py from the local capture
/// corpus (never shipped with the plugin, never read at runtime). The tolerances are the
/// documented ones from docs/GENERATOR-SPEC.md §6; tightening them is a deliberate change,
/// and a metric that cannot pass must be written up in docs/DRIFT.md rather than waved
/// through by widening the number here.
/// </summary>
public class CalibrationGateTests
{
    private const int Samples = 1200;

    private static JsonElement LoadCalibration()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "calibration.json");
        Skip.IfNot(File.Exists(path), "data/calibration.json missing (run tools/limto_calibrate.py)");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static List<RunMap> Generate(int count) => Generate(count, Array.Empty<string>());

    private static List<RunMap> Generate(int count, IReadOnlyCollection<string> clearedBossKeys)
    {
        var bundle = TestData.RequireBundle();
        var generator = new MapGenerator(bundle);
        var maps = new List<RunMap>(count);
        // Strided seeds: consecutive seeds still share the generator's retry path, and one block
        // of 600 consecutive ones drifted 5pp away from the corpus on the room-count marginal.
        for (var i = 0; i < count; i++)
            maps.Add(generator.Generate(new Rng(10_000 + i * 104_729L), clearedBossKeys));
        return maps;
    }

    /// <summary>Every final-boss key cleared: the state the corpus was captured in for most
    /// runs, which is what gates the account-gated boss-event room (docs/DRIFT.md D-16).</summary>
    private static List<RunMap> GenerateWithAllBossClears(int count)
    {
        var bundle = TestData.RequireBundle();
        var keys = (bundle.Main?.finalBossList ?? new List<LimtoSchemaCraft.Static.FinalBossRow>())
            .Select(b => b.key)
            .ToList();
        return Generate(count, keys);
    }

    private static double Pct(int count, int total) => total == 0 ? 0 : 100.0 * count / total;

    [SkippableFact]
    public void RoomsPerSectionMatchesTheCorpus()
    {
        var calibration = LoadCalibration();
        var maps = Generate(Samples);
        var failures = new List<string>();

        for (var section = 1; section <= 5; section++)
        {
            var buckets = calibration.GetProperty("rooms_per_section").GetProperty(section.ToString());
            var measuredTotal = buckets.EnumerateObject().Sum(p => p.Value.GetInt32());
            var generated = maps
                .GroupBy(m => m.rooms.Count(r => r.section == section))
                .ToDictionary(g => g.Key, g => g.Count());

            foreach (var bucket in buckets.EnumerateObject())
            {
                var rooms = int.Parse(bucket.Name);
                var want = Pct(bucket.Value.GetInt32(), measuredTotal);
                var got = Pct(generated.GetValueOrDefault(rooms), maps.Count);
                if (Math.Abs(want - got) > Calibration.RoomCountTolerancePp)
                    failures.Add($"s{section} {rooms} rooms: corpus {want:F1}% vs generated {got:F1}%");
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [SkippableFact]
    public void RoomTypeMixMatchesTheCorpus()
    {
        var calibration = LoadCalibration();
        var maps = Generate(Samples);
        var clearedMaps = GenerateWithAllBossClears(Samples);
        var fixedTypes = new HashSet<string>
        {
            LimtoRoomType.Rest, LimtoRoomType.SectionBoss, LimtoRoomType.FinalBoss, LimtoRoomType.Start,
        };
        var failures = new List<string>();

        for (var section = 1; section <= 5; section++)
        {
            var buckets = calibration.GetProperty("room_type").GetProperty(section.ToString());
            var corpusDraw = new Dictionary<string, int>();
            foreach (var bucket in buckets.EnumerateObject())
            {
                if (fixedTypes.Contains(bucket.Name)) continue;
                corpusDraw[bucket.Name] = bucket.Value.GetInt32();
            }
            var corpusTotal = corpusDraw.Values.Sum();

            // Section 3's corpus share includes the boss-event room, which only exists for
            // accounts that have cleared JUN, so that one cell is measured against a
            // generator run where every boss is cleared. Everything else is a fresh account.
            var source = section == 3 ? clearedMaps : maps;
            var generated = source
                .SelectMany(m => m.rooms)
                .Where(r => r.section == section && !fixedTypes.Contains(r.type))
                .GroupBy(r => r.type)
                .ToDictionary(g => g.Key, g => g.Count());
            var generatedTotal = generated.Values.Sum();
            if (generatedTotal == 0 || corpusTotal == 0) continue;

            foreach (var (type, count) in corpusDraw)
            {
                var want = Pct(count, corpusTotal);
                var got = Pct(generated.GetValueOrDefault(type), generatedTotal);
                if (Math.Abs(want - got) > Calibration.TypeMixTolerancePp)
                    failures.Add($"s{section} {type}: corpus {want:F1}% vs generated {got:F1}%");
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [SkippableFact]
    public void LinkDegreeDistributionMatchesTheCorpus()
    {
        var calibration = LoadCalibration();
        var maps = Generate(Samples);

        var corpus = calibration.GetProperty("link_degree").GetProperty("fractions");
        var degree = new Dictionary<int, int>();
        foreach (var map in maps)
        {
            foreach (var room in map.rooms)
            {
                var neighbours = map.Neighbours(room.id).Count();
                degree[neighbours] = degree.GetValueOrDefault(neighbours) + 1;
            }
        }
        var total = degree.Values.Sum();

        var failures = new List<string>();
        foreach (var bucket in corpus.EnumerateObject())
        {
            var want = bucket.Value.GetDouble() * 100.0;
            var got = Pct(degree.GetValueOrDefault(int.Parse(bucket.Name)), total);
            if (Math.Abs(want - got) > Calibration.LinkDegreeTolerancePp)
                failures.Add($"degree {bucket.Name}: corpus {want:F1}% vs generated {got:F1}%");
        }
        // Anything above degree 4 never appears on the wire.
        var offender = maps.SelectMany(m => m.rooms.Select(r => (m, r)))
            .FirstOrDefault(pair => pair.m.Neighbours(pair.r.id).Count() > 4);
        Assert.True(offender.r is null,
            offender.r is null ? "" :
            $"degree {offender.m.Neighbours(offender.r.id).Count()} on room {offender.r.id} "
            + $"({offender.r.type}, section {offender.r.section}, {offender.r.x},{offender.r.y}) "
            + $"neighbours {string.Join(",", offender.m.Neighbours(offender.r.id))}");
        var summary = string.Join(", ", degree.OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key}:{Pct(kv.Value, total):F1}%"));
        Assert.True(failures.Count == 0, $"generated [{summary}] — " + string.Join("; ", failures));
    }

    [SkippableFact]
    public void DeadEndsPerConceptMatchTheCorpus()
    {
        var maps = Generate(Samples);
        var rooms = new Dictionary<string, int>();
        var leaves = new Dictionary<string, int>();
        var total = 0;
        var totalLeaves = 0;

        foreach (var map in maps)
        {
            var boss = map.sectionBossRoomIds.ToHashSet();
            var areas = map.sectionAreas
                .Select((a, i) => (Section: i + 1, a.concept))
                .ToDictionary(p => p.Section, p => p.concept);
            foreach (var room in map.rooms)
            {
                var concept = areas.GetValueOrDefault(room.section) ?? "None";
                var degree = map.Neighbours(room.id).Count();
                rooms[concept] = rooms.GetValueOrDefault(concept) + 1;
                total++;
                if (degree == 1 && !boss.Contains(room.id))
                {
                    leaves[concept] = leaves.GetValueOrDefault(concept) + 1;
                    totalLeaves++;
                }
            }
        }

        // Measured per concept, boss excluded: STUBS 29.1%, TREE 25.1%, MAZE 15.8%,
        // BRANCH 14.7%, no concept 13.5%, CHAIN 2.1%, LOOP 1.9%, SNAKE 0.9%.
        var expected = new Dictionary<string, double>
        {
            ["STUBS"] = 29.1, ["TREE"] = 25.1, ["MAZE"] = 15.8, ["BRANCH"] = 14.7,
            ["None"] = 13.5, ["CHAIN"] = 2.1, ["LOOP"] = 1.9, ["SNAKE"] = 0.9,
        };

        var failures = new List<string>();
        foreach (var (concept, share) in expected)
        {
            if (!rooms.TryGetValue(concept, out var seen) || seen < 200) continue;
            var got = Pct(leaves.GetValueOrDefault(concept), seen);
            if (Math.Abs(got - share) > 8.0)
                failures.Add($"{concept}: corpus {share:F1}% vs generated {got:F1}%");
        }
        Assert.True(failures.Count == 0, string.Join("; ", failures));

        var overall = Pct(totalLeaves, total);
        Assert.InRange(overall, 12.0, 21.0);
    }

    [SkippableFact]
    public void DiceDistributionMatchesTheCorpus()
    {
        var bundle = TestData.RequireBundle();
        var calibration = LoadCalibration();
        var corpus = calibration.GetProperty("dice").GetProperty("fractions");

        var rng = new Rng(424242L);
        const int draws = 200_000;
        var counts = new Dictionary<int, int>();
        for (var i = 0; i < draws; i++)
        {
            var value = DiceLaw.Draw(rng, bundle.Main?.dice.faces);
            counts[value] = counts.GetValueOrDefault(value) + 1;
        }

        var failures = new List<string>();
        foreach (var bucket in corpus.EnumerateObject())
        {
            var want = bucket.Value.GetDouble() * 100.0;
            var got = Pct(counts.GetValueOrDefault(int.Parse(bucket.Name)), draws);
            // 1.5pp: sampling noise at the corpus' n=9 472 is ~0.45pp, so anything wider than
            // this would hide a real change in the law.
            if (Math.Abs(want - got) > 1.5)
                failures.Add($"face {bucket.Name}: corpus {want:F2}% vs generated {got:F2}%");
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [SkippableFact]
    public void PackSelectCountMatchesTheCorpus()
    {
        var calibration = LoadCalibration();
        var maps = Generate(Samples);

        // `selectCount` = personalityKeep + egoKeep for the pack the player opens, so measure
        // it over the packs the generator actually put in rooms.
        var corpus = calibration.GetProperty("pack_select_count");
        var corpusTotal = corpus.EnumerateObject().Sum(p => p.Value.GetInt32());

        var counts = new Dictionary<int, int>();
        foreach (var pack in maps.SelectMany(m => m.rooms).SelectMany(r => r.packs))
        {
            var selectCount = pack.personalityKeep + pack.egoKeep;
            counts[selectCount] = counts.GetValueOrDefault(selectCount) + 1;
        }
        var total = counts.Values.Sum();
        Assert.True(total > 0, "no packs generated");

        var failures = new List<string>();
        foreach (var bucket in corpus.EnumerateObject())
        {
            var want = Pct(bucket.Value.GetInt32(), corpusTotal);
            var got = Pct(counts.GetValueOrDefault(int.Parse(bucket.Name)), total);
            if (Math.Abs(want - got) > Calibration.TypeMixTolerancePp)
                failures.Add($"selectCount {bucket.Name}: corpus {want:F1}% vs generated {got:F1}%");
        }
        // The wire never shows any other selectCount value.
        Assert.True(counts.Keys.All(k => k is 2 or 3),
            "generated a PACK selectCount outside {2,3}: " + string.Join(",", counts.Keys));

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [SkippableFact]
    public void EveryMetricUsedForGatingHasEnoughSamples()
    {
        var calibration = LoadCalibration();
        foreach (var metric in calibration.GetProperty("confidence").EnumerateObject())
        {
            var samples = metric.Value.GetProperty("samples").GetInt32();
            var floor = metric.Value.GetProperty("floor").GetInt32();
            var gating = metric.Value.GetProperty("gating").GetBoolean();
            Assert.True(gating == (samples >= floor),
                $"{metric.Name}: gating flag does not match samples {samples} vs floor {floor}");
        }
    }
}
