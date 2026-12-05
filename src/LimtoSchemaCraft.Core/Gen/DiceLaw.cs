namespace LimtoSchemaCraft.Gen;

/// <summary>
/// The movement die, and the answer to the one distribution question that looked like a
/// defect for a while.
///
/// The sheet says <c>"type": "UNIFORM_FACES", "faces": [1,1,2,2,2,3,3,3]</c>: two 1s, three
/// 2s and three 3s out of eight, i.e. **25 / 37.5 / 37.5 %**. The 9 488 rolls in the capture
/// corpus are **25.21 / 37.82 / 36.97 %** — a chi-square of 1.12 on 2 dof (p≈0.57). The
/// table and the wire agree exactly.
///
/// An earlier note in docs/DRIFT.md claimed the sheet implied 37.5/37.5/25 and that the
/// server disagreed; that came from misreading the array as three 1s. There is no drift: a
/// uniform index into <c>faces</c> is the official law, and it is what this helper does.
///
/// The roll is IID as well — consecutive pairs and triples in the corpus match the product
/// of the marginals, and the marginal is flat across section, visited count, roll index,
/// reserve rolls, reroll chance, hardship and packet order.
/// </summary>
public static class DiceLaw
{
    /// <summary>Per-value weights straight from the sheet: weights[i] belongs to value
    /// `minValue + i`. Falls back to a fair 3-sided die when the sheet has no faces.</summary>
    public static (int minValue, int[] weights) FromFaces(IReadOnlyList<int>? faces)
    {
        if (faces is null || faces.Count == 0) return (1, new[] { 1, 1, 1 });

        var counts = new SortedDictionary<int, int>();
        foreach (var face in faces)
        {
            counts.TryGetValue(face, out var n);
            counts[face] = n + 1;
        }

        var min = counts.Keys.First();
        var max = counts.Keys.Last();

        // A gap in the value range means the sheet is not a simple pip list; interpolate the
        // missing values as impossible rather than silently shifting the axis.
        if (max - min + 1 != counts.Count)
            return (min, Enumerable.Range(0, max - min + 1)
                .Select(v => counts.TryGetValue(min + v, out var n) ? n : 0)
                .ToArray());

        return (min, counts.Values.ToArray());
    }

    /// <summary>Draws one value from the sheet's faces.</summary>
    public static int Draw(Rng rng, IReadOnlyList<int>? faces)
    {
        var (min, weights) = FromFaces(faces);
        var idx = rng.WeightedIndex(weights);
        return min + (idx < 0 ? 0 : idx);
    }
}
