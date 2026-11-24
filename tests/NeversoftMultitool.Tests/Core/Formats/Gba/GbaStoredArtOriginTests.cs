using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the GBA games' authored art origins — the fields that give their
///     collision meshes exact registration — and the in-canvas control that
///     separates a stored origin from a centred guess.
/// </summary>
public sealed class GbaStoredArtOriginTests(TestPaths paths)
{
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)";
    private const string Thps4 = "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)";

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    [CorpusFact]
    public void Thps3StoresAnOriginPerLevelAndLevelEightBorrowsFoundrys()
    {
        var rom = Load(Thps3);
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var levels = GbaThps3LevelArt.FindLevels(rom);
        Assert.Equal(9, levels.Count);
        Assert.Equal(
            [
                (768.0, 1000.0), (2400.0, 856.0), (1727.0, 152.0), (1775.0, 320.0), (2016.0, 0.0),
                (1776.0, 1000.0), (2560.0, 999.0), (767.0, 999.0), (768.0, 1000.0)
            ],
            levels.Select(l => GbaLevelArtProjection.TryReadThps3Origin(rom, l)!.Value));

        var table = levels[0].LevelRecordOffset + levels.Count * GbaThps3LevelArt.LevelRecordStride;
        rom.AsSpan(table + GbaLevelArtProjection.Thps3OriginRecordStride, sizeof(uint)).Clear();
        Assert.Null(GbaLevelArtProjection.TryReadThps3Origin(rom, levels[1]));
    }

    [CorpusFact]
    public void Thps4StoresItsOriginsPerSlotAndSharesSixWithThps3()
    {
        var rom4 = Load(Thps4);
        var rom3 = Load(Thps3);
        Assert.SkipWhen(rom4 == null || rom3 == null, "THPS3/THPS4 GBA ROM samples not available");

        var origins4 = GbaLaterLevelArt.FindLevels(rom4)
            .Select(l => GbaLevelArtProjection.TryReadThps4Origin(rom4, l))
            .ToList();
        Assert.Equal(8, origins4.Count);
        Assert.All(origins4, o => Assert.NotNull(o));

        // Five of THPS3's levels (Rio through The Zone) were ported wholesale,
        // origins included; THPS4's next slot is its own (2592, 999).
        var origins3 = GbaThps3LevelArt.FindLevels(rom3)
            .Select(l => GbaLevelArtProjection.TryReadThps3Origin(rom3, l)!.Value)
            .ToList();
        foreach (var index in Enumerable.Range(2, 5))
        {
            Assert.Contains(origins3[index], origins4.Select(o => o!.Value));
        }

        Assert.Contains((2592.0, 999.0), origins4.Select(o => o!.Value));
    }

    [CorpusFact]
    public void UndergroundReadsWholePixelOriginsFromTheTenArtworkParents()
    {
        var rom = Load("Tony Hawk's Underground (2003-10-27, GBA - Final)");
        Assert.SkipWhen(rom is null, "THUG GBA ROM sample not available");
        var levels = GbaLaterLevelArt.FindLevels(rom);
        (double X, double Y)[] expected =
        [
            (1920, 288), (1280, 360), (1920, 1000), (1920, 424), (1504, 280),
            (1392, 288), (1920, 248), (1536, 488), (1616, 360), (1280, 505)
        ];
        Assert.Equal(expected, levels.Select(l => GbaLevelArtProjection.ReadStoredOrigin(rom, l.LevelRecordOffset, null, l)!.Value));
        var level = levels[0];
        Assert.Null(GbaLevelArtProjection.TryReadLaterOrigin(rom, level with { LevelRecordOffset = level.LevelRecordOffset + 4 }));
        Assert.Null(GbaLevelArtProjection.TryReadLaterOrigin(rom, level with { ArtRecordOffset = level.ArtRecordOffset + 4 }));
        Assert.Null(GbaLevelArtProjection.TryReadLaterOrigin(rom.AsSpan(0, level.LevelRecordOffset + 4), level));
        Assert.Null(GbaLevelArtProjection.TryReadThps4Origin(rom, level));
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 1920, 1920, 1920, 1920, 2736, 1920, 1920)]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", 1200, 1920, 1920, 1920, 1920, 1920,
        1920, 1920, 2880, 2400, 1920, 2400)]
    public void LaterGbaOriginsFollowTheOriginalParentInArtworkOrder(string build, params int[] xOrigins)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
        var levels = GbaLaterLevelArt.FindLevels(rom);
        Assert.Equal(xOrigins.Select(x => ((double)x, 1000.0)),
            levels.Select(l => GbaLevelArtProjection.ReadStoredOrigin(rom, l.LevelRecordOffset, null, l)!.Value));

        var first = levels[0];
        rom[0xAC] = 0;
        Assert.Null(GbaLevelArtProjection.ReadStoredOrigin(rom, first.LevelRecordOffset, null, first));
    }

    /// <summary>
    ///     The control: projected through its stored origin, THPS3's first level's
    ///     live collision lands inside its canvas; through (0, 0) it does not.
    /// </summary>
    [CorpusFact]
    public void TheStoredOriginPutsThps3CollisionInsideItsCanvasAndAGuessDoesNot()
    {
        var rom = Load(Thps3);
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var level = GbaThps3LevelArt.FindLevels(rom)[0];
        var grid = GbaThps3CollisionSurface.TryLoad(rom, level);
        Assert.NotNull(grid);
        var stored = GbaLevelArtProjection.TryReadThps3Origin(rom, level)!.Value;

        Assert.InRange(InCanvas(rom, grid, level, stored), 0.96, 1.0);
        Assert.InRange(InCanvas(rom, grid, level, (0, 0)), 0.0, 0.90);
    }

    private static double InCanvas(
        byte[] rom, GbaThps3CollisionSurface.Grid grid, GbaThps3LevelArt.Thps3Level level, (double X, double Y) origin)
    {
        const int samples = 3;
        var inside = 0;
        var total = 0;
        for (var gy = 0; gy < grid.Height; gy++)
        {
            for (var gx = 0; gx < grid.Width; gx++)
            {
                var heights = grid.SampleCell(rom, gx, gy, samples);
                if (heights.Max() / 4096.0 > GbaCollisionRenderer.OutOfBoundsHeight)
                {
                    continue;
                }

                for (var j = 0; j < samples; j++)
                {
                    for (var i = 0; i < samples; i++)
                    {
                        var (wx, wy) = GbaLevelArtProjection.CellSamplePosition(gx, gy, i, j, samples - 1);
                        var (px, py) = GbaLevelArtProjection.Project(origin, wx, wy, heights[j * samples + i] / 4096.0);
                        total++;
                        if (px >= 0 && py >= 0 && px < level.PixelWidth && py < level.PixelHeight)
                        {
                            inside++;
                        }
                    }
                }
            }
        }

        return inside / (double)total;
    }
}
