using System.Text.Json;
using System.Text.Json.Nodes;

namespace LimtoSchemaCraft.Static;

/// <summary>
/// Loads the schema-craft tables out of the server's static-data directory.
///
/// Two layouts exist in the wild and both are supported:
///   hand-staged  &lt;root&gt;/StaticData/static-data/&lt;table&gt;/&lt;name&gt;.json
///   extracted    &lt;root&gt;/StaticData/static-data/&lt;table&gt;-&lt;key&gt;.json
///
/// Loading is tolerant by design: a missing table disables only the features that need it
/// and is recorded in <see cref="Diagnostics"/>, so a partially extracted cache still lets
/// the server start and still lets the player at least see the lobby.
/// </summary>
public sealed class StaticBundle
{
    private const string TableRoot = "static-data";

    /// Tables whose names share the `schema-craft` prefix; used to stop a flat-layout glob
    /// for `schema-craft` from swallowing `schema-craft-catalog.json` etc.
    private static readonly string[] SiblingTables =
    [
        "schema-craft-catalog", "schema-craft-synergy", "schema-craft-enemy-set",
        "schema-craft-dials", "schema-craft-part-focus", "schema-craft-personal-cycle",
        "schema-craft-stage-script",
    ];

    private readonly List<string> _diagnostics = new();

    public IReadOnlyList<string> Diagnostics => _diagnostics;

    public SchemaCraftRow? Main { get; private set; }
    public CatalogRow? Catalog { get; private set; }
    public List<SynergyRow> Synergy { get; private set; } = new();
    public DialsBundle Dials { get; private set; } = new();
    public string Root { get; private set; } = "";

    /// <summary>`ego` table: ego id → E.G.O tier (1 ZAYIN … 5 ALEPH). A pack draw picks the
    /// tier first (the printed E.G.O lines) and then an E.G.O of that tier from the pack's own
    /// pool, so the tier has to be readable per id. Empty when the table is missing, in which
    /// case the pack draw falls back to "any E.G.O in the pool".</summary>
    public Dictionary<int, int> EgoTier { get; } = new();

    /// <summary>The E.G.O tier names in ascending order; the index + 1 is the tier.</summary>
    public static readonly string[] EgoTierNames = { "ZAYIN", "TETH", "HE", "WAW", "ALEPH" };

