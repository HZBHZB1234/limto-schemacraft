namespace LimtoSchemaCraft.Gen;

/// <summary>
/// Empirical baselines measured from 785 captured maps (builds 1.120.0 / 1.120.1).
/// These are *defaults*: the engine reads its parameters from the static tables first and
/// only falls back here. Anything not measurable from the corpus is marked as such.
///
/// Nothing here is a claim about the official server's code — it cannot be recovered (see
/// docs/GENERATOR-SPEC.md). These are the distributions our generator must reproduce for
/// the output to be statistically indistinguishable from a captured one.
/// </summary>
public static class Calibration
{
    /// <summary>Room count inside one band, weighted by concept (7..10 rooms).</summary>
    public static readonly Dictionary<string, int[]> RoomCountWeights = new(StringComparer.OrdinalIgnoreCase)
    {
        //                    7     8     9    10
        ["LOOP"] = new[] { 167, 172, 175, 30 },
        ["BRANCH"] = new[] { 177, 229, 207, 56 },
        ["MAZE"] = new[] { 153, 191, 159, 40 },
        ["TREE"] = new[] { 0, 99, 130, 41 },
        ["STUBS"] = new[] { 74, 71, 51, 18 },
        ["CHAIN"] = new[] { 0, 34, 57, 9 },
        ["SNAKE"] = new[] { 24, 19, 11, 4 },
    };

    /// <summary>Concept pick weights (per mille-ish). Measured 20.4/17.3/16.5/8.6/6.8/3.2/1.9%.</summary>
    public static readonly (string Concept, int Weight)[] ConceptWeights =
    {
        ("BRANCH", 204), ("MAZE", 173), ("LOOP", 165),
        ("TREE", 86), ("STUBS", 68), ("CHAIN", 32), ("SNAKE", 19),
    };

    /// <summary>Extra (cycle / branch) edges per concept on top of the spanning walk.</summary>
    public static readonly Dictionary<string, int> ExtraEdges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LOOP"] = 2, ["MAZE"] = 3, ["BRANCH"] = 2, ["TREE"] = 1,
        ["STUBS"] = 1, ["CHAIN"] = 0, ["SNAKE"] = 0,
    };

    /// <summary>
    /// Room-type weights per section over the NON-fixed rooms. REST and the section boss are
    /// placed explicitly (exactly one each, verified 281/281 per section), so only the
    /// remaining mix is drawn here. `TEMPTATION` starts at section 3 (never observed in 1-2).
    /// </summary>
    public static readonly Dictionary<int, (string Type, int Weight)[]> TypeMixBySection = new()
    {
        [1] = new[] { ("NORMAL", 850), ("EVENT", 75), ("ELITE", 75) },
        [2] = new[] { ("NORMAL", 690), ("ELITE", 205), ("EVENT", 105) },
        [3] = new[] { ("NORMAL", 570), ("ELITE", 205), ("EVENT", 140), ("TEMPTATION", 85) },
        [4] = new[] { ("NORMAL", 580), ("ELITE", 210), ("EVENT", 125), ("TEMPTATION", 85) },
        [5] = new[] { ("NORMAL", 575), ("ELITE", 210), ("EVENT", 130), ("TEMPTATION", 85) },
    };

    /// <summary>
    /// `packGrade` by section. Measured to rise monotonically with the section; the exact
    /// per-room-type split was not modelled (package curve is calibrated, not exact).
    /// </summary>
    public static readonly Dictionary<int, (int Grade, int Weight)[]> PackGradeBySection = new()
    {
        [1] = new[] { (1, 670), (2, 300), (3, 30) },
        [2] = new[] { (1, 400), (2, 430), (3, 150), (4, 20) },
        [3] = new[] { (1, 100), (2, 520), (3, 320), (4, 60) },
        [4] = new[] { (2, 470), (3, 450), (4, 60), (5, 20) },
        [5] = new[] { (3, 640), (4, 280), (5, 60), (6, 20) },
    };

    /// <summary>Canvas packed to the static table's maxMapHeight; measured 10 or 11.</summary>
    public const int MinPackedHeight = 10;

    /// <summary>Map generation attempts, mirroring `map.mapAttempts` / `maxFailures`.</summary>
    public const int MapAttempts = 12;
    public const int MaxFailures = 60;

    /// <summary>Packs offered per pack room: always 6 on the wire; 3 of them are shown.</summary>
    public const int RoomPackCount = 6;
    public const int OfferCount = 3;
}
