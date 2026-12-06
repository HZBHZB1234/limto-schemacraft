namespace LimtoSchemaCraft.Gen;

/// <summary>
/// Empirical baselines measured by <c>tools/limto_calibrate.py</c> over the local capture
/// corpus (416 runs / 791 maps, builds 1.120.0 + 1.120.1) and committed to
/// <c>data/calibration.json</c>. These are *defaults* used where the static tables publish
/// no parameter; parameters that DO exist in the tables are read from there instead.
///
/// Nothing here is a claim about the official server's code, which cannot be recovered (see
/// docs/GENERATOR-SPEC.md). These are the distributions our generator must reproduce for its
/// output to be statistically indistinguishable from a captured one.
///
/// Numbers are per-mille of the measured sample; the exact counts live in
/// data/calibration.json and the gate in tests/CalibrationGateTests.cs asserts against it.
/// </summary>
public static class Calibration
{
    /// <summary>
    /// Rooms per section, weighted. Measured (fractions):
    /// s1 8:35.1% 9:30.6% 10:34.3% | s2 7:33.9% 8:28.8% 9:37.3%
    /// s3 7:22.0% 8:36.5% 9:32.4% 10:9.1% | s4 7:30.0% 8:33.1% 9:36.7% | s5 7:34.9% 8:35.3% 9:29.6%
    /// </summary>
    public static readonly Dictionary<int, (int Rooms, int Weight)[]> RoomCountBySection = new()
    {
        [1] = new[] { (8, 351), (9, 306), (10, 343) },
        [2] = new[] { (7, 339), (8, 288), (9, 373) },
        [3] = new[] { (7, 220), (8, 365), (9, 324), (10, 91) },
        [4] = new[] { (7, 300), (8, 331), (9, 367) },
        [5] = new[] { (7, 349), (8, 353), (9, 296) },
    };

    /// <summary>Concepts that never appear with fewer rooms on the wire (measured minimum).</summary>
    /// <summary>
    /// The room counts each section actually shows (corpus support), including the dead-end
    /// rooms: s1 8-10, s2/s4/s5 7-9, s3 7-10. A layout outside its section's support is discarded
    /// rather than emitted, so a band that cannot host its planned stubs does not undershoot.
    /// </summary>
    public static readonly Dictionary<int, int[]> RoomCountSupport = new()
    {
        [1] = new[] { 8, 9, 10 },
        [2] = new[] { 7, 8, 9 },
        [3] = new[] { 7, 8, 9, 10 },
        [4] = new[] { 7, 8, 9 },
        [5] = new[] { 7, 8, 9 },
    };

