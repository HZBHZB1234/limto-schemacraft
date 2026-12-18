using System.Globalization;
using System.Text.Json;

namespace LimtoSchemaCraft.Static;

/// <summary>One custom (modded) identity as far as SchemaCraft needs it.</summary>
public sealed class CustomPersonalityRow
{
    public int personalityId;
    public int characterId;
    public int cost;
    public int rank;
    public int season;
    public int updatedDate;
    public string mod = "";
    public List<string> keywords = new();
    public List<string> associations = new();
}

/// <summary>
/// The custom identities Lethe mods inject into the client's static data
/// (<c>&lt;Mod&gt;/custom_limbus_data/personality/*.json</c>, <c>{"list":[{id, characterId, ...}]}</c>).
///
/// The client's SchemaCraft catalogue is built from the LIVE personality table, so these
/// identities appear in its start screen and can be sent in <c>StartLimtoChess</c>. The
/// server's static tables only hold official rows, so without this index every custom id
/// is rejected as "unknown personality".
///
/// Discovery mirrors Lethe's mod manager closely enough that the server sees the same set
/// the client does:
///   * a mod is disabled when its <c>config.json</c> <c>modName</c> starts with DISABLED_ /
///     FULLDISABLED_, or when a declared dependency is missing/disabled;
///   * files listed in <c>excludedFilesList</c> are ignored;
///   * the personality files live under <c>custom_limbus_data/personality</c>, recursively.
///
/// Parsing is tolerant: a broken file or entry is skipped, never fatal. Ids already in the
/// official catalogue are skipped (official rows win), and the first mod in ordinal order
/// wins for an id two mods both declare.
/// </summary>
public sealed class CustomPersonalityIndex
{
    private const string PersonalityFolder = "custom_limbus_data/personality";

    public static readonly CustomPersonalityIndex Empty = new(Array.Empty<CustomPersonalityRow>());

    private readonly Dictionary<int, CustomPersonalityRow> _byId;

    private CustomPersonalityIndex(IEnumerable<CustomPersonalityRow> rows)
    {
        var list = rows.OrderBy(r => r.personalityId).ToList();
        _byId = new Dictionary<int, CustomPersonalityRow>(list.Count);
        foreach (var row in list) _byId[row.personalityId] = row;
        All = list;
    }

    public IReadOnlyList<CustomPersonalityRow> All { get; }

    public int Count => All.Count;

    public bool IsEmpty => All.Count == 0;

    public CustomPersonalityRow? Find(int personalityId) =>
        _byId.TryGetValue(personalityId, out var row) ? row : null;

    /// <summary>Builds an index from already-parsed rows (tests / callers with their own source).</summary>
    public static CustomPersonalityIndex FromRows(IEnumerable<CustomPersonalityRow> rows) => new(rows);

    /// <summary>
    /// Scans a Lethe mods root (<c>BepInEx/plugins/Lethe/mods</c>) and returns the custom
    /// identities it declares. Returns <see cref="Empty"/> when the directory is absent or
    /// unreadable. <paramref name="officialIds"/> lets ids that collide with the official
    /// catalogue be skipped with a warning instead of silently shadowing official pricing.
    /// </summary>
    public static CustomPersonalityIndex Load(string? modsRoot, CatalogDials? dials = null,
        IReadOnlySet<int>? officialIds = null, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(modsRoot)) return Empty;

        string fullRoot;
        try
        {
            fullRoot = Path.GetFullPath(modsRoot);
        }
        catch (Exception e)
        {
            warn?.Invoke($"custom personalities: invalid mods root '{modsRoot}': {e.Message}");
            return Empty;
        }

        if (!Directory.Exists(fullRoot)) return Empty;

