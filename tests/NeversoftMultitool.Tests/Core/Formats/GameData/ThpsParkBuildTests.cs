// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.GameData;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The retail park builder: its floor, light and placement rules, and every park the retail games ship.</summary>
public sealed class ThpsParkBuildTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
    private const string Thps4 = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";
    private const int Single = 10;
    private const int Double = 11;
    private const int Quad = 12;

    private static readonly ThpsParkFloorSet TestFloor = new([Single, Single, Single, Single, Single],
        [Double, Double, Double, Double, Double], [Quad, Quad, Quad, Quad, Quad]);

    /// <summary>The retail editors choose the same floor pieces: theme-zero models 0x15/0x24, 0x17/0x2B and 0x76/0x2A.</summary>
    [Theory]
    [InlineData(Thps2)]
    [InlineData(Thps3)]
    [InlineData(Thps4)]
    public void RetailFloorPiecesAreReadFromTheThemeCode(string build)
    {
        var kit = Load(build);
        Assert.Equal([0x15, 0x24, 0x24, 0x24, 0x24], kit.Floor.Single);
        Assert.Equal([0x17, 0x2B, 0x2B, 0x2B, 0x2B], kit.Floor.Double);
        Assert.Equal([0x76, 0x2A, 0x2A, 0x2A, 0x2A], kit.Floor.Quad);
    }

    /// <summary>THPS2's light table gives its first theme's smallest park four lights over the quarter points.</summary>
    [Fact]
    public void RetailLightTableIsReadOnce()
    {
        var set = Load(Thps2).Lighting.For(0, 0);
        Assert.Equal((30, 0x12C000, 11), (set.Mix, set.Intensity, set.FallOff));
        Assert.Equal([(4, 4), (12, 4), (4, 12), (12, 12)], set.Cells);
    }

    /// <summary>The intensity and colour tables are built with the editor's truncating divisions.</summary>
    [Fact]
    public void LightTablesFollowTheEditorsArithmetic()
    {
        var field = ThpsParkLighting.Build(new ThpsParkLightSet(30, 0x12C000, 11, [(8, 8)]), 16, 16);
        Assert.Equal((0, 255), (field.Intensity[0], field.Intensity[1023]));
        Assert.Equal((89, 128, 166), (field.Colour[0], field.Colour[128], field.Colour[255]));
        Assert.Equal(field.Colour[255], field.At(0, 0));
        Assert.True(field.At(5000, 5000) < field.At(100, 100));
    }

    /// <summary>
    ///     Open ground becomes 2-by-2 pieces at even cells, then 1-by-2 pieces east to west before north to south, and a
    ///     lone cell keeps its 1-by-1 piece.
    /// </summary>
    [Fact]
    public void FloorMergesQuadsThenPairs()
    {
        var grid = new ThpsParkGrid(3, 3);
        var ground = ThpsParkLayout.BuildFloor(Used(grid, 1), [], TestFloor);

        Assert.Equal((Quad, 0), (ground.Model(0, 0, 0), ground.Rotation(0, 0, 0)));
        Assert.Equal((Double, 3), (ground.Model(2, 0, 0), ground.Rotation(2, 0, 0)));
        Assert.Equal((Double, 0), (ground.Model(0, 2, 0), ground.Rotation(0, 2, 0)));
        Assert.Equal(Single, ground.Model(2, 2, 0));
        Assert.Equal(-1, ground.Model(2, 1, 0));
        Assert.Equal(-1, ground.Model(0, 0, 1));
    }

    /// <summary>A piece that clears its slot takes the floor out from under its whole turned footprint.</summary>
    [Fact]
    public void PiecesClearTheFloorUnderTheirFootprint()
    {
        // Two cells along X and one along Z, turned a quarter: one cell along X and two along Z.
        var source = new ThpsParkSourceModel(new PsxV4Bounds(340, -340, 0, -170, 170, -170), 2, 1, 1, 0x02);
        var grid = Used(new ThpsParkGrid(4, 4), 1);
        grid.Set(1, 1, 0, 0, 1);
        var ground = ThpsParkLayout.BuildFloor(grid, [source], TestFloor);

        Assert.Equal(-1, ground.Model(1, 1, 0));
        Assert.Equal(-1, ground.Model(1, 2, 0));
        Assert.Equal(Quad, ground.Model(2, 0, 0));
        Assert.Equal((Double, 3), (ground.Model(0, 1, 0), ground.Rotation(0, 1, 0)));
        var placement = ThpsParkLayout.Place(grid, [source], TestFloor)[0];
        Assert.Equal((((1 - 2) * 340) + 170, ((2 - 1) * 340) - 340), (placement.X, placement.Z));
    }

    /// <summary>
    ///     Every park the retail games ship builds into a model the converter reads, with every piece resolved and one
    ///     object per drawn piece, floor piece and shell object.
    /// </summary>
    [Theory]
    [InlineData(Thps2)]
    [InlineData(Thps3)]
    [InlineData(Thps4)]
    public void ShippedParksBuild(string build)
    {
        var kit = Load(build);
        Assert.Equal(50, kit.Parks.Count);
        foreach (var shipped in kit.Parks)
        {
            var built = kit.Compose(kit.Read(shipped.Path));
            Assert.Equal(0, built.Unresolved);
            var model = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(built.Model));
            Assert.Equal(built.Pieces + built.Floor + built.ShellObjects, model.Objects.Count);
            Assert.Equal(256, model.GouraudPalette!.Length);
        }
    }

    private static ThpsParkGrid Used(ThpsParkGrid grid, int slots)
    {
        for (var j = 0; j < grid.Height; j++)
        {
            for (var i = 0; i < grid.Width; i++)
            {
                grid.SetUsedSlots(i, j, slots);
            }
        }

        return grid;
    }

    private ThpsParkKit Load(string build)
    {
        var root = paths.SampleBuildsDir is { } builds ? Path.Combine(builds, paths.ResolveBuildName(build)) : null;
        Assert.SkipWhen(root is null || !Directory.Exists(root), $"{build} is unavailable.");
        return ThpsParkKit.Load(root!, TestContext.Current.CancellationToken);
    }
}
