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
    public string Root { get; private set; } = "";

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

        var baseDir = Path.Combine(staticDataRoot, TableRoot);
        if (!Directory.Exists(baseDir))
        {
            // Some checkouts point STATIC_DATA_DIR at the folder that already IS static-data.
            if (Directory.Exists(Path.Combine(staticDataRoot, "schema-craft")))
                baseDir = staticDataRoot;
            else
            {
                bundle._diagnostics.Add($"no '{TableRoot}' folder under '{staticDataRoot}'");
                return bundle;
            }
        }

        bundle.Main = bundle.LoadTable<SchemaCraftRow>(baseDir, "schema-craft")?.FirstOrDefault();
        if (bundle.Main is not null) bundle.ReadShapes(baseDir);

        bundle.Catalog = bundle.LoadTable<CatalogRow>(baseDir, "schema-craft-catalog")?.FirstOrDefault();
        bundle.Synergy = bundle.LoadTable<SynergyRow>(baseDir, "schema-craft-synergy") ?? new List<SynergyRow>();

        bundle.ReadMentalBounds(baseDir);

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

    private List<string> ResolveFiles(string baseDir, string table)
    {
        var folder = Path.Combine(baseDir, table);
        if (Directory.Exists(folder))
        {
            var staged = Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f).ToList();
            if (staged.Count > 0) return staged;
        }

        // Flat layout: <table>-<key>.json. Skip siblings that merely share the prefix.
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

    private static int? FindNumber(JsonNode? node, string lowerName)
    {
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
}