        try
        {
            return Scan(fullRoot, dials ?? new CatalogDials(), officialIds, warn);
        }
        catch (Exception e)
        {
            warn?.Invoke($"custom personalities: scan of '{fullRoot}' failed: {e.GetType().Name}: {e.Message}");
            return Empty;
        }
    }

    private static CustomPersonalityIndex Scan(string root, CatalogDials dials,
        IReadOnlySet<int>? officialIds, Action<string>? warn)
    {
        var modDirs = Directory.EnumerateDirectories(root)
            .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var mods = new List<ModEntry>(modDirs.Count);
        var byName = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in modDirs)
        {
            var mod = ReadConfig(dir);
            mods.Add(mod);
            if (!string.IsNullOrEmpty(mod.Name)) byName[mod.Name] = mod;
        }

        // Lethe disables a mod (isDisabled = 2) when a declared dependency is missing or
        // itself disabled. Resolve to a fixed point because one disabled mod can cascade.
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var mod in mods)
            {
                if (mod.Disabled) continue;
                if (!mod.Dependencies.Any(dep => !byName.TryGetValue(dep, out var target) || target.Disabled))
                    continue;
                mod.Disabled = true;
                changed = true;
            }
        }

        var rows = new List<CustomPersonalityRow>();
        var seen = new Dictionary<int, string>();
        var skipped = 0;
        var files = 0;

        foreach (var mod in mods)
        {
            if (mod.Disabled) continue;
            foreach (var file in PersonalityFiles(mod.Dir, mod.ExcludedFiles))
            {
                files++;
                foreach (var (item, id, characterId) in Definitions(file, dials, mod.Name, warn, ref skipped))
                {
                    if (officialIds is not null && officialIds.Contains(id))
                    {
                        warn?.Invoke($"custom personalities: {mod.Name} declares id {id} which collides "
                                     + "with an official personality; official row kept");
                        continue;
                    }
                    if (seen.TryGetValue(id, out var owner))
                    {
                        warn?.Invoke($"custom personalities: id {id} declared by both '{owner}' and "
                                     + $"'{mod.Name}'; keeping '{owner}'");
                        continue;
                    }
                    seen[id] = mod.Name;
                    rows.Add(item);
                }
            }
        }

        if (warn is not null && (files > 0 || skipped > 0))
            warn($"custom personalities: {rows.Count} from {files} file(s) under '{root}'"
                 + (skipped > 0 ? $" ({skipped} invalid item(s) skipped)" : ""));

        return new CustomPersonalityIndex(rows);
    }

    private static ModEntry ReadConfig(string dir)
    {
        var entry = new ModEntry { Dir = dir };
        var configPath = Path.Combine(dir, "config.json");
        string? rawModName = null;
        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(configPath));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("modName", out var name) && name.ValueKind == JsonValueKind.String)
                        rawModName = name.GetString();
                    if (root.TryGetProperty("dependenciesList", out var deps) && deps.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var dep in deps.EnumerateArray())
                            if (dep.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dep.GetString()))
                                entry.Dependencies.Add(dep.GetString()!);
                    }
                    if (root.TryGetProperty("excludedFilesList", out var excluded)
                        && excluded.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var file in excluded.EnumerateArray())
                            if (file.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(file.GetString()))
                                entry.ExcludedFiles.Add(file.GetString()!);
                    }
                }
            }
            catch (Exception)
            {
                // A broken config.json is treated as an unnamed mod: Lethe falls back to the
                // directory name the same way.
            }
        }

        var trueName = string.IsNullOrWhiteSpace(rawModName) ? Path.GetFileName(dir) : rawModName!;
        if (trueName.StartsWith("DISABLED_", StringComparison.Ordinal))
        {
            entry.Disabled = true;
            trueName = trueName.Substring("DISABLED_".Length);
        }
        else if (trueName.StartsWith("FULLDISABLED_", StringComparison.Ordinal))
        {
            entry.Disabled = true;
            trueName = trueName.Substring("FULLDISABLED_".Length);
        }

        // Lethe keys modDict by the name with spaces replaced; dependencies match that key.
        entry.Name = trueName.Replace(' ', '_');
        return entry;
    }

    private static IEnumerable<string> PersonalityFiles(string modDir, HashSet<string> excluded)
    {
        var directory = Path.Combine(modDir, PersonalityFolder.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(directory)) yield break;

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }

        foreach (var file in files)
        {
            if (excluded.Count > 0 && excluded.Contains(Path.GetFileName(file))) continue;
            yield return file;
        }
    }

    private static List<(CustomPersonalityRow row, int id, int characterId)> Definitions(
        string file, CatalogDials dials, string modName, Action<string>? warn, ref int skipped)
    {
        var collected = new List<(CustomPersonalityRow, int, int)>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("list", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                skipped++;
                return collected;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
                if (!TryInt(item, "id", out var id) || id <= 0) { skipped++; continue; }
                if (!TryInt(item, "characterId", out var characterId)
                    || characterId < 1 || characterId > 12)
                {
                    skipped++;
                    continue;
                }
                if (TryBool(item, "hidden", out var hidden) && hidden) { skipped++; continue; }

                var rank = TryInt(item, "rank", out var r) ? Math.Clamp(r, 1, 3) : 1;
                var season = TryInt(item, "season", out var s) ? s : 0;
                var updatedDate = TryInt(item, "updatedDate", out var u) ? u : 0;

                var row = new CustomPersonalityRow
                {
                    personalityId = id,
                    characterId = characterId,
                    rank = rank,
                    season = season,
                    updatedDate = updatedDate,
                    mod = modName,
                    cost = PersonalityCost.For(id, characterId, rank, season, updatedDate, dials),
                    keywords = StringList(item, "skillKeywordList"),
                    associations = StringList(item, "associationList"),
                };
                collected.Add((row, id, characterId));
            }
        }
        catch (Exception e)
        {
            warn?.Invoke($"custom personalities: can't read '{file}': {e.GetType().Name}: {e.Message}");
        }

        return collected;
    }

    private static bool TryInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop)) return false;
        return prop.ValueKind switch
        {
            JsonValueKind.Number => prop.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(prop.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    private static bool TryBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop)) return false;
        switch (prop.ValueKind)
        {
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                return true;
            case JsonValueKind.Number:
                if (!prop.TryGetInt32(out var n)) return false;
                value = n != 0;
                return true;
            case JsonValueKind.String:
                if (!bool.TryParse(prop.GetString(), out var b)) return false;
                value = b;
                return true;
            default:
                return false;
        }
    }

    private static List<string> StringList(JsonElement obj, string name)
    {
        var result = new List<string>();
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop)
            || prop.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in prop.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                result.Add(item.GetString()!);
        return result;
    }

    private sealed class ModEntry
    {
        public string Dir = "";
        public string Name = "";
        public bool Disabled;
        public readonly List<string> Dependencies = new();
        public readonly HashSet<string> ExcludedFiles = new(StringComparer.Ordinal);
    }
}