    public static int EgoTierOfName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        for (var i = 0; i < EgoTierNames.Length; i++)
            if (string.Equals(EgoTierNames[i], name, StringComparison.OrdinalIgnoreCase)) return i + 1;
        return 0;
    }

    /// <summary>True when the tuning sheet was found. Without it the engine falls back to
    /// the sheet defaults in <see cref="Dials"/>, which are the shipped values.</summary>
    public bool DialsAvailable { get; private set; }

    /// <summary>Mental-point bounds; -45..45 in the shipped build. Read from dials when the
    /// table exposes them, otherwise the value the static data implies.</summary>
    public int MentalMin { get; private set; } = -45;
    public int MentalMax { get; private set; } = 45;

    public bool Available => Main is not null && Catalog is not null;

    public static StaticBundle Load(string? staticDataRoot)
    {
        var bundle = new StaticBundle { Root = staticDataRoot ?? "" };
        if (string.IsNullOrWhiteSpace(staticDataRoot) || !Directory.Exists(staticDataRoot))
        {
            bundle._diagnostics.Add($"static-data root not found: '{staticDataRoot}'");
            return bundle;
        }

        // `STATIC_DATA_DIR` has three shapes in the wild and all three must work:
        //   PortableLethe\static                       (the host: tables under StaticData/static-data)
        //   <checkout>\OpenLethe.Resources\StaticData  (tables under static-data)
        //   ...\static-data itself                     (tables right here)
        // Guessing wrong silently disables the whole mode, so probe for a schema-craft table.
        var baseDir = FindTableRoot(staticDataRoot);
        if (baseDir is null)
        {
            bundle._diagnostics.Add($"no '{TableRoot}' folder with schema-craft tables under "
                                    + $"'{staticDataRoot}'");
            return bundle;
        }

        bundle.Main = bundle.LoadTable<SchemaCraftRow>(baseDir, "schema-craft")?.FirstOrDefault();
        if (bundle.Main is not null) bundle.ReadShapes(baseDir);

        bundle.Catalog = bundle.LoadTable<CatalogRow>(baseDir, "schema-craft-catalog")?.FirstOrDefault();
        bundle.Synergy = bundle.LoadTable<SynergyRow>(baseDir, "schema-craft-synergy") ?? new List<SynergyRow>();

        bundle.ReadMentalBounds(baseDir);
        bundle.ReadDials(baseDir);
        bundle.ReadEgoTiers(baseDir);

        foreach (var (name, present) in new[]
                 {
                     ("schema-craft", bundle.Main is not null),
                     ("schema-craft-catalog", bundle.Catalog is not null),
                     ("schema-craft-synergy", bundle.Synergy.Count > 0),
                 })
        {
            if (!present) bundle._diagnostics.Add($"missing table: {name}");
        }

        return bundle;
    }

    private List<T>? LoadTable<T>(string baseDir, string table) where T : class
    {
        var files = ResolveFiles(baseDir, table);
        if (files.Count == 0)
        {
            _diagnostics.Add($"no files for table '{table}' under '{baseDir}'");
            return null;
        }

        var rows = new List<T>();
        foreach (var file in files)
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                var list = node?["list"] as JsonArray;
                if (list is null)
                {
                    _diagnostics.Add($"{Path.GetFileName(file)}: no top-level 'list'");
                    continue;
                }
                foreach (var item in list)
                {
                    if (item is null) continue;
                    var row = item.Deserialize<T>(TableJson.Options);
                    if (row is not null) rows.Add(row);
                }
            }
            catch (Exception e)
            {
                _diagnostics.Add($"{Path.GetFileName(file)}: {e.GetType().Name}: {e.Message}");
            }
        }

        if (rows.Count == 0) _diagnostics.Add($"table '{table}' yielded no rows");
        return rows;
    }

    /// <summary>Locates the folder that directly holds the table files.</summary>
    private static string? FindTableRoot(string root)
    {
        var candidates = new[]
        {
            Path.Combine(root, "StaticData", TableRoot),  // PortableLethe host layout
            Path.Combine(root, "StaticData"),
            Path.Combine(root, TableRoot),                // <StaticData>/static-data
            root,                                          // pointed straight at static-data
        };

        foreach (var candidate in candidates)
        {
            if (!Directory.Exists(candidate)) continue;
            if (HasSchemaCraftTables(candidate)) return candidate;
        }

        // No schema-craft table anywhere: still return the most plausible root so the caller
        // reports the individual missing tables instead of a misleading "no folder".
        foreach (var candidate in candidates)
            if (Directory.Exists(candidate)) return candidate;
        return null;
    }

    private static bool HasSchemaCraftTables(string dir)
    {
        if (File.Exists(Path.Combine(dir, "schema-craft.json"))) return true;
        if (Directory.Exists(Path.Combine(dir, "schema-craft"))) return true;
        return Directory.EnumerateFiles(dir, "schema-craft*.json").Any();
    }

    private List<string> ResolveFiles(string baseDir, string table)
    {
        var folder = Path.Combine(baseDir, table);
        if (Directory.Exists(folder))
        {
            var staged = Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f).ToList();
            if (staged.Count > 0) return staged;
        }

        // Flat layout with the plain name — this is what a real game install materialises:
        // `<root>/StaticData/static-data/schema-craft.json` and `.../schema-craft-catalog.json`,
        // sitting next to 2 200 other single-file tables. Without this branch nothing under the
        // `schema-craft` prefix resolves and the mode answers 59019 on a live install, even
        // though every grouped-copy checkout works.
        var exact = Path.Combine(baseDir, table + ".json");
        if (File.Exists(exact)) return new List<string> { exact };

        // Flat layout with a key suffix: <table>-<key>.json. Skip siblings sharing the prefix.
        var prefix = table + "-";
        return Directory.EnumerateFiles(baseDir, "*.json")
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.StartsWith(prefix, StringComparison.Ordinal)
                        && n.EndsWith(".json", StringComparison.Ordinal)
                        && !SiblingTables.Any(s => s.Length > table.Length
                            && n.StartsWith(s + "-", StringComparison.Ordinal)))
            .Select(n => Path.Combine(baseDir, n!))
            .OrderBy(f => f)
            .ToList();
    }

    /// <summary>`shapes` is `[[w,h],...]`, not an object array, so it is read by hand.</summary>
    private void ReadShapes(string baseDir)
    {
        if (Main is null) return;
        foreach (var file in ResolveFiles(baseDir, "schema-craft"))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (node?["list"] is not JsonArray list || list.Count == 0) continue;
                if (list[0]?["map"]?["sectionBands"]?["shapes"] is not JsonArray shapes) continue;
                var parsed = new List<ShapePair>();
                foreach (var shape in shapes)
                {
                    if (shape is JsonArray pair && pair.Count >= 2)
                        parsed.Add(new ShapePair(pair[0]!.GetValue<int>(), pair[1]!.GetValue<int>()));
                }
                if (parsed.Count > 0)
                {
                    Main.map.sectionBands.shapes = parsed;
                    return;
                }
            }
            catch (Exception e)
            {
                _diagnostics.Add($"{Path.GetFileName(file)}: shapes unreadable: {e.Message}");
            }
        }
        if (Main.map.sectionBands.shapes.Count == 0)
            _diagnostics.Add("sectionBands.shapes empty; falling back to the 14 shapes this build ships");
    }

    /// <summary>Mental bounds live in `schema-craft-dials.json`, whose nesting is not part of
    /// any contract we rely on — so they are found by name, tolerantly.</summary>
    private void ReadMentalBounds(string baseDir)
    {
        foreach (var file in ResolveFiles(baseDir, "schema-craft-dials"))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (FindNumber(node, "mentalmin") is { } min) MentalMin = min;
                if (FindNumber(node, "mentalmax") is { } max) MentalMax = max;
            }
            catch (Exception e)
            {
                _diagnostics.Add($"{Path.GetFileName(file)}: dials unreadable: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Reads the tuning sheet. Each dial group is deserialized by its own name so one
    /// re-shaped group (the game does rename these) cannot take the others down with it.
    /// </summary>
    private void ReadDials(string baseDir)
    {
        foreach (var file in ResolveFiles(baseDir, "schema-craft-dials"))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (node?["list"] is not JsonArray list || list.Count == 0) continue;
                var row = list[0];
                if (row is null) continue;

                var bundle = new DialsBundle();
                bundle.LimtoMapLogic = Group<MapLogicDials>(row, "LimtoMapLogic", file);
                bundle.LimtoScenarioDials = Group<ScenarioDials>(row, "LimtoScenarioDials", file);
                bundle.LimtoRewardDials = Group<RewardDials>(row, "LimtoRewardDials", file);
                bundle.LimtoPackDials = Group<PackDials>(row, "LimtoPackDials", file);
                bundle.LimtoMapDials = Group<MapDials>(row, "LimtoMapDials", file);
                bundle.LimtoEventDials = Group<EventDials>(row, "LimtoEventDials", file);
                bundle.LimtoChoicePenaltyDials = Group<ChoicePenaltyDials>(row, "LimtoChoicePenaltyDials", file);
                bundle.LimtoCatalog = Group<CatalogDials>(row, "LimtoCatalog", file);

                Dials = bundle;
                DialsAvailable = bundle.LimtoMapDials is not null || bundle.LimtoScenarioDials is not null;
                if (!DialsAvailable) _diagnostics.Add($"{Path.GetFileName(file)}: no recognised dial groups");
                return;
            }
            catch (Exception e)
            {
                _diagnostics.Add($"{Path.GetFileName(file)}: dials unreadable: {e.GetType().Name}: {e.Message}");
            }
        }
        _diagnostics.Add("no schema-craft-dials table: using the shipped dial defaults");
    }

    private T? Group<T>(JsonNode row, string name, string file) where T : class
    {
        try
        {
            return row[name] is JsonNode node ? node.Deserialize<T>(TableJson.Options) : null;
        }
        catch (Exception e)
        {
            _diagnostics.Add($"{Path.GetFileName(file)}: {name} unreadable: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reads `ego` (ego id → `egoType`) so a pack can draw an E.G.O *tier* and then an E.G.O
    /// of that tier. The table is grouped as `ego/ego-1.json … ego-12.json` in a staged
    /// checkout and flat as `ego-1.json …` on a real install; the sibling tables sharing the
    /// prefix (`ego-gift`, `ego-empty`, `ego-gift-mirrordungeon`) must not be read as egos.
    /// </summary>
    private void ReadEgoTiers(string baseDir)
    {
        var files = new List<string>();
        var folder = Path.Combine(baseDir, "ego");
        if (Directory.Exists(folder))
        {
            files.AddRange(Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f));
        }
        else
        {
            string[] siblings = { "ego-gift", "ego-empty" };
            files.AddRange(Directory.EnumerateFiles(baseDir, "ego-*.json")
                .Where(f =>
                {
                    var name = Path.GetFileName(f);
                    return !siblings.Any(s => name!.StartsWith(s, StringComparison.Ordinal));
                })
                .OrderBy(f => f));
        }

        foreach (var file in files)
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (node?["list"] is not JsonArray list) continue;
                foreach (var item in list)
                {
                    var row = item?.Deserialize<EgoRow>(TableJson.Options);
                    if (row is null || row.id == 0) continue;
                    var tier = EgoTierOfName(row.egoType);
                    if (tier > 0) EgoTier[row.id] = tier;
                }
            }
            catch (Exception e)
            {
                _diagnostics.Add($"{Path.GetFileName(file)}: ego table unreadable: {e.Message}");
            }
        }

        if (EgoTier.Count == 0)
            _diagnostics.Add("no ego table: E.G.O cards fall back to the pack pool without a tier");
    }

    private static int? FindNumber(JsonNode? node, string lowerName)    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    if (string.Equals(key, lowerName, StringComparison.OrdinalIgnoreCase)
                        && value is JsonValue v && v.TryGetValue<int>(out var i))
                        return i;
                    if (FindNumber(value, lowerName) is { } found) return found;
                }
                return null;
            case JsonArray arr:
                foreach (var item in arr)
                    if (FindNumber(item, lowerName) is { } found) return found;
                return null;
            default:
                return null;
        }
    }

    // ── convenience lookups ───────────────────────────────────────────────────

    public PackDefinitionRow? PackDefinition(int packId) =>
        Catalog?.packDefinitionList.FirstOrDefault(p => p.id == packId);

    public PersonalityRow? Personality(int personalityId) =>
        Catalog?.personalityList.FirstOrDefault(p => p.personalityId == personalityId);

    /// <summary>`LimtoCatalog` dials used to price a custom (modded) personality exactly the way
    /// the client prices it. Falls back to the shipped defaults when the dials table is absent.</summary>
    public CatalogDials CostDials => Dials.LimtoCatalog ?? new CatalogDials();

    /// <summary>Enemy-set ids for a room type in a section, per `catalog.enemySetList`.
    /// Entries may cover several sections; a section is matched by membership.</summary>
    public List<string> EnemySetsFor(string roomType, int section)
    {
        var row = Catalog?.enemySetList.FirstOrDefault(e =>
            string.Equals(e.roomType, roomType, StringComparison.OrdinalIgnoreCase)
            && e.sections.Contains(section));
        return row?.enemySetIds ?? new List<string>();
    }

    public SectionBossRewardRow? SectionBossReward(int section) =>
        Main?.sectionBossRewardList.FirstOrDefault(r => r.section == section);

    public FinalBossRow? DefaultFinalBoss() =>
        Main?.finalBossList.FirstOrDefault(b => b.isDefault) ?? Main?.finalBossList.FirstOrDefault();

    /// <summary>Personalities below a cost ceiling, used by the manual/auto starter.</summary>
    public List<PersonalityRow> PersonalitiesAtMostCost(int maxCost) =>
        (Catalog?.personalityList ?? new List<PersonalityRow>())
        .Where(p => p.cost <= maxCost)
        .OrderBy(p => p.personalityId)
        .ToList();

    /// <summary>
    /// The (personalityCards, personalityKeep, egoCards, egoKeep) quadruple for one pack.
    ///
    /// `LimtoPackDials` names these mixes directly: `MixNormal` = [[3,1,2,1],[5,2,0,0],
    /// [0,0,5,2]] with `MixWeightsNormalBySegment`/`MixWeightsEliteBySegment` (`MixElite` has
    /// a fourth row). Every `packDraw` shape in the corpus is one of these rows, so the
    /// earlier `ceil(cards/3)` reconstruction is gone.
    /// </summary>
    public (int personalityCards, int personalityKeep, int egoCards, int egoKeep) PackMix(
        Gen.Rng rng, int section, bool elite)
    {
        var pack = Dials.Pack;
        var mixes = elite && pack.MixElite.Count > 0 ? pack.MixElite : pack.MixNormal;
        var weightsTable = elite && pack.MixWeightsEliteBySegment.Count > 0
            ? pack.MixWeightsEliteBySegment
            : pack.MixWeightsNormalBySegment;

        if (mixes.Count == 0) return (3, 1, 2, 1);

        var row = Math.Clamp(section - 1, 0, Math.Max(0, weightsTable.Count - 1));
        var weights = row < weightsTable.Count
            ? weightsTable[row].Select(w => (int)Math.Round(w)).ToList()
            : Enumerable.Repeat(1, mixes.Count).ToList();
        if (weights.Count != mixes.Count) weights = Enumerable.Repeat(1, mixes.Count).ToList();

        var idx = rng.WeightedIndex(weights);
        if (idx < 0) idx = 0;
        var mix = mixes[Math.Clamp(idx, 0, mixes.Count - 1)];
        if (mix.Count < 4) return (3, 1, 2, 1);
        return (mix[0], mix[1], mix[2], mix[3]);
    }

    /// <summary>Shards needed to raise `sync` by one, from `FragmentCostBySync`
    /// (`[2,3,3]` — the cost for sync 1→2, 2→3, 3→4). Returns 0 when already capped.</summary>
    public int ShardCostForSync(int sync, List<int> costs)
    {
        if (costs.Count == 0) return 2;
        if (sync >= Math.Max(1, Dials.Scenario.MaxSync)) return 0;
        return costs[Math.Clamp(sync - 1, 0, costs.Count - 1)];
    }
}
