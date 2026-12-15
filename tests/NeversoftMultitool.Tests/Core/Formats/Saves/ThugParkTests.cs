// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using static NeversoftMultitool.Tests.Core.Formats.Saves.SaveBuilder;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>Parks of the PlayStation 2 games' editors, built here and read from the games' own discs.</summary>
public sealed class ThugParkTests(TestPaths paths)
{
    /// <summary>Every field of a later map is read from its place.</summary>
    [Fact]
    public void ALaterMapDecodes()
    {
        var map = ThugParkMap.Read(Map());

        Assert.Equal((20004, 3, 17, 18, 24, 26), (map.Version, map.Theme, map.X, map.Z, map.Width, map.Length));
        Assert.Equal("Test Park", map.Name);
        Assert.Equal(8, map.MaximumPlayers);
        Assert.Equal(Key("noon"), map.TimeOfDayScript);
        Assert.Equal(-2, map.FloorHeight(5, 7));
        Assert.Equal(-2, map.Floor.Sum(static height => height));
        Assert.Equal([new ThugParkPiece(700, 20, 2, 30, 1), new ThugParkPiece(12, 21, -4, 31, 3)], map.Pieces);
        var gap = Assert.Single(map.Gaps);
        Assert.Equal(("Over it", 500, 0x80u), (gap.Text, gap.Score, gap.CancelFlags!.Value));
        Assert.Equal(new ThugParkGapEnd(20, 1, 30, 1, 1, 2), gap.First);
        Assert.Equal(new ThugParkGapEnd(24, 0, 33, 2, 3, 4), gap.Second);
    }

    /// <summary>A damaged map, a wrong stated size, another version and another length are all refused.</summary>
    [Fact]
    public void AMapThatDoesNotMatchItselfIsRefused()
    {
        var damaged = Map();
        damaged[^1] ^= 1;
        var size = Map();
        size[4]++;
        Sign(size);
        var version = Map();
        version[6]--;
        Sign(version);

        Assert.Throws<InvalidDataException>(() => ThugParkMap.Read(damaged));
        Assert.Throws<InvalidDataException>(() => ThugParkMap.Read(size));
        Assert.Throws<InvalidDataException>(() => ThugParkMap.Read(version));
        Assert.Throws<InvalidDataException>(() => ThugParkMap.Read(Map().AsSpan(0, 14996)));
    }

    /// <summary>A park's rails and goals are read beside its map.</summary>
    [Fact]
    public void RailsAndGoalsDecode()
    {
        byte[] position = [.. BitConverter.GetBytes(1f), .. BitConverter.GetBytes(2f), .. BitConverter.GetBytes(3f)];
        byte[] flag = [13, 0, 0, 0, 0, .. Word(Key("HasPost"))];
        var rail = Struct(List("Points", Struct(Field(6, "Pos", position), flag), Struct(Field(6, "Pos", position))));
        var goal = Struct(Field(3, "view_goals_text", "Race\0"u8.ToArray()), Field(13, "goal_type", Word(Key("skate"))),
            Field(14, "time_limit", 15), List("node_positions", Struct(Field(6, "Pos", position), Field(19, "height"),
                Field(2, "angle", BitConverter.GetBytes(1.5f)))));
        var data = Struct(MapField(Map()), Field(10, "Park_editor_goals", Struct(List("Goals", goal))), List("CreatedRails", rail));

        var park = ThugPark.TryRead(QbStructBuffer.Parse(data))!;

        Assert.Equal("Test Park", park.Map.Name);
        Assert.Equal([new ThugParkRailPoint(new Vector3(1, 2, 3), true), new ThugParkRailPoint(new Vector3(1, 2, 3), false)],
            Assert.Single(park.Rails));
        var read = Assert.Single(park.Goals);
        Assert.Equal(("Race", Key("skate"), "", 15), (read.Title, read.Type, read.Description, read.TimeLimit!.Value));
        Assert.Equal(new ThugParkGoalPlace(new Vector3(1, 2, 3), 0, 1.5f), Assert.Single(read.Places));
        Assert.Null(ThugPark.TryRead([]));
    }

    /// <summary>
    ///     The ready-made parks on each disc decode with the game's own tables: the stated size and checksum match, the
    ///     pieces are in the game's piece list, and they stand inside the park. Underground's eleven are its own nine and
    ///     two left over from THPS4; its other leftovers have versions no game loads.
    /// </summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4", "Scripts", 25, 3975, 157, 0, 0)]
    [InlineData("Tony Hawk's Underground (2003-10-2, PS2 - Final)", "SKATE5", "Scripts/game", 11, 1548, 74, 111, 48)]
    [InlineData("Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", "DATAP", "scripts/game", 25, 3819, 142, 291, 92)]
    [InlineData("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "DATAP", "pak/qb.pak/scripts/game/misc", 9, 1412, 30, 34, 0)]
    public void EveryReadyMadeParkDecodes(string build, string folder, string scriptFolder, int parks, int pieces, int gaps,
        int rails, int goals)
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), folder);
        Assert.SkipUnless(Directory.Exists(data), $"{build} is unavailable.");
        var scripts = NeversoftSaveScripts.Find(Path.Combine(data, scriptFolder), TestContext.Current.CancellationToken)[0];

        var read = Directory.EnumerateFiles(Path.Combine(data, "CustomParks"), "custom*.prk")
            .Select(file => (File: Path.GetFileName(file), Park: TryRead(file, scripts.Names)))
            .Where(static entry => entry.Park is not null).ToArray();

        foreach (var (file, park) in read)
        {
            var map = park!.Map;
            Assert.All(map.Pieces, piece =>
            {
                Assert.True(scripts.Pieces.Count == 0 || scripts.PieceName(piece.Index) is not null, $"{file}: piece {piece.Index}");
                Assert.InRange(piece.X, map.X, map.X + map.Width - 1);
                Assert.InRange(piece.Z, map.Z, map.Z + map.Length - 1);
            });
        }

        Assert.Equal((parks, pieces, gaps, rails, goals), (read.Length, read.Sum(static entry => entry.Park!.Map.Pieces.Count),
            read.Sum(static entry => entry.Park!.Map.Gaps.Count), read.Sum(static entry => entry.Park!.Rails.Count),
            read.Sum(static entry => entry.Park!.Goals.Count)));
    }

    private static byte[] List(string name, params byte[][] structs) =>
        Field(12, name, [10, .. BitConverter.GetBytes((ushort)structs.Length), .. structs.SelectMany(static item => item)]);

    private static ThugPark? TryRead(string file, QbStructNameTables names)
    {
        try
        {
            return ThugPark.ReadFile(File.ReadAllBytes(file), names);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
