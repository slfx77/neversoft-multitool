// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using static NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The parts of a level that its nodes place, hide or leave to a script.</summary>
public sealed class LevelPartsTests(TestPaths paths)
{
    private const string Nodes = """
        shared = { Class = LevelGeometry CreatedAtStart }
        NodeArray = [
        { Name = Street shared }
        { Name = Banner Class = LevelGeometry }
        { Name = Party Class = LevelGeometry CreatedAtStart AbsentInNetGames }
        { Name = Hider Class = LevelGeometry CreatedAtStart Occluder }
        { Name = Car Class = LevelObject CreatedAtStart Pos = (10,0,5) Angles = (0,1.5707964,0) }
        { Name = Bin Class = LevelObject CreatedAtStart Position = (10,0,5) }
        { Name = Dog Class = Pedestrian Pos = (99,0,0) }
        { Name = NightOn_01_AU_CG_GlobeLamp_01 Class = LevelGeometry }
        { Name = Proset3_01 Class = LevelGeometry }
        ]
        """;

    private static readonly string[] Stored =
        ["Street", "Banner", "Party", "Hider", "Car", "Bin", "Dog", "NightOn_01_AU_CG_GlobeLamp_01", "Proset3_01", "Cloud"];

    [Fact]
    public void ShowsWhatIsThereWhenTheLevelStarts()
    {
        var (level, document) = Place(false);

        Assert.Equal(["Street", "Party", "Car", "Bin", "Dog", "Cloud"], Names(level));
        Assert.Equal([LevelNodes.NightId, LevelNodes.ProSetIdPrefix + "3", LevelNodes.ScriptedPartsId],
            document.VisibilityGroups.Select(static group => group.Id));
        Assert.All(document.VisibilityGroups, static group => Assert.False(group.DefaultEnabled || group.IsEnabled));
    }

    [Fact]
    public void PutsMovablePartsAtTheirNodes()
    {
        var (level, _) = Place(false);

        // The corner one unit to the right of the part's origin. A quarter turn points it away from the viewer.
        AssertCorner(new Vector3(10, 0, 4), level, "Car");
        // The older field has the depth the other way round.
        AssertCorner(new Vector3(11, 0, -5), level, "Bin");
        AssertCorner(new Vector3(1, 0, 0), level, "Street");
        AssertCorner(new Vector3(1, 0, 0), level, "Dog");
    }

    [Fact]
    public void ASwitchShowsItsPartsOnly()
    {
        var (level, document) = Place(false, LevelNodes.ProSetIdPrefix + "3");

        Assert.Equal(["Street", "Party", "Car", "Bin", "Dog", "Proset3_01", "Cloud"], Names(level));
        Assert.Equal("Pro set 3", Assert.Single(document.VisibilityGroups, static group => group.IsEnabled).Label);
    }

    [Fact]
    public void NetworkGamesLeaveOutWhatTheirNodesSay() =>
        Assert.Equal(["Street", "Car", "Bin", "Dog", "Cloud"], Names(Place(true).Level));

    [Theory]
    [InlineData("Tony Hawk's Underground (2003-10-2, PS2 - Final)", "NJ.geom.ps2")]
    [InlineData("Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", "au.geom.ps2")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "Alc.geom.ps2")]
    public void EveryGamesLevelsHaveNodes(string build, string name)
    {
        var path = paths.FindSampleFiles(build, name).FirstOrDefault(static file =>
            File.Exists(Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileName(file).Split('.')[0] + ".qb")));
        Assert.SkipWhen(path is null, "The game is not available");
        var stored = Ps2GeomFile.Parse(File.ReadAllBytes(path));
        var document = Document();

        var nodes = LevelNodes.TryRead(new FileSystemAssetSource(path), null, TestContext.Current.CancellationToken);
        var level = LevelParts.Place(nodes!, stored, document);

        Assert.Contains(document.VisibilityGroups, static group => group.Id == LevelNodes.ScriptedPartsId);
        Assert.InRange(level.Leaves.Count, stored.Leaves.Count / 2, stored.Leaves.Count - 1);
        Assert.Contains(level.Leaves, leaf => !stored.Leaves.Contains(leaf));
    }

    private static (Ps2GeomScene Level, ModelDocument Document) Place(bool isNetworkLevel, params string[] switches)
    {
        var scene = new Ps2GeomScene
        {
            Leaves = [.. Stored.Select(static name => new Ps2GeomLeaf { Checksum = HashLower(name), Vertices = Triangle() })]
        };
        var document = Document();
        var nodes = LevelNodes.Read(QbSource.Read(Nodes), "test", isNetworkLevel, switches.ToDictionary(static id => id, static _ => true));
        return (LevelParts.Place(nodes!, scene, document), document);
    }

    private static ModelDocument Document() => new() { Name = "level", SourceKind = ModelSourceKind.Ps2Geom };

    private static IEnumerable<string> Names(Ps2GeomScene level) =>
        level.Leaves.Select(static leaf => Stored.Single(name => HashLower(name) == leaf.Checksum));

    private static void AssertCorner(Vector3 expected, Ps2GeomScene level, string name)
    {
        var corner = level.Leaves.Single(leaf => leaf.Checksum == HashLower(name)).Vertices[1].Position;
        Assert.True(Vector3.Distance(expected, corner) < 1e-4f, $"{name} is at {corner}");
    }

    private static Ps2Vertex[] Triangle() => [Corner(Vector3.Zero), Corner(Vector3.UnitX), Corner(Vector3.UnitY)];

    private static Ps2Vertex Corner(Vector3 position) =>
        new(position, Vector3.UnitZ, 128, 128, 128, 128, 0, 0, true, true, true, false);
}