    public static readonly Dictionary<string, int> MinRoomsByConcept = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TREE"] = 8,
        ["CHAIN"] = 8,
    };

    /// <summary>Concept pick weights (measured: BRANCH 20.4 / MAZE 17.3 / LOOP 16.5 /
    /// TREE 8.6 / STUBS 6.8 / CHAIN 3.2 / SNAKE 1.9 %).</summary>
    public static readonly (string Concept, int Weight)[] ConceptWeights =
    {
        ("BRANCH", 204), ("MAZE", 173), ("LOOP", 165),
        ("TREE", 86), ("STUBS", 68), ("CHAIN", 32), ("SNAKE", 19),
    };

    /// <summary>Extra (cycle / branch) edges per concept on top of the spanning walk.</summary>
    /// <summary>
    /// Extra (cycle / branch) edges per concept on top of the spanning walk. Tuned against
    /// the measured degree distribution (1:16.2% 2:65.5% 3:17.9% 4:0.4%): the first cut was
    /// too bushy at 5.9% leaves / 27.5% degree-3.
    /// </summary>
    public static readonly Dictionary<string, int> ExtraEdges = new(StringComparer.OrdinalIgnoreCase)
    {
        // Measured per concept: LOOP 23.9% degree-3 with 4.5% leaves, CHAIN 35.0% with 4.8%,
        // MAZE 12.8% with 18.0%, TREE 22.9% with 27.5%, STUBS 26.0% with 31.6%, SNAKE none.
        // Leaves now come from stubs, so the extra edges only supply the cycle/branch points
        // that LOOP and CHAIN show: LOOP 1, CHAIN 1 (a second edge half the time), rest 0.
        ["LOOP"] = 1, ["CHAIN"] = 1, ["SNAKE"] = 0,
        ["MAZE"] = 0, ["BRANCH"] = 0, ["TREE"] = 0, ["STUBS"] = 0,
    };

    /// <summary>
    /// Type weights per section over the NON-fixed rooms. REST and the section boss are
    /// placed explicitly (exactly one each, verified on every captured map), START appears
    /// only in section 1, so only the remaining draw is modelled here. Measured:
    /// s1 NORMAL .921 EVENT .079 | s2 NORMAL .693 ELITE .204 EVENT .103
    /// s3 NORMAL .528 EVENT .206 ELITE .190 TEMPT .075 | s4 NORMAL .582 ELITE .206 EVENT .135 TEMPT .077
    /// s5 NORMAL .570 ELITE .210 EVENT .138 TEMPT .082
    /// </summary>
    public static readonly Dictionary<int, (string Type, int Weight)[]> TypeMixBySection = new()
    {
        [1] = new[] { ("NORMAL", 921), ("EVENT", 79) },
        [2] = new[] { ("NORMAL", 693), ("ELITE", 204), ("EVENT", 103) },
        [3] = new[] { ("NORMAL", 528), ("EVENT", 206), ("ELITE", 190), ("TEMPTATION", 75) },
        [4] = new[] { ("NORMAL", 582), ("ELITE", 206), ("EVENT", 135), ("TEMPTATION", 77) },
        [5] = new[] { ("NORMAL", 570), ("ELITE", 210), ("EVENT", 138), ("TEMPTATION", 82) },
    };

    /// <summary>
    /// EVENT rooms per section, from 289 captured maps.
    ///
    /// The dial sheet's own event rules (`event12` chance 0.3/0.4, `event34` 0.65/0.7,
    /// `event5` 0.8, with `total: [1,2]`) do NOT reproduce this: s1 measures 0.49 events per
    /// section against a rule that predicts 0.30. Something outside `SectionRules` also turns
    /// rooms into events, so the measured count is the authority here (docs/DRIFT.md D-5).
    ///
    /// Section 3's corpus figure is 0.125/0.505/0.370 for 0/1/2 events, but it includes the
    /// account-gated boss-event room; the value below is the non-boss part, which is what a
    /// fresh account can get.
    /// </summary>
    public static readonly Dictionary<int, (int Count, int Weight)[]> EventCountBySection = new()
    {
        [1] = new[] { (0, 509), (1, 491) },
        [2] = new[] { (0, 370), (1, 630) },
        // Section 3: 1.25 events total per captured map, of which one is the account-gated
        // boss-event room, so the regular part is only 0.25.
        [3] = new[] { (0, 750), (1, 250) },
        [4] = new[] { (0, 232), (1, 768) },
        [5] = new[] { (0, 180), (1, 820) },
    };

    /// <summary>Pack grade per section. Measured shares:
    /// s1 g1 .661 g2 .305 g3 .033 | s2 g1 .460 g2 .389 g3 .142 g4 .008
    /// s3 g1 .154 g2 .487 g3 .339 g4 .014 | s4 g2 .461 g3 .497 g4 .029 | s5 g3 .840 g4 .133 g5 .016 g6 .011</summary>
    public static readonly Dictionary<int, (int Grade, int Weight)[]> PackGradeBySection = new()
    {
        [1] = new[] { (1, 661), (2, 305), (3, 34) },
        [2] = new[] { (1, 460), (2, 389), (3, 142), (4, 9) },
        [3] = new[] { (1, 154), (2, 487), (3, 339), (4, 14), (5, 6) },
        [4] = new[] { (2, 461), (3, 497), (4, 29), (5, 9), (6, 4) },
        [5] = new[] { (3, 840), (4, 133), (5, 16), (6, 11) },
    };

    /// <summary>Captured canvases are 9–11 tall and always at least 10 for a full map.</summary>
    public const int MinPackedHeight = 10;

    /// <summary>Map generation attempts, mirroring `map.mapAttempts` / `maxFailures`.</summary>
    public const int MapAttempts = 12;
    public const int MaxFailures = 60;

    /// <summary>Packs offered per pack room (verified: always 6); 3 of them are shown.</summary>
    public const int RoomPackCount = 6;
    public const int OfferCount = 3;

    // ── pack odds (measured; docs/PACK-ODDS.md) ──────────────────────────────

    /// <summary>
    /// E.G.O tier share per pack grade (ZAYIN, TETH, HE, WAW, ALEPH), measured over the
    /// 17 933 E.G.O cards the corpus dealt. The dials ship only grade 2's row
    /// (`EgoGradeOverrideByGrade[1]` = 21.5 / 76.5 / 2.0 / 0), which agrees with the
    /// measurement — the server owns a full per-grade table and the client folds the rest for
    /// display. These rows are that table, read back from the wire.
    /// </summary>
    public static readonly double[][] EgoTierByPackGrade =
    {
        new[] { 0.6314, 0.3610, 0.0076, 0.0000, 0.0 },
        new[] { 0.2047, 0.7588, 0.0360, 0.0005, 0.0 },
        new[] { 0.1012, 0.7587, 0.1399, 0.0003, 0.0 },
        new[] { 0.0003, 0.2474, 0.7481, 0.0041, 0.0 },
        new[] { 0.0000, 0.1007, 0.8404, 0.0589, 0.0 },
        new[] { 0.0000, 0.0018, 0.5647, 0.4335, 0.0 },
    };

    /// <summary>
    /// Share of a *free* (non-guaranteed) personality slot that is drawn from the pack's own
    /// label pool rather than the whole catalogue. Measured: a keyword pack's free slots land
    /// on the keyword 40.9–52.0%, and `0.3 + 0.7 × catalogue-share` reproduces every one of
    /// them within 3.7pp, so the split is 0.3 label / 0.7 catalogue. Affiliation packs get no
    /// boost — their free slots hit the affiliation only 5.8%, the plain catalogue share.
    /// </summary>
    public const double FreeSlotLabelShare = 0.3;

    // ── gate tolerances (documented in docs/GENERATOR-SPEC.md §6) ─────────────
    public const double RoomCountTolerancePp = 5.0;
    public const double TypeMixTolerancePp = 6.0;
    public const double LinkDegreeTolerancePp = 6.0;
}
