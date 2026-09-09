using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins THPS2's placed rails: the rail-set table the grindable materials'
///     handler walks, the geometry it states, and the control that ties it to the
///     level's own grind gaps.
/// </summary>
public sealed class GbaRailTableTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";
    private const string Rom = "Tony Hawk's Pro Skater 2 (USA, Europe).gba";

    /// <summary>The engine's snap distance, 1/8 world unit, for "on a rail line".</summary>
    private const double NearRail = 0x200 / 4096.0;

    private byte[]? Load()
    {
        var path = paths.FindSampleFile(Build, Rom);
        return path == null ? null : File.ReadAllBytes(path);
    }

    [CorpusFact]
    public void TheTableReadsAsTheHandlerWalksIt()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var table = GbaRailTable.Read(rom);
        Assert.Equal(83, table.Sets.Count);
        Assert.Equal(82, table.Sets.Count(s => s.Count > 0));
        Assert.Equal(67, table.Profiles.Count);

        // The uncapped walk: set 51 is full, so its walk runs into set 52's first
        // placement exactly as the engine's does.
        Assert.Equal(5, table.Sets[51].Count);
        Assert.Equal(table.Sets[52][0], table.Sets[51][4]);
        Assert.All(table.Sets.Where((_, i) => i != 51), s => Assert.InRange(s.Count, 0, 4));

        Assert.All(table.Profiles, p =>
        {
            Assert.Equal(0, p.C3);
            Assert.True(p.Start < p.End);
            Assert.InRange(p.Cross, 0, 0x2FFF);
        });
        Assert.Equal(1, table.Profiles.Count(p => p.C2 != 0));

        // The handler's 32-bit products never wrap across any placement, and its
        // divide is the engine's magic-multiply floor: exact for non-negative
        // products below 0x20000FFF and for negative non-multiples, one low at a
        // negative exact multiple, never more than one off anywhere.
        foreach (var placement in table.Sets.SelectMany(s => s))
        {
            if (placement.ParameterRange() is not var (t0, t1))
            {
                continue;
            }

            foreach (var t in new[] { t0, t1 })
            {
                var product = (long)placement.Profile.C1 * t;
                Assert.InRange(Math.Abs(product), 0, int.MaxValue);
                var x = (int)product;
                var floor = (int)Math.Floor(x / (double)GbaRailTable.CellSpan);
                var divided = GbaRailTable.Profile.DivideByCell(x);
                Assert.InRange(divided - floor, -1, 1);
                if ((x is >= 0 and < 0x20000FFF) || (x < 0 && x % GbaRailTable.CellSpan != 0))
                {
                    Assert.Equal(floor, divided);
                }
            }
        }

        // The grindable materials: the handler's own, its two wrappers, and 34.
        Assert.Equal(
            [25, 26, 27, 28, 29, 32, 33, 34],
            Enumerable.Range(0, GbaCollisionSurface.MaterialTableCount)
                .Where(m => GbaRailTable.IsRailMaterial(rom, m)));
    }

    /// <summary>
    ///     The control that decides whether the decode is real: grind-gap records
    ///     come in start/end pairs and the rail runs between them, so a grind gap's
    ///     record should sit ON a rail line far more often than would be expected by
    ///     chance, or for the same cells drawn from other randomly chosen sets.
    /// </summary>
    [CorpusFact]
    public void GrindGapsSitOnTheDecodedRailLinesAndNotOnShuffledOnes()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var table = GbaRailTable.Read(rom);
        var categories = GbaGapTable.CategoriesOf(GbaGapTable.Find(rom));
        var rng = new Random(12345);

        var railCells = 0;
        var cells = 0;
        var near = new Dictionary<string, (int Near, int Total)>();
        var shuffled = new Dictionary<string, (int Near, int Total)>();
        var randomNear = 0;
        var randomTotal = 0;
        var perLevel = new List<int>();
        foreach (var offset in GbaLevelEntityTable.FindLevelRecordOffsets(rom))
        {
            var grid = GbaCollisionSurface.TryLoad(rom, offset)!;
            var lines = new List<(double, double, double, double)>();
            var control = new List<(double, double, double, double)>();
            var levelRail = 0;
            for (var y = 0; y < grid.Height; y++)
            {
                for (var x = 0; x < grid.Width; x++)
                {
                    cells++;
                    var placements = GbaRailTable.PlacementsInCell(rom, table, grid, x, y);
                    if (placements.Count == 0)
                    {
                        continue;
                    }

                    levelRail++;
                    var shape = grid.CellAt(x, y).Shape;
                    lines.AddRange(placements.Select(p => WorldLine(p, shape, x, y)));
                    control.AddRange(table.Sets[rng.Next(table.Sets.Count)]
                        .Where(p => p.ParameterRange() != null)
                        .Select(p => WorldLine(p, shape, x, y)));
                }
            }

            railCells += levelRail;
            perLevel.Add(levelRail);

            foreach (var e in GbaLevelEntityTable.TryRead(rom, offset) ?? [])
            {
                var category = e.IsGap ? categories.GetValueOrDefault(e.GapId) ?? "OTHER GAPS" : "COLLECTIBLES";
                var (wx, wy) = (e.WorldX / 16.0, e.WorldY / 16.0);
                var (n, t) = near.GetValueOrDefault(category);
                near[category] = (n + (lines.Any(l => Distance(wx, wy, l) <= NearRail) ? 1 : 0), t + 1);
                var (cn, ct) = shuffled.GetValueOrDefault(category);
                shuffled[category] = (cn + (control.Any(l => Distance(wx, wy, l) <= NearRail) ? 1 : 0), ct + 1);
            }

            for (var i = 0; i < 2000; i++)
            {
                randomTotal++;
                if (lines.Any(l =>
                        Distance(rng.NextDouble() * grid.Width * 3, rng.NextDouble() * grid.Height * 3, l) <= NearRail))
                {
                    randomNear++;
                }
            }
        }

        Assert.Equal(11465, cells);
        Assert.Equal(527, railCells);
        Assert.Equal([66, 15, 25, 10, 58, 3, 19, 0, 1, 66, 66, 66, 66, 66], perLevel);

        // Grind gaps: 28 of 143 on a rail line, against ~0.4% for random points
        // and 11 of 143 for the shuffled sets; air and manual gaps stay off.
        Assert.Equal((28, 143), near["GRIND GAPS"]);
        Assert.Equal((1, 158), near["AIR GAPS"]);
        Assert.Equal((0, 28), near["MANUAL GAPS"]);
        Assert.Equal((11, 143), shuffled["GRIND GAPS"]);
        Assert.InRange(randomNear / (double)randomTotal, 0.001, 0.01);
    }

    /// <summary>The Hangar's rails ship as bars beside the surface, on by default.</summary>
    [CorpusFact]
    public void TheHangarExportsItsRailsBesideAnUnchangedSurface()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");
        var carve = GbaLevelCarver.Carve(rom);
        var record = carve[0].Data;
        var offset = GbaLevelCarver.FindRecordOffset(rom, record);

        var hangar = Convert(rom, record, offset, null);
        Assert.Equal(14739, GbaLevels.SurfaceTriangles(hangar));

        var group = GbaLevels.Group(hangar, GbaRailGeometryWriter.GroupId);
        Assert.True(group.DefaultEnabled);
        Assert.True(group.IsEnabled);
        Assert.Equal("Rails (66 cells)", group.Label);

        // Twelve triangles per bar, four bars per placement.
        var table = GbaRailTable.Read(rom);
        var grid = GbaCollisionSurface.TryLoad(rom, offset)!;
        var placements = 0;
        for (var y = 0; y < grid.Height; y++)
        {
            for (var x = 0; x < grid.Width; x++)
            {
                placements += GbaRailTable.PlacementsInCell(rom, table, grid, x, y).Count;
            }
        }

        Assert.Equal(placements * 4 * 12, GbaLevels.RailTriangles(hangar));

        // The override turns the group off without removing the geometry.
        var off = Convert(rom, record, offset,
            new Dictionary<string, bool> { [GbaRailGeometryWriter.GroupId] = false });
        Assert.False(GbaLevels.Group(off, GbaRailGeometryWriter.GroupId).IsEnabled);
        Assert.Equal(GbaLevels.RailTriangles(hangar), GbaLevels.RailTriangles(off));

        // Every rail point sits at or above the surface under it: the Hangar's
        // wall pipes hang up to 9.9 units over the floor, nothing hangs higher.
        foreach (var (x, y) in Enumerable.Range(0, grid.Width * grid.Height)
                     .Select(i => (i % grid.Width, i / grid.Width)))
        {
            var shape = grid.CellAt(x, y).Shape;
            foreach (var p in GbaRailTable.PlacementsInCell(rom, table, grid, x, y))
            {
                var (t0, t1) = p.ParameterRange()!.Value;
                foreach (var t in new[] { t0, t1 })
                {
                    var (a, b, h) = p.PointAt(t);
                    var (u, v) = GbaCollisionSurface.InverseShapeTransform(shape, a, b);
                    var ground = grid.HeightAt(rom, x, y, u, v);
                    Assert.InRange((h - ground) / 4096.0, -0.5, 10.0);
                }
            }
        }
    }

    private static ModelDocument Convert(byte[] rom, byte[] record, int offset,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        var native = new GbaLevelNativeSource(record, rom, offset, "Hangar", "");
        var document = ModelDocument.CreateNative("Hangar", ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(document, native, overrides);
        return document;
    }

    private static (double X0, double Y0, double X1, double Y1) WorldLine(GbaRailTable.Placement p, int shape, int cx,
        int cy)
    {
        var (t0, t1) = p.ParameterRange()!.Value;
        var (a0, b0, _) = p.PointAt(t0);
        var (a1, b1, _) = p.PointAt(t1);
        var (u0, v0) = GbaCollisionSurface.InverseShapeTransform(shape, a0, b0);
        var (u1, v1) = GbaCollisionSurface.InverseShapeTransform(shape, a1, b1);
        return (cx * 3.0 + u0 / 4096.0, cy * 3.0 + v0 / 4096.0, cx * 3.0 + u1 / 4096.0, cy * 3.0 + v1 / 4096.0);
    }

    private static double Distance(double x, double y, (double X0, double Y0, double X1, double Y1) s)
    {
        var dx = s.X1 - s.X0;
        var dy = s.Y1 - s.Y0;
        var len2 = dx * dx + dy * dy;
        var t = len2 < 1e-12 ? 0 : Math.Clamp(((x - s.X0) * dx + (y - s.Y0) * dy) / len2, 0, 1);
        var px = s.X0 + t * dx;
        var py = s.Y0 + t * dy;
        return Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
    }
}