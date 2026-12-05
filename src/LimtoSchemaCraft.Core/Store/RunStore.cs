using System.Text.Json;
using LimtoSchemaCraft.Game;

namespace LimtoSchemaCraft.Store;

/// <summary>Everything persisted between requests: the profile record plus (at most) one
/// run in progress. Single local player, so no per-account partitioning — that is the
/// host's model too (one fixed account).</summary>
public sealed class StoreSnapshot
{
    public int schemaVersion = 1;
    public RunRecord record = new();
    public RunState? run;
}

/// <summary>
/// JSON document store with atomic replace and an in-process gate.
///
/// A run is at most ~180 small requests, all serial from one client, so a single writer
/// lock is enough; the atomic replace means a crash mid-write can never leave a truncated
/// run that would wedge the client in a resync loop.
/// </summary>
public sealed class RunStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public RunStore(string directory)
    {
        Directory = directory;
        _path = System.IO.Path.Combine(directory, "state.json");
    }

    public string Directory { get; }
    public string Path => _path;

    public async Task<StoreSnapshot> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return LoadUnlocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(StoreSnapshot snapshot, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WriteUnlocked(snapshot);
        }
        finally
        {
            _gate.Release();
        }
    }

    private StoreSnapshot LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_path)) return new StoreSnapshot();
            var json = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(json)) return new StoreSnapshot();
            return JsonSerializer.Deserialize<StoreSnapshot>(json, Options) ?? new StoreSnapshot();
        }
        catch (Exception)
        {
            // A corrupt file must not brick the mode: start clean and let the next write
            // replace it. The record loss is reported in the plugin log by the caller.
            return new StoreSnapshot();
        }
    }

    private void WriteUnlocked(StoreSnapshot snapshot)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, Options));
        File.Move(tmp, _path, overwrite: true);
    }
}
