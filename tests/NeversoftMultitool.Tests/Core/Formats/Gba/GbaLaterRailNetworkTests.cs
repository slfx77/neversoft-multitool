using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the rail system THPS3 through Sk8land share: cell lists into a node
///     pool that closes exactly, 48-byte rails whose handler pairs say what they
///     are, and geometry that satisfies each pair's own invariant.
/// </summary>
public sealed class GbaLaterRailNetworkTests(TestPaths paths)
{
    public static TheoryData<string, string, int, int> Carts => new()
    {
        { "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "AT3E", 9, 2270 },
        { "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "AT6E", 8, 2139 },
        { "Tony Hawk's Underground (2003-10-27, GBA - Final)", "BTOE", 10, 2501 },
        { "Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "B2TE", 7, 2427 },
        { "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "BH9E", 12, 2772 }
    };

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    private static IEnumerable<(IGbaCollisionGrid Grid, GbaLaterRailNetwork.Network Network)> Networks(byte[] rom)
    {
        foreach (var level in GbaLaterLevelArt.FindLevels(rom))
        {
            var grid = GbaLaterCollisionSurface.TryLoad(rom, level);
            if (grid != null && GbaLaterRailNetwork.Read(rom, grid) is { } network)
            {
                yield return (grid, network);
            }
        }

        foreach (var level in GbaThps3LevelArt.FindLevels(rom))
        {
            var grid = GbaThps3CollisionSurface.TryLoad(rom, level);
            if (grid != null && GbaLaterRailNetwork.Read(rom, grid) is { } network)
            {
                yield return (grid, network);
            }
        }
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void EveryLevelsRailsCloseAndSatisfyTheirHandlersInvariants(string build, string code, int levels, int rails)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var table = GbaLaterRailNetwork.TableFor(rom);
        Assert.NotNull(table);
        Assert.Equal(code, table.GameCode);

        var networks = Networks(rom).ToList();
        Assert.Equal(levels, networks.Count);

        var total = 0;
        var kinds = new Dictionary<GbaLaterRailNetwork.RailKind, int>();
        var linesWithMidpoint = 0;
        var lines = 0;
        var arcsWithCorner = 0;
        var arcs = 0;
        var endpointsInGrid = 0;
        var endpoints = 0;
        var endpointCellLists = 0;
        foreach (var (grid, network) in networks)
        {
            // The node pool closes: the highest node any cell starts from is the
            // last node walked, and every listed rail was read.
            var maxStart = -1;
            for (var y = 0; y < grid.Height; y++)
            {
                for (var x = 0; x < grid.Width; x++)
                {
                    var index = grid switch
                    {
                        GbaLaterCollisionSurface.Grid later => later.RailListIndexAt(x, y),
                        GbaThps3CollisionSurface.Grid thps3 => thps3.CellAt(x, y).Detail,
                        _ => GbaLaterRailNetwork.NoRails
                    };
                    if (index != GbaLaterRailNetwork.NoRails)
                    {
                        maxStart = Math.Max(maxStart, index);
                    }
                }
            }

            Assert.True(network.NodeCount >= maxStart + 1, "every start node is inside the walked pool");
            total += network.Rails.Count;

            for (var railIndex = 0; railIndex < network.Rails.Count; railIndex++)
            {
                var rail = network.Rails[railIndex];
                kinds[rail.Kind] = kinds.GetValueOrDefault(rail.Kind) + 1;
                Assert.NotEqual(GbaLaterRailNetwork.RailKind.Unknown, rail.Kind);
                Assert.True((rail.SnapHandler & 1) == 1 && (rail.TangentHandler & 1) == 1, "THUMB handler pointers");

                foreach (var p in new[] { rail.P0, rail.P1 })
                {
                    endpoints++;
                    var cx = p.X / GbaLaterRailNetwork.CellSpan;
                    var cy = p.Y / GbaLaterRailNetwork.CellSpan;
                    if (p.X < 0 || p.Y < 0 || cx >= grid.Width || cy >= grid.Height)
                    {
                        continue;
                    }

                    endpointsInGrid++;
                    // The cell an endpoint sits in lists the rail - the axes are the grid's.
                    if (network.RailsAt(cx, cy).Contains(railIndex))
                    {
                        endpointCellLists++;
                    }
                }

                switch (rail.Kind)
                {
                    case GbaLaterRailNetwork.RailKind.Line:
                        lines++;
                        if (rail.HasMidpoint)
                        {
                            linesWithMidpoint++;
                        }

                        break;
                    case GbaLaterRailNetwork.RailKind.Arc:
                        arcs++;
                        if (rail.HasCornerCentre)
                        {
                            arcsWithCorner++;
                        }

                        break;
                }
            }
        }

        Assert.Equal(rails, total);
        Assert.True(lines > 0 && arcs > 0);
        Assert.InRange(linesWithMidpoint / (double)lines, 0.98, 1.0);
        Assert.InRange(arcsWithCorner / (double)arcs, 0.84, 1.0);
        Assert.InRange(endpointsInGrid / (double)endpoints, 0.99, 1.0);
        Assert.InRange(endpointCellLists / (double)endpointsInGrid, 0.95, 1.0);
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void TheFirstLevelExportsItsRailsBesideAnUnchangedSurface(string build, string code, int levels, int rails)
    {
        _ = (code, levels, rails);
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var carve = GbaLevelCarver.Carve(rom);
        var record = carve[0].Data;
        var offset = GbaLevelCarver.FindRecordOffset(rom, record);

        var plain = Convert(rom, record, offset,
            new Dictionary<string, bool> { [GbaRailGeometryWriter.GroupId] = false });
        var withRails = Convert(rom, record, offset, null);

        Assert.Equal(GbaLevels.SurfaceTriangles(plain), GbaLevels.SurfaceTriangles(withRails));
        Assert.True(GbaLevels.RailTriangles(withRails) > 0);
        Assert.Equal(GbaLevels.RailTriangles(plain), GbaLevels.RailTriangles(withRails));

        var group = GbaLevels.Group(withRails, GbaRailGeometryWriter.GroupId);
        Assert.True(group.DefaultEnabled);
        Assert.True(group.IsEnabled);
        Assert.False(GbaLevels.Group(plain, GbaRailGeometryWriter.GroupId).IsEnabled);
        Assert.StartsWith("Rails (", group.Label, StringComparison.Ordinal);
    }

    private static ModelDocument Convert(byte[] rom, byte[] record, int offset,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        var native = new GbaLevelNativeSource(record, rom, offset, "level", "");
        var document = ModelDocument.CreateNative("level", ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(document, native, overrides);
        return document;
    }
}