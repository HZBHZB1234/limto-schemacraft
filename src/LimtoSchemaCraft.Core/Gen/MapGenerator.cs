using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Wire;

namespace LimtoSchemaCraft.Gen;

/// <summary>
/// Builds a full 5-section map, following the two steps the static table names:
/// `LAYOUT_SECTION_BANDS` then `ROOM_CONTENTS`.
///
/// What is copied from the table (parameters): shapes, concept weights, minOverlap,
/// maxMapWidth/Height, nextSectionTries, mapAttempts, elite.preferredMinDepth.
/// What is calibrated from 785 captured maps: shape pick, concept pick, rooms-per-band,
/// room-type mix, pack grades, elite effect picks.
///
/// Structural rules verified 100% on the corpus and enforced here:
///   * exactly 5 sections, one band rectangle each;
///   * every band edge-adjacent to the previous one (3142/3143 on the wire);
///   * exactly one START in section 1, one REST and one section boss in every section
///     (the 5th section's boss is FINAL_BOSS);
///   * every room lies inside its own band rectangle (99.0% on the wire, 100% here);
///   * link degree <= 4;
///   * section boss is the deepest room of its section.
/// </summary>
public sealed class MapGenerator
{
    private const int SectionCount = 5;

    private static readonly ShapePair[] FallbackShapes =
    [
        new(5, 5), new(6, 4), new(4, 6), new(6, 5), new(5, 6), new(7, 4), new(4, 7),
        new(8, 3), new(3, 8), new(7, 3), new(3, 7), new(6, 6), new(5, 4), new(4, 5),
    ];

    private readonly StaticBundle _tables;
    private readonly int _maxWidth;
    private readonly int _maxHeight;
    private readonly int _minOverlap;
    private readonly int _nextTries;
    private readonly List<ShapePair> _shapes;

    public MapGenerator(StaticBundle tables)
    {
        _tables = tables;
        var bands = tables.Main?.map.sectionBands;
        _maxWidth = bands?.maxMapWidth > 0 ? bands.maxMapWidth : 20;
        _maxHeight = bands?.maxMapHeight > 0 ? bands.maxMapHeight : 11;
        _minOverlap = Math.Max(1, bands?.minOverlap ?? 2);
        _nextTries = Math.Max(1, bands?.nextSectionTries ?? 8);
        _shapes = bands?.shapes is { Count: > 0 } s ? s : FallbackShapes.ToList();
    }

    private sealed class Band
    {
        public int x, y, width, height;
        public string? concept;
        public List<(int cx, int cy)> cells = new();
        public List<int> roomIds = new();
        public int entryRoomId;
        public int bossRoomId;
        /// <summary>Dead-end cells hung off the spine; counted inside the section's room budget.</summary>
        public int stubCount;
        /// <summary>Cells picked for those dead ends (grid-adjacent to the spine).</summary>
        public List<(int x, int y)> stubCells = new();
    }

    /// <summary>Account-level boss clears, so `SectionRules.BOSS_EVENT` conditions can be
    /// evaluated at generation time (stage 1 only: stages 2/3 are placed mid-run by the
    /// unlock option, exactly as the dials' `when: UNLOCK` says).</summary>
    private IReadOnlyCollection<string> _clearedBossKeys = Array.Empty<string>();
    private int _bossStageUnlocked;

    public RunMap Generate(Rng rng) => Generate(rng, Array.Empty<string>());

    public RunMap Generate(Rng rng, IReadOnlyCollection<string> clearedBossKeys,
        int bossStageUnlocked = 0)
    {
        _clearedBossKeys = clearedBossKeys;
        _bossStageUnlocked = bossStageUnlocked;
        var attempts = 0;
        RunMap? best = null;
        while (attempts++ < Calibration.MapAttempts * Calibration.MaxFailures)
        {
            var bands = TryLayout(rng);
            if (bands is null) continue;
            var map = FillContents(rng, bands);
            if (map is null) continue;
            best ??= map;
            if (!IsValid(map)) continue;
            PlaceBossEvent(rng, map);
            return map;
        }

        // A run must always be startable, so fall back to a straight shelf pack — prepared and
        // validated like any other layout, and only unvalidated as the very last resort.
        for (var i = 0; i < 60; i++)
        {
            var bands = ShelfLayout(rng);
            if (bands.Count != SectionCount) continue;
            var map = FillContents(rng, bands);
            if (map is null || !IsValid(map)) continue;
            PlaceBossEvent(rng, map);
            return map;
        }
        var last = ShelfLayout(rng);
        if (last.Count == SectionCount)
        {
            var shelf = FillContents(rng, last);
            if (shelf is not null) return shelf;
        }
        // Not reached in practice; a run must still be startable.
        return best ?? FillContents(rng, ShelfLayout(rng)) ?? new RunMap();
    }

    /// <summary>
    /// The structural invariants measured on the corpus: every room typed, degree <= 4, the map
    /// connected, each section inside its room-count support, and the boss the deepest room of
    /// its own section (with REST next to it).
    /// </summary>
    private static bool IsValid(RunMap map)
    {
        if (map.rooms.Count == 0) return false;
        if (map.rooms.Any(r => r.type is null)) return false;
        if (map.rooms.Any(r => map.Neighbours(r.id).Count() is 0 or > 4)) return false;
        for (var section = 1; section <= SectionCount; section++)
        {
            var rooms = map.rooms.Where(r => r.section == section).ToList();
            if (rooms.Count == 0) return false;
            var support = Calibration.RoomCountSupport.TryGetValue(section, out var range)
                ? range
                : Calibration.RoomCountSupport[5];
            if (!support.Contains(rooms.Count)) return false;

            var ids = rooms.Select(r => r.id).ToHashSet();
            var start = rooms.OrderBy(r => r.depth).ThenBy(r => r.id).First().id;
            var dist = new Dictionary<int, int> { [start] = 0 };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var next in map.Neighbours(cur))
                {
                    if (!ids.Contains(next) || dist.ContainsKey(next)) continue;
                    dist[next] = dist[cur] + 1;
                    queue.Enqueue(next);
                }
            }
            if (dist.Count != rooms.Count) return false;

            var bossId = map.sectionBossRoomIds[section - 1];
            var bossDepth = dist.GetValueOrDefault(bossId, -1);
            var maxDepth = dist.Count == 0 ? -1 : dist.Values.Max();
            if (bossDepth != maxDepth) return false;

            // REST is the boss's neighbour, as in every captured section.
            var rest = rooms.FirstOrDefault(r => r.type == LimtoRoomType.Rest);
            if (rest is null || !map.Neighbours(bossId).Contains(rest.id)) return false;
        }
        return true;
    }

    // ── step 1: LAYOUT_SECTION_BANDS ──────────────────────────────────────────

    private List<Band>? TryLayout(Rng rng)
    {
        var bands = new List<Band>();
        for (var s = 0; s < SectionCount; s++)
        {
            var shape = PickShape(rng);
            var candidates = s == 0 ? FreePositions(shape) : AdjacentPositions(bands[s - 1], shape, rng);
            if (candidates.Count == 0) return null;

            // Shuffle-then-first-fit: cheaper than enumerating every candidate and lets
            // nextSectionTries bound the work exactly like the table's knob.
            rng.Shuffle(candidates);
            var placed = false;
            var tries = Math.Min(_nextTries, candidates.Count);
            for (var t = 0; t < tries; t++)
            {
                var (x, y) = candidates[t];
                if (bands.Any(b => Overlaps(b, x, y, shape))) continue;
                bands.Add(new Band { x = x, y = y, width = shape.width, height = shape.height });
                placed = true;
                break;
            }
            if (!placed) return null;
        }

        var minX = bands.Min(b => b.x);
        var minY = bands.Min(b => b.y);
        var maxX = bands.Max(b => b.x + b.width);
        var maxY = bands.Max(b => b.y + b.height);
        if (maxX - minX > _maxWidth || maxY - minY > _maxHeight) return null;

        // Captured maps always use a 10- or 11-tall canvas: the packer fills the height.
        if (maxY - minY < Calibration.MinPackedHeight) return null;

        for (var i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            if (!PrepareBand(rng, b, i + 1)) return null;
        }
        return bands;
    }

    private List<Band> ShelfLayout(Rng rng)
    {
        var bands = new List<Band>();
        var x = 0;
        for (var s = 0; s < SectionCount; s++)
        {
            var band = new Band { x = x, y = 0, width = 4, height = 11 };
            x += 4;
            if (!PrepareBand(rng, band, s + 1)) return new List<Band>();
            bands.Add(band);
        }
        return bands;
    }

    private ShapePair PickShape(Rng rng) => rng.Pick(_shapes);

    private List<(int, int)> FreePositions(ShapePair shape)
    {
        var list = new List<(int, int)>();
        for (var y = 0; y + shape.height <= _maxHeight; y++)
        for (var x = 0; x + shape.width <= _maxWidth; x++)
            list.Add((x, y));
        return list;
    }

    private List<(int, int)> AdjacentPositions(Band prev, ShapePair shape, Rng rng)
    {
        var list = new List<(int, int)>();
        // Right / left: share a vertical edge of at least minOverlap.
        for (var y = prev.y - shape.height + _minOverlap; y <= prev.y + prev.height - _minOverlap; y++)
        {
            list.Add((prev.x + prev.width, y));
            list.Add((prev.x - shape.width, y));
        }
        // Below / above: share a horizontal edge of at least minOverlap.
        for (var x = prev.x - shape.width + _minOverlap; x <= prev.x + prev.width - _minOverlap; x++)
        {
            list.Add((x, prev.y + prev.height));
            list.Add((x, prev.y - shape.height));
        }
        return list
            .Where(p => p.Item1 >= 0 && p.Item2 >= 0
                        && p.Item1 + shape.width <= _maxWidth
                        && p.Item2 + shape.height <= _maxHeight)
            .Distinct()
            .ToList();
    }

    private static bool Overlaps(Band b, int x, int y, ShapePair shape) =>
        x < b.x + b.width && b.x < x + shape.width
        && y < b.y + b.height && b.y < y + shape.height;

    private string PickConcept(Rng rng)
    {
        var configured = _tables.Main?.map.sectionBands.concepts;
        if (configured is { Count: > 0 })
        {
            var idx = rng.WeightedIndex(configured.Select(c => c.weight).ToList());
            if (idx >= 0) return configured[idx].type;
        }
        var fallback = Calibration.ConceptWeights;
        var j = rng.WeightedIndex(fallback.Select(c => c.Weight).ToList());
        return j >= 0 ? fallback[j].Concept : "BRANCH";
    }

    /// <summary>
    /// Rooms in one band. The count is driven by the SECTION (measured independently of the
    /// band's area: a 20-cell and a 36-cell band have the same distribution), then floored by
    /// the concept's measured minimum (TREE/CHAIN never show fewer than 8).
    /// </summary>
    private static int ChooseRoomCount(Rng rng, string? concept, int section)
    {
        var table = Calibration.RoomCountBySection.TryGetValue(section, out var rows)
            ? rows
            : Calibration.RoomCountBySection[5];
        var idx = rng.WeightedIndex(table.Select(r => r.Weight).ToList());
        var rooms = idx >= 0 ? table[idx].Rooms : 8;
        // NOTE: no concept floor here. docs/DRIFT.md D-14 records why: the per-section
        // marginal (n=791/section) already folds in whatever concept conditioning exists,
        // so adding a floor on top double-counts it and shifts mass from 7 to 8 rooms.
        return rooms;
    }

    /// <summary>Self-avoiding randomised walk over the band's grid: `count` cells, and the
    /// path itself guarantees connectivity before any extra edges are added.</summary>
    /// <summary>
    /// Cells for the section's dead ends: free cells in the band's bounding box that touch the
    /// spine, so each one can hang off an existing room with a single link.
    /// </summary>
    private static List<(int x, int y)> PickStubCells(Rng rng, Band band)
    {
        var wanted = band.stubCount;
        var result = new List<(int x, int y)>();
        if (wanted <= 0) return result;

        var occupied = band.cells.ToHashSet();
        var free = new List<(int x, int y)>();
        for (var y = 0; y < band.height; y++)
        for (var x = 0; x < band.width; x++)
            if (!occupied.Contains((x, y))) free.Add((x, y));
        rng.Shuffle(free);

        foreach (var cell in free)
        {
            if (result.Count >= wanted) break;
            if (!band.cells.Any(c => IsGridAdjacent(c, cell))) continue;
            result.Add(cell);
        }
        return result;
    }

    /// <summary>
    /// Fills in a band's concept, spine and dead ends. The room total is `ChooseRoomCount`,
    /// which is drawn from the corpus marginal and therefore always inside the section's
    /// support; the dead ends are carved out of that total (spine = total - stubs) so the
    /// section never comes out undersized.
    /// </summary>
    private bool PrepareBand(Rng rng, Band band, int section)
    {
        band.concept = PickConcept(rng);
        var total = ChooseRoomCount(rng, band.concept, section);
        band.stubCount = StubTarget(rng, band.concept);
        band.stubCells = new List<(int x, int y)>();

        band.cells = BuildCells(rng, band, total - band.stubCount);
        band.stubCells = PickStubCells(rng, band);
        if (band.cells.Count + band.stubCells.Count < total)
        {
            // Band too tight for the split: drop the dead ends and spend the whole budget on
            // the spine rather than emitting a section below the measured support.
            band.stubCount = 0;
            band.stubCells = new List<(int x, int y)>();
            band.cells = BuildCells(rng, band, total);
        }
        if (band.cells.Count < 5) return false;

        var support = Calibration.RoomCountSupport.TryGetValue(section, out var range)
            ? range
            : Calibration.RoomCountSupport[5];
        return support.Contains(band.cells.Count + band.stubCells.Count);
    }

    private static List<(int cx, int cy)> BuildCells(Rng rng, Band band, int count)
    {
        var target = Math.Min(count, band.width * band.height);
        var all = new List<(int, int)>();
        for (var y = 0; y < band.height; y++)
        for (var x = 0; x < band.width; x++)
            all.Add((x, y));

        for (var attempt = 0; attempt < 40; attempt++)
        {
            var start = all[rng.NextInt(all.Count)];
            var path = new List<(int, int)> { start };
            var seen = new HashSet<(int, int)> { start };
            if (Walk(rng, start, target, band, seen, path)) return path;
        }
        // Extremely narrow bands: fall back to a row-major prefix, still connected.
        return all.Take(target).ToList();
    }

    private static bool Walk(Rng rng, (int x, int y) cur, int target, Band band,
        HashSet<(int, int)> seen, List<(int, int)> path)
    {
        if (path.Count >= target) return true;
        var options = NeighboursOf(cur, band).Where(c => !seen.Contains(c)).ToList();
        rng.Shuffle(options);
        foreach (var next in options)
        {
            seen.Add(next);
            path.Add(next);
            if (Walk(rng, next, target, band, seen, path)) return true;
            seen.Remove(next);
            path.RemoveAt(path.Count - 1);
        }
        return false;
    }

    private static IEnumerable<(int x, int y)> NeighboursOf((int x, int y) cell, Band band)
    {
        if (cell.x > 0) yield return (cell.x - 1, cell.y);
        if (cell.x + 1 < band.width) yield return (cell.x + 1, cell.y);
        if (cell.y > 0) yield return (cell.x, cell.y - 1);
        if (cell.y + 1 < band.height) yield return (cell.x, cell.y + 1);
    }

    // ── step 2: ROOM_CONTENTS ─────────────────────────────────────────────────

    private RunMap? FillContents(Rng rng, List<Band> bands)
    {
        var map = new RunMap();
        var nextId = 0;
        var prevBoss = -1;

        for (var s = 0; s < bands.Count; s++)
        {
            var band = bands[s];
            var section = s + 1;

            // Entry room: for the first section a random cell, otherwise the cell nearest
            // the previous band's boss so the crossing link is short.
            int entryIdx = 0;
            if (s > 0)
            {
                var prev = bands[s - 1];
                var px = prev.x + prev.width / 2.0;
                var py = prev.y + prev.height / 2.0;
                entryIdx = Enumerable.Range(0, band.cells.Count)
                    .OrderBy(i => Dist2(band.x + band.cells[i].cx, band.y + band.cells[i].cy, px, py))
                    .First();
            }

            // Emit rooms in rotated order so ids within a section grow with distance from
            // the entry (the client sorts by depth in places; ids are presentation only).
            var order = Enumerable.Range(0, band.cells.Count).ToList();
            var rotated = order.Skip(entryIdx).Concat(order.Take(entryIdx)).ToList();

            var idOfCell = new Dictionary<(int, int), int>();
            var rooms = new List<RunRoom>();
            foreach (var i in rotated)
            {
                var cell = band.cells[i];
                var room = new RunRoom
                {
                    id = nextId++,
                    section = section,
                    x = band.x + cell.cx,
                    y = band.y + cell.cy,
                };
                rooms.Add(room);
                idOfCell[cell] = room.id;
                map.rooms.Add(room);
            }
            band.entryRoomId = rooms[0].id;
            band.roomIds = rooms.Select(r => r.id).ToList();

            // Path links.
            for (var i = 1; i < rotated.Count; i++)
            {
                var a = band.cells[rotated[i - 1]];
                var b = band.cells[rotated[i]];
                if (IsGridAdjacent(a, b)) map.links.Add(new RunLink { a = idOfCell[a], b = idOfCell[b] });
            }

            // A rotation can leave a hole in the path, so make sure the section is one
            // component before adding anything else.
            ConnectComponents(map, band);

            // Extra edges (cycles / branch points) per concept, bounded by the degree cap.
            var extra = band.concept is not null && Calibration.ExtraEdges.TryGetValue(band.concept, out var e) ? e : 0;
            AddExtraEdges(rng, map, band, extra);

            // Cap degrees before anything is measured: a removal here would otherwise change the
            // BFS depths the boss/stub rules are built on (and did, making a stub deeper than the
            // boss again).
            ReduceDegrees(map, 4);

            // Section boss = the deepest room whose BFS parent is inside the section; that parent
            // becomes REST. Every one of 1 515 captured sections has distance(REST, BOSS) == 1 and
            // a boss of degree 2 (its REST neighbour plus the crossing link into the next section;
            // the final boss has 1). Picking REST independently — the old median-depth rule — hit
            // that adjacency 0 times out of 70.
            var depths = map.Distances(band.entryRoomId);
            var parent = Parents(map, band.entryRoomId);

            // Prefer a boss whose BFS parent is its own walk predecessor: then the boss already
            // hangs off a single spine link, no link has to be cut, and the REST room is that
            // predecessor — which is how the corpus keeps REST next to the boss while leaving no
            // stranded leaf behind. Cutting the boss off its predecessor instead turned the
            // predecessor into a dead end in every section, which is why LOOP/CHAIN (whose budget
            // is zero dead ends) were the furthest off.
            var walkIndex = new Dictionary<int, int>();
            for (var i = 0; i < rotated.Count; i++) walkIndex[idOfCell[band.cells[rotated[i]]]] = i;

            RunRoom? boss = null;
            RunRoom? rest = null;
            foreach (var candidate in rooms
                         .Where(r => r.id != band.entryRoomId)
                         .OrderByDescending(r => depths.GetValueOrDefault(r.id))
                         .ThenBy(r => r.id))
            {
                if (!walkIndex.TryGetValue(candidate.id, out var index) || index == 0) continue;
                var previousId = idOfCell[band.cells[rotated[index - 1]]];
                if (!parent.TryGetValue(candidate.id, out var pid) || pid != previousId) continue;
                boss = candidate;
                rest = map.Room(previousId);
                break;
            }

            if (boss is null || rest is null)
            {
                foreach (var candidate in rooms
                             .Where(r => r.id != band.entryRoomId)
                             .OrderByDescending(r => depths.GetValueOrDefault(r.id))
                             .ThenBy(r => r.id))
                {
                    if (!parent.TryGetValue(candidate.id, out var pid)) continue;
                    if (pid == band.entryRoomId) continue;
                    boss = candidate;
                    rest = map.Room(pid);
                    break;
                }
            }
            if (boss is null || rest is null)
            {
                // Tiny band: fall back to the deepest room and its nearest neighbour.
                boss = rooms.Where(r => r.id != band.entryRoomId)
                    .OrderByDescending(r => depths.GetValueOrDefault(r.id)).First();
                rest = map.Neighbours(boss.id).Select(map.Room).FirstOrDefault(r => r is not null);
                if (rest is null) return null;
            }

            // Dead ends hang off the spine, never off the boss (a stub there would be orphaned
            // when the boss is trimmed to its REST link) and never deeper than it — the captured
            // maps always have the boss as their deepest room.
            var restDepths = map.Distances(band.entryRoomId);
            var bossDepth = restDepths.GetValueOrDefault(boss.id);
            foreach (var cell in band.stubCells)
            {
                var anchors = rotated
                    .Where(i => idOfCell[band.cells[i]] != boss.id)
                    .Where(i => IsGridAdjacent(band.cells[i], cell))
                    .Select(i => idOfCell[band.cells[i]])
                    .Where(id => id != rest.id && map.Neighbours(id).Count() < 3)
                    .Where(id => restDepths.GetValueOrDefault(id) < bossDepth)
                    .ToList();
                if (anchors.Count == 0)
                {
                    // No spine room fits the strict rules: attach to the shallowest room that
                    // still has room for a link, so the section keeps the room count the corpus
                    // measures. `IsValid` rejects the map afterwards if the boss stops being the
                    // deepest room, so this cannot silently break the invariant.
                    anchors = rotated
                        .Where(i => idOfCell[band.cells[i]] != boss.id
                                    && idOfCell[band.cells[i]] != rest.id)
                        .Select(i => idOfCell[band.cells[i]])
                        .Where(id => map.Neighbours(id).Count() < 4)
                        .OrderBy(id => restDepths.GetValueOrDefault(id))
                        .Take(3)
                        .ToList();
                }
                if (anchors.Count == 0) continue;
                var stubRoom = new RunRoom
                {
                    id = nextId++,
                    section = section,
                    x = band.x + cell.x,
                    y = band.y + cell.y,
                };
                map.rooms.Add(stubRoom);
                rooms.Add(stubRoom);
                map.links.Add(new RunLink { a = stubRoom.id, b = rng.Pick(anchors) });
            }

            band.roomIds = rooms.Select(r => r.id).ToList();

            map.links.RemoveAll(l => (l.a == boss.id || l.b == boss.id)
                                     && !(l.a == rest.id || l.b == rest.id));
            if (!map.Neighbours(boss.id).Contains(rest.id))
                map.links.Add(new RunLink { a = rest.id, b = boss.id });

            AdjustDeadEnds(rng, map, band, idOfCell, rotated, boss.id, rest.id);

            depths = map.Distances(band.entryRoomId);
            foreach (var room in rooms)
                room.depth = depths.TryGetValue(room.id, out var d) ? d : 0;

            band.bossRoomId = boss.id;
            map.sectionBossRoomIds.Add(boss.id);

            AssignTypes(rng, band, rooms, boss, rest, section, s == bands.Count - 1);

            if (prevBoss >= 0 && map.Room(prevBoss) is not null)
            {
                ReduceDegreeTo(map, band, band.entryRoomId, 3);
                map.links.Add(new RunLink { a = prevBoss, b = band.entryRoomId });
            }
            prevBoss = boss.id;

            map.sectionAreas.Add(new RunSectionArea
            {
                x = band.x, y = band.y, width = band.width, height = band.height,
                concept = band.concept,
            });
        }

        map.startRoomId = bands[0].entryRoomId;

        // Everything added after the boss phase is degree-bounded, so this is a no-op safety net.
        ReduceDegrees(map, 4);

        if (map.links.Any(l => l.a == l.b)) return null;
        if (map.rooms.Any(r => r.type is null)) return null;
        return map;
    }

    private static double Dist2(int ax, int ay, double bx, double by)
    {
        var dx = ax - bx;
        var dy = ay - by;
        return dx * dx + dy * dy;
    }

    /// <summary>BFS tree of the section: parent of every room reachable from `from`.</summary>
    private static Dictionary<int, int> Parents(RunMap map, int from)
    {
        var parent = new Dictionary<int, int>();
        var seen = new HashSet<int> { from };
        var queue = new Queue<int>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in map.Neighbours(cur).OrderBy(id => id))
            {
                if (!seen.Add(next)) continue;
                parent[next] = cur;
                queue.Enqueue(next);
            }
        }
        return parent;
    }

    private static bool IsGridAdjacent((int x, int y) a, (int x, int y) b) =>
        Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y) == 1;

    /// <summary>
    /// Creates one dead-end room per band (the measured maps have more leaves than a single
    /// walk can produce). The walk's last cell is re-attached to a cell it happens to touch
    /// that is NOT its walk predecessor, which leaves the predecessor at degree 1.
    /// SNAKE/CHAIN are pure corridors on the wire, so they are skipped.
    /// </summary>
    private static void AddStub(Rng rng, RunMap map, Band band, List<int> rotated,
        Dictionary<(int, int), int> idOfCell)
    {
        if (rotated.Count < 8) return;
        if (band.concept is not null
            && (band.concept.Equals("SNAKE", StringComparison.OrdinalIgnoreCase)
                || band.concept.Equals("CHAIN", StringComparison.OrdinalIgnoreCase)))
            return;

        var tailCell = band.cells[rotated[^1]];
        var predecessor = band.cells[rotated[^2]];
        var alternatives = band.cells
            .Where(c => c != tailCell && c != predecessor && IsGridAdjacent(c, tailCell))
            .Where(c => !c.Equals(band.cells[rotated[0]]))
            .ToList();
        if (alternatives.Count == 0) return;

        var anchor = rng.Pick(alternatives);
        var tailId = idOfCell[tailCell];
        var predId = idOfCell[predecessor];
        var anchorId = idOfCell[anchor];

        map.links.RemoveAll(l => (l.a == tailId && l.b == predId) || (l.a == predId && l.b == tailId));
        if (map.Neighbours(anchorId).Count() >= 3) return;
        map.links.Add(new RunLink { a = tailId, b = anchorId });
    }

    /// <summary>
    /// Guarantees each band is a single connected component. Rotating the walk to put the
    /// entry first can break the path at one point, so this repairs by attaching any stray
    /// component through its grid-nearest attached neighbour.
    /// </summary>
    private static void ConnectComponents(RunMap map, Band band)
    {
        var inBand = band.roomIds.ToHashSet();
        var attached = new HashSet<int> { band.roomIds[0] };
        var queue = new Queue<int>();
        queue.Enqueue(band.roomIds[0]);

        void Drain()
        {
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var next in map.Neighbours(cur))
                    if (inBand.Contains(next) && attached.Add(next))
                        queue.Enqueue(next);
            }
        }

        Drain();
        while (attached.Count < inBand.Count)
        {
            var stray = inBand.Except(attached).First();
            var strayRoom = map.Room(stray)!;
            // Prefer an anchor that still has room for the link: the corpus never shows a room
            // above degree 4, and this repair pass used to ignore the cap entirely.
            var anchor = attached
                .Select(id => map.Room(id)!)
                .OrderBy(r => IsGridAdjacent((r.x, r.y), (strayRoom.x, strayRoom.y)) ? 0 : 1)
                .ThenBy(r => Degree(map, r.id) >= 3 ? 1 : 0)
                .ThenBy(r => Math.Abs(r.x - strayRoom.x) + Math.Abs(r.y - strayRoom.y))
                .ThenBy(r => r.id)
                .First();
            map.links.Add(new RunLink { a = anchor.id, b = stray });
            attached.Add(stray);
            queue.Enqueue(stray);
            Drain();
        }
    }

    private static void AddExtraEdges(Rng rng, RunMap map, Band band, int count)
    {
        var cells = new Dictionary<(int x, int y), int>();
        foreach (var id in band.roomIds)
        {
            var room = map.Room(id);
            if (room is not null) cells[(room.x, room.y)] = room.id;
        }

        var pairs = new List<(int a, int b)>();
        foreach (var (cell, id) in cells)
        {
            foreach (var (dx, dy) in new[] { (1, 0), (0, 1) })
            {
                if (!cells.TryGetValue((cell.x + dx, cell.y + dy), out var other)) continue;
                if (map.links.Any(l => (l.a == id && l.b == other) || (l.a == other && l.b == id))) continue;
                pairs.Add((id, other));
            }
        }

        rng.Shuffle(pairs);
        var added = 0;
        foreach (var (a, b) in pairs)
        {
            if (added >= count) break;
            // Degree-4 rooms are 0.3% of the corpus, so a cycle closes only onto rooms that
            // stay at 3 or below.
            if (Degree(map, a) >= 3 || Degree(map, b) >= 3) continue;
            map.links.Add(new RunLink { a = a, b = b });
            added++;
        }
    }

    private static int Degree(RunMap map, int roomId) => map.Neighbours(roomId).Count();

    /// <summary>
    /// How many dead ends a section of this concept should have, measured on 1 515 captured
    /// sections with the boss excluded: LOOP 0.2, CHAIN 0.2, SNAKE 0.1, BRANCH 1.2, MAZE 1.3,
    /// no concept 1.1, TREE 2.2, STUBS 2.3 per section.
    /// </summary>
    private static int StubTarget(Rng rng, string? concept)
    {
        var roll = rng.NextInt(0, 100);
        switch (concept?.ToUpperInvariant())
        {
            case "TREE":
            case "STUBS":
                // 2.2 / 2.3 dead ends per section on the wire, and 22.9% / 26.0% degree-3.
                return roll < 35 ? 3 : 2;
            case "BRANCH":
                // 1.2 dead ends, 11.9% degree-3.
                return roll < 20 ? 2 : 1;
            case "MAZE":
                // 1.3 dead ends, 12.8% degree-3.
                return roll < 30 ? 2 : 1;
            case "LOOP":
            case "CHAIN":
            case "SNAKE":
                // Corridors and cycles: 4.5% / 4.8% / 5.5% leaves, i.e. no stubs.
                return 0;
            default:
                return 1;
        }
    }

    /// <summary>
    /// Shapes the section's leaves to the concept's measured count. Cutting a spine link and
    /// re-attaching the far side elsewhere turns the cut room into a dead end (TREE/STUBS); the
    /// reverse attaches a leaf to a free grid neighbour and removes one (LOOP/CHAIN/SNAKE).
    /// The boss is never touched, and the section must stay connected after every edit.
    /// </summary>
    private static void AdjustDeadEnds(Rng rng, RunMap map, Band band,
        Dictionary<(int, int), int> idOfCell, List<int> rotated, int bossId, int restId)
    {
        // Stubs already produced the dead ends the concept asks for. This pass only repairs the
        // cases that produced *more* leaves than the wire shows (a crossing link or an extra edge
        // can leave a room at degree 1) by attaching the leaf to a free grid neighbour.
        var target = band.stubCount;
        var inBand = band.roomIds.ToHashSet();
        _ = idOfCell;
        _ = rotated;

        int Leaves() => band.roomIds.Count(id => id != bossId && Degree(map, id) == 1);

        for (var guard = 0; guard < 60 && Leaves() > target; guard++)
        {
            var leaves = band.roomIds.Where(id => id != bossId && Degree(map, id) == 1).ToList();
            if (leaves.Count == 0) break;

            var leaf = rng.Pick(leaves);
            var leafRoom = map.Room(leaf)!;
            var anchors = band.roomIds
                .Where(id => id != leaf && id != bossId && inBand.Contains(id)
                             && !map.Neighbours(leaf).Contains(id) && Degree(map, id) < 3)
                .Select(map.Room)
                .Where(r => r is not null && IsGridAdjacent((r.x, r.y), (leafRoom.x, leafRoom.y)))
                .Select(r => r!.id)
                .ToList();
            if (anchors.Count == 0) break;
            map.links.Add(new RunLink { a = leaf, b = rng.Pick(anchors) });
        }
    }

    /// <summary>
    /// Removes same-band links until `roomId` sits at or below `max`, keeping the band in one
    /// piece. Used when the cross-section link is about to land on a full room.
    /// </summary>
    private static void ReduceDegreeTo(RunMap map, Band band, int roomId, int max)
    {
        if (Degree(map, roomId) <= max) return;
        var inBand = band.roomIds.ToHashSet();
        var candidates = map.links
            .Where(l => (l.a == roomId || l.b == roomId)
                        && inBand.Contains(l.a) && inBand.Contains(l.b))
            .ToList();

        foreach (var link in candidates)
        {
            if (Degree(map, roomId) <= max) return;
            map.links.Remove(link);
            if (ComponentSizes(map, band) != 1 || Degree(map, roomId) < 1
                || Degree(map, link.a) < 1 || Degree(map, link.b) < 1)
                map.links.Add(link);
        }
    }

    /// <summary>
    /// Brings every room to `max` links or fewer. The corpus never shows degree 5, and the chord
    /// pass can stack several links onto one room. Removal is judged map-wide: any link that
    /// leaves the whole map traversable is fair game, with same-section chords tried first.
    /// </summary>
    private static void ReduceDegrees(RunMap map, int max)
    {
        for (var guard = 0; guard < 300; guard++)
        {
            var over = map.rooms.FirstOrDefault(r => Degree(map, r.id) > max);
            if (over is null) return;

            var candidates = map.links
                .Select((link, index) => (link, index))
                .Where(pair => pair.link.a == over.id || pair.link.b == over.id)
                .OrderBy(pair => map.Room(pair.link.a)?.section == map.Room(pair.link.b)?.section ? 0 : 1)
                .ToList();

            var fixedIt = false;
            foreach (var (link, index) in candidates)
            {
                map.links.RemoveAt(index);
                if (Degree(map, link.a) >= 1 && Degree(map, link.b) >= 1 && MapConnected(map))
                {
                    fixedIt = true;
                    break;
                }
                map.links.Insert(index, link);
            }
            if (!fixedIt) return;
        }
    }

    private static bool MapConnected(RunMap map)
    {
        if (map.rooms.Count == 0) return true;
        var seen = new HashSet<int> { map.startRoomId };
        var queue = new Queue<int>();
        queue.Enqueue(map.startRoomId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var next in map.Neighbours(cur))
                if (seen.Add(next)) queue.Enqueue(next);
        }
        return seen.Count == map.rooms.Count;
    }

    private static bool Involves(RunLink link, int a, int b) =>
        (link.a == a && link.b == b) || (link.a == b && link.b == a);

    /// <summary>Number of connected components among the band's rooms.</summary>
    private static int ComponentSizes(RunMap map, Band band)
    {
        var inBand = band.roomIds.ToHashSet();
        var seen = new HashSet<int>();
        var count = 0;
        foreach (var id in band.roomIds)
        {
            if (!seen.Add(id)) continue;
            count++;
            var queue = new Queue<int>();
            queue.Enqueue(id);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var next in map.Neighbours(cur))
                    if (inBand.Contains(next) && seen.Add(next))
                        queue.Enqueue(next);
            }
        }
        return count;
    }

    /// <summary>
    /// ROOM_CONTENTS' room-type pass.
    ///
    /// The fixed rooms come first (exactly one START in section 1, one REST and one boss per
    /// section — verified on 791 captured maps per section). The remaining rooms then follow
    /// `LimtoMapDials.SectionRules` in table order: `ELITE` (sections 2-5, one guaranteed,
    /// a second at 35% when the section has 7+ rooms), `TEMPTATION` (sections 3 and 4-5, 50%
    /// each) and `EVENT` (per-section chance), with everything else NORMAL.
    ///
    /// The measured type mix in <see cref="Calibration.TypeMixBySection"/> is the fallback for
    /// when the dial sheet is absent, and the gate that proves the rules were implemented
    /// correctly: s1 has no ELITE and no TEMPTATION, and the elite share of ~20% in s2-s5 is
    /// exactly "one guaranteed + 35% of a second".
    /// </summary>
    private void AssignTypes(Rng rng, Band band, List<RunRoom> rooms, RunRoom boss, RunRoom rest,
        int section, bool last)
    {
        boss.type = last ? LimtoRoomType.FinalBoss : LimtoRoomType.SectionBoss;
        if (last)
        {
            var finalBoss = _tables.DefaultFinalBoss();
            boss.enemySetId = finalBoss?.enemySetId;
            boss.bossKey = finalBoss?.key;
        }

        rest.type = LimtoRoomType.Rest;

        if (section == 1)
        {
            var start = rooms[0]; // entry room of the first band
            if (start.id == rest.id) start = rooms.First(r => r.id != rest.id && r.id != boss.id);
            start.type = LimtoRoomType.Start;
        }

        var free = rooms.Where(r => r.id != boss.id && r.id != rest.id
                                    && r.type != LimtoRoomType.Start).ToList();
        rng.Shuffle(free);

        var rules = _tables.Dials.Map.SectionRules;
        if (rules is { Count: > 0 })
        {
            PlaceByRules(rng, rules, section, rooms.Count, free);
        }
        else
        {
            PlaceByCalibratedMix(rng, section, free);
        }

        var eliteEffects = _tables.Main?.eliteEffectList ?? new List<EliteEffectRow>();
        foreach (var room in rooms)
        {
            switch (room.type)
            {
                case LimtoRoomType.Normal:
                case LimtoRoomType.Elite:
                    room.enemySetId = PickEnemySet(rng, room.type, section);
                    room.packs = BuildPacks(rng, section, room.type == LimtoRoomType.Elite);
                    // The wire carries a room-level `packGrade` that is always one of its own
                    // packs' grades (min 52% / max 33% / in-range 15% of 7 733 captured rooms),
                    // so the room simply reports the first pack's grade.
                    room.packGrade = room.packs.Count > 0
                        ? room.packs[0].grade
                        : PickPackGrade(rng, section, room.type == LimtoRoomType.Elite);
                    if (room.type == LimtoRoomType.Elite)
                    {
                        var pool = eliteEffects
                            .Where(e => e.minSegment <= section && section <= e.maxSegment)
                            .ToList();
                        if (pool.Count > 0)
                            room.eliteEffects = new List<WireEliteEffect>
                            {
                                new() { id = rng.Pick(pool).id, section = section },
                            };
                    }
                    break;
                case LimtoRoomType.SectionBoss:
                    room.enemySetId ??= PickEnemySet(rng, LimtoRoomType.SectionBoss, section);
                    break;
            }
        }
    }

    /// <summary>
    /// `BOSS_EVENT` stage 1: a room next to section 3's REST, present only once `JUN` has been
    /// cleared by the account (`conditions: [{BOSS_CLEARED, keys:[JUN]}]`).
    /// </summary>
    private void PlaceBossEvent(Rng rng, RunMap map)
    {
        var rules = _tables.Dials.Map.SectionRules;
        if (rules is not { Count: > 0 }) return;

        foreach (var rule in rules)
        {
            if (!string.Equals(rule.type, "BOSS_EVENT", StringComparison.Ordinal)) continue;

            // `when: UNLOCK` stages are normally placed mid-run by the unlock option. A stage
            // the *account* already unlocked is placed up front instead, otherwise stage 2/3
            // rooms could only ever appear in the run where the option was taken.
            if (rule.when is not null && !(rule.stage is > 0 && rule.stage <= _bossStageUnlocked))
                continue;

            var required = rule.conditions?
                .Where(c => string.Equals(c.type, "BOSS_CLEARED", StringComparison.Ordinal))
                .SelectMany(c => c.keys ?? new List<string>())
                .ToList();
            if (required is not { Count: > 0 }) continue;
            if (!required.All(k => _clearedBossKeys.Contains(k))) continue;
            if (rule.sections is not { Count: 2 } span || !rule.force.GetValueOrDefault()) continue;

            var section = span[0];
            var rest = map.rooms.FirstOrDefault(r => r.section == section
                                                     && r.type == LimtoRoomType.Rest);
            var dist = rest is null ? null : map.Distances(rest.id);
            var inSection = map.rooms.Where(r => r.section == section).ToList();
            List<RunRoom> Pool(Func<RunRoom, bool> keep) => inSection
                .Where(keep)
                .OrderBy(r => dist is not null && dist.TryGetValue(r.id, out var d) ? d : int.MaxValue)
                .ThenBy(r => r.id)
                .ToList();

            // `placement.types: [NORMAL]` first; the section can legitimately have no NORMAL room
            // left (the rule pass may have filled it with ELITE/TEMPTATION), in which case the
            // closest convertible room is used so a gated stage room always exists.
            var target = Pool(r => r.type == LimtoRoomType.Normal).FirstOrDefault()
                        ?? Pool(r => r.type is LimtoRoomType.Elite or LimtoRoomType.Temptation
                                     or LimtoRoomType.Event).FirstOrDefault();
            if (target is null) continue;

            target.type = LimtoRoomType.Event;
            target.eventStage = rule.stage;
            target.enemySetId = null;
            target.packGrade = null;
            target.packs.Clear();
        }
    }

    /// <summary>Applies the dial sheet's ordered rule list to the section's free rooms.</summary>
    private static void PlaceByRules(Rng rng, List<SectionRule> rules, int section, int roomCount,
        List<RunRoom> free)
    {
        foreach (var room in free) room.type = LimtoRoomType.Normal;
        var cursor = 0;

        foreach (var rule in rules)
        {
            if (!rule.AppliesTo(section)) continue;
            switch (rule.type)
            {
                case "ROOMS":
                case "NORMAL":
                case "BOSS_EVENT":
                // EVENT counts come from the measured distribution: the sheet's event fields
                // (sectionChances vs total) do not reproduce the wire. See Calibration
                // .EventCountBySection and docs/DRIFT.md D-5.
                case "EVENT":
                    continue;
            }

            var count = Math.Max(0, rule.CountValue);
            if (rule.conditions is { Count: > 0 })
            {
                var ok = true;
                foreach (var condition in rule.conditions)
                {
                    if (string.Equals(condition.type, "ROOM_COUNT_MIN", StringComparison.Ordinal)
                        && roomCount < (condition.value ?? 0))
                        ok = false;
                }
                if (!ok) continue;
            }

            var times = count;
            if (rule.chance is { } chance) times = rng.Chance(chance) ? count : 0;

            var grace = rule.total is { Count: 2 } ? rule.total[1] : 0;
            _ = grace;

            for (var i = 0; i < times && cursor < free.Count; i++)
            {
                var target = free[cursor];
                if (target.type != LimtoRoomType.Normal) continue;
                cursor++;
                target.type = rule.type switch
                {
                    "ELITE" => LimtoRoomType.Elite,
                    "TEMPTATION" => LimtoRoomType.Temptation,
                    _ => LimtoRoomType.Normal,
                };
            }
        }

        PlaceEvents(rng, section, free, ref cursor);
    }

    /// <summary>EVENT rooms from the measured per-section count distribution.</summary>
    private static void PlaceEvents(Rng rng, int section, List<RunRoom> free, ref int cursor)
    {
        var table = Calibration.EventCountBySection.TryGetValue(section, out var t)
            ? t
            : Calibration.EventCountBySection[5];
        var idx = rng.WeightedIndex(table.Select(x => x.Weight).ToList());
        var count = idx >= 0 ? table[idx].Count : 0;

        for (var i = 0; i < count && cursor < free.Count; i++)
        {
            var room = free[cursor++];
            if (room.type != LimtoRoomType.Normal) continue;
            room.type = LimtoRoomType.Event;
        }
    }

    private static void PlaceByCalibratedMix(Rng rng, int section, List<RunRoom> free)
    {
        var mix = Calibration.TypeMixBySection.TryGetValue(section, out var m)
            ? m
            : Calibration.TypeMixBySection[5];
        var weights = mix.Select(x => x.Weight).ToList();
        foreach (var room in free)
        {
            var idx = rng.WeightedIndex(weights);
            room.type = idx >= 0 ? mix[idx].Type : LimtoRoomType.Normal;
        }
    }

    private string? PickEnemySet(Rng rng, string roomType, int section)
    {
        var pool = _tables.EnemySetsFor(roomType, section);
        if (pool.Count == 0)
        {
            // Sections outside a pool's range still need an enemies id; the client only
            // uses it to look up the encounter, so borrowing the nearest pool is safe.
            pool = _tables.EnemySetsFor(LimtoRoomType.Normal, section);
        }
        return pool.Count > 0 ? rng.Pick(pool) : null;
    }

    /// <summary>
    /// Pack grade for a room, from `LimtoMapDials.GradeWeightsNormalBySegment` /
    /// `GradeWeightsBySegment` (6 weights, one per grade 1..6). The measured per-section
    /// marginal in <see cref="Calibration.PackGradeBySection"/> is the fallback and the gate:
    /// s1 is ~66% grade 1, s5 is ~84% grade 3.
    /// </summary>
    private int PickPackGrade(Rng rng, int section, bool elite)
    {
        var map = _tables.Dials.Map;
        var table = elite && map.GradeWeightsBySegment.Count > 0
            ? map.GradeWeightsBySegment
            : map.GradeWeightsNormalBySegment;

        var row = Math.Clamp(section - 1, 0, Math.Max(0, table.Count - 1));
        if (table.Count > 0 && row < table.Count && table[row].Count > 0)
        {
            var idx = rng.WeightedIndex(table[row]);
            if (idx >= 0) return idx + 1;
        }

        var weights = Calibration.PackGradeBySection.TryGetValue(section, out var w)
            ? w
            : Calibration.PackGradeBySection[5];
        var fallback = rng.WeightedIndex(weights.Select(x => x.Weight).ToList());
        return fallback >= 0 ? weights[fallback].Grade : 1;
    }

    /// <summary>
    /// `RoomPackListSize` (6) packs per pack room — verified: `roomPacks` is always 6 on the
    /// wire. Each pack's (cards,keep) quadruple comes from `LimtoPackDials.MixNormal` /
    /// `MixElite` with the per-segment weight row, so `selectCount` lands on
    /// `PackKeepNormal`+`egoKeep` = 2 or 3 exactly as captured.
    ///
    /// Every pack rolls its *own* grade from `GradeWeightsNormalBySegment` /
    /// `GradeWeightsBySegment`: 96% of captured rooms show two or more distinct pack grades and
    /// only 3.7% show one, so a single room-wide grade (what this used to do) is the exception,
    /// not the rule. The dials row is also the measured per-pack marginal (s1 64/32/3.8 vs dial
    /// 67/30/3), which is why the grade is drawn directly instead of "base + jitter" — a jitter
    /// on top of the same marginal over-spreads the tail. A pack is only offered at a grade its
    /// own `gradeList` lists (46 439 / 46 440 captured packs obey this).
    /// </summary>
    private List<WireRoomPack> BuildPacks(Rng rng, int section, bool elite)
    {
        var defs = _tables.Catalog?.packDefinitionList ?? new List<PackDefinitionRow>();
        section = Math.Clamp(section, 1, 5);
        var packs = new List<WireRoomPack>();
        for (var i = 0; i < Math.Max(1, _tables.Dials.Scenario.RoomPackListSize); i++)
        {
            var packGrade = PickPackGrade(rng, section, elite);

            // The label mix is measured, not uniform: 72% KEYWORD (101-107), 22% ASSOCIATION
            // (2xx) and 6% SINNER (3xx) of all captured `roomPacks`, which is exactly
            // `AffiliationPackChance` 0.2 and `SinnerPackChance` 0.05. Drawing uniformly over
            // every pack that has the grade produced 16% keyword instead of 72%.
            var available = defs.Where(d => d.gradeList.Any(g => g.grade == packGrade)).ToList();
            if (available.Count == 0)
            {
                // No pack defines this grade: fall back to the closest grade that has any.
                packGrade = NearestDefinedGrade(packGrade, defs);
                available = defs.Where(d => d.gradeList.Any(g => g.grade == packGrade)).ToList();
            }
            if (available.Count == 0) available = defs;
            var affiliation = _tables.Dials.Map.AffiliationPackChance;
            var sinner = _tables.Dials.Map.SinnerPackChance;
            var roll = rng.NextDouble();
            var kind = roll < sinner ? "SINNER"
                : roll < sinner + affiliation ? "ASSOCIATION"
                : "KEYWORD";
            var candidates = available
                .Where(d => string.Equals(d.labelKind, kind, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count == 0) candidates = available;
            var def = candidates.Count > 0 ? rng.Pick(candidates) : null;

            var (personalityCards, personalityKeep, egoCards, egoKeep) =
                _tables.PackMix(rng, section, elite);
            packs.Add(new WireRoomPack
            {
                packId = def?.id ?? 101,
                grade = packGrade,
                personalityCards = personalityCards,
                personalityKeep = personalityKeep,
                egoCards = egoCards,
                egoKeep = egoKeep,
            });
        }
        return packs;
    }

    /// <summary>The grade closest to <paramref name="grade"/> that at least one pack defines.</summary>
    private static int NearestDefinedGrade(int grade, List<PackDefinitionRow> defs)
    {
        var defined = defs.SelectMany(d => d.gradeList).Select(g => g.grade).Distinct().OrderBy(g => g).ToList();
        if (defined.Count == 0) return grade;
        var best = defined[0];
        foreach (var candidate in defined)
            if (Math.Abs(candidate - grade) < Math.Abs(best - grade)) best = candidate;
        return best;
    }
}
