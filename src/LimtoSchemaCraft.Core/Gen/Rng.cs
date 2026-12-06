namespace LimtoSchemaCraft.Gen;

/// <summary>
/// Deterministic random stream. SplitMix64 seeding + xorshift64* stream: tiny, fast, and
/// reproducible from a single 64-bit state, which is what lets a whole run be replayed
/// from (seed, op sequence) — the property the map tests rely on.
///
/// The state is a plain ulong so it can be persisted between requests: consecutive ops in
/// one run continue the same stream instead of reseeding per request.
/// </summary>
public sealed class Rng
{
    private ulong _state;

    public Rng(ulong state)
    {
        // xorshift dies on 0.
        _state = state == 0 ? 0x9E3779B97F4A7C15UL : state;
    }

    public Rng(long seed) : this(SeedFrom(seed)) { }

    public ulong State => _state;

    /// <summary>SplitMix64 expansion of an int32 seed so nearby seeds do not produce
    /// correlated streams (the official server hands out small ints).</summary>
    public static ulong SeedFrom(long seed)
    {
        var z = (ulong)seed + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return (z ^ (z >> 31)) | 1UL;
    }

    public ulong NextULong()
    {
        var x = _state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        _state = x;
        return unchecked(x * 0x2545F4914F6CDD1DUL);
    }

    public uint NextUInt() => (uint)(NextULong() >> 32);

    /// <summary>Uniform in [0, maxExclusive). Rejection sampled so the distribution has no
    /// modulo bias — the dice/pack distribution tests are sensitive to that.</summary>
    public int NextInt(int maxExclusive)
    {
        if (maxExclusive <= 1) return 0;
        var bound = (uint)maxExclusive;
        var limit = uint.MaxValue - (uint.MaxValue % bound);
        while (true)
        {
            var r = NextUInt();
            if (r < limit) return (int)(r % bound);
        }
    }

    public int NextInt(int minInclusive, int maxExclusive) =>
        minInclusive + NextInt(Math.Max(1, maxExclusive - minInclusive));

    public double NextDouble() => (NextULong() >> 11) * (1.0 / 9007199254740992.0);

    public bool Chance(double p) => NextDouble() < p;

    public T Pick<T>(IReadOnlyList<T> items) =>
        items.Count == 0 ? throw new ArgumentException("empty pool", nameof(items)) : items[NextInt(items.Count)];

    public T? PickOrDefault<T>(IReadOnlyList<T> items) =>
        items.Count == 0 ? default : items[NextInt(items.Count)];

    /// <summary>Weighted pick; non-positive weights are skipped. Returns -1 when the pool
    /// has no positive weight (caller decides the fallback).</summary>
    public int WeightedIndex(IReadOnlyList<int> weights)
    {
        var total = 0;
        for (var i = 0; i < weights.Count; i++) if (weights[i] > 0) total += weights[i];
        if (total <= 0) return -1;
        var roll = NextInt(total);
        for (var i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            if (roll < weights[i]) return i;
            roll -= weights[i];
        }
        return weights.Count - 1;
    }

    /// <summary>
    /// Weighted pick with fractional weights (the pack's cost table is a normalised share, so
    /// rounding it to ints would move the printed percentages). Non-positive weights are
    /// skipped; -1 means "no positive weight".
    /// </summary>
    public int WeightedIndex(IReadOnlyList<double> weights)
    {
        var total = 0.0;
        for (var i = 0; i < weights.Count; i++) if (weights[i] > 0) total += weights[i];
        if (total <= 0) return -1;
        var roll = NextDouble() * total;
        for (var i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            if (roll < weights[i]) return i;
            roll -= weights[i];
        }
        for (var i = weights.Count - 1; i >= 0; i--) if (weights[i] > 0) return i;
        return -1;
    }

    public void Shuffle<T>(IList<T> items)    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>Draws <paramref name="count"/> distinct items (order random).</summary>
    public List<T> PickDistinct<T>(IReadOnlyList<T> items, int count)
    {
        var pool = new List<T>(items);
        if (count > pool.Count) count = pool.Count;
        var picked = new List<T>(count);
        for (var i = 0; i < count; i++)
        {
            var j = NextInt(pool.Count);
            picked.Add(pool[j]);
            pool.RemoveAt(j);
        }
        return picked;
    }
}
