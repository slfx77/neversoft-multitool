// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Small packaged scenes, whose tree of meshes says where each mesh stands.</summary>
public sealed class Ps2SmallSceneTreeTests(TestPaths paths)
{
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Project8 = "Tony Hawk's Project 8 (2006-9-22, PS2 - Final)";
    private const string ProvingGround = "Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)";

    /// <summary>American Wasteland took the sky of its park editor over from Underground 2, which keeps it in a loose file.</summary>
    [Fact]
    public void TheSkyOfTheParkEditorStandsWhereItStoodInUnderground2()
    {
        var older = paths.FindSampleFile(Underground2, "sk5ed_sky.geom.ps2");
        var newer = paths.FindSampleFile(Wasteland, "cap_shell1_sky.pak.ps2");
        Assert.SkipWhen(older is null || newer is null, "The games are not available");

        Assert.Equal(Bounds(Ps2GeomFile.Parse(File.ReadAllBytes(older))), Bounds(Assert.Single(Scenes(newer)).Scene));
    }

    /// <summary>The tree keeps the box of each mesh in the game's unit: metres in Proving Ground, inches before it.</summary>
    [Theory]
    [InlineData(ProvingGround, "testlevel_sky.pak.ps2", 0.0254f)]
    [InlineData(ProvingGround, "a_harbor_sky.pak.ps2", 0.0254f)]
    [InlineData(Wasteland, "cap_shell1_sky.pak.ps2", 1f)]
    // Wasteland's default dome made 8.6 times larger: 663,614 inches across at its widest.
    [InlineData(Project8, "default_sky.pak.ps2", 1f)]
    public void MeshesFillTheirBoxes(string build, string name, float inch)
    {
        var path = paths.FindSampleFile(build, name);
        Assert.SkipWhen(path is null, "The game is not available");

        var (_, scene) = Assert.Single(Scenes(path));

        Assert.Equal(inch, scene.Inch);
        var (least, most) = Bounds(scene);
        var boxes = scene.MdlPreamble!.Records.Values.Where(static record => record.IsLeaf).ToArray();
        var size = boxes.Select(static box => box.Centre + box.Size).Aggregate(Vector3.Max)
                   - boxes.Select(static box => box.Centre - box.Size).Aggregate(Vector3.Min);
        Assert.InRange((most - least).Length() / size.Length(), 0.99f, 1.01f);
    }

    [CorpusTheory]
    [InlineData(Wasteland, 1295, 1295)]
    [InlineData(Project8, 685, 685)]
    [InlineData(ProvingGround, 180, 180)]
    public void SmallScenesReadWholeFromTheirTrees(string build, int scenes, int whole)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        Assert.SkipWhen(!Directory.Exists(root), "The game is not available");

        var trees = Directory.EnumerateFiles(root, "*.pak.ps2", SearchOption.AllDirectories)
            .SelectMany(path => Scenes(path).Select(entry => (Path: path, entry.Data, entry.Scene)))
            .Where(entry => !Ps2LevelMdlParser.IsLevelMdl(entry.Scene.MdlPreamble))
            .Select(entry => (entry.Path, Tree: Ps2LevelMdlParser.TryParseTree(entry.Data, entry.Scene.MdlPreamble, null))).ToArray();
        var broken = trees.Where(static entry => entry.Tree is null).Select(entry => Path.GetRelativePath(root, entry.Path)).ToArray();

        Assert.Equal(scenes, trees.Length);
        Assert.True(scenes - whole == broken.Length, "Not whole: " + string.Join(", ", broken));
    }

    private static IEnumerable<(byte[] Data, Ps2GeomScene Scene)> Scenes(string path)
    {
        var file = File.ReadAllBytes(path);
        foreach (var (type, entry) in PakArchive.GetTypedEntries(file))
        {
            if (type is not (Ps2WorldzoneDetection.WorldzoneMdlTypeHash or Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash)
                || entry.Size <= 0 || entry.Offset + entry.Size > file.Length)
            {
                continue;
            }

            var data = file.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
            if (Ps2GeomFile.ParsePakMdl(data) is { MdlPreamble: not null } scene)
            {
                yield return (data, scene);
            }
        }
    }

    private static (Vector3 Least, Vector3 Most) Bounds(Ps2GeomScene scene)
    {
        var corners = scene.Leaves.SelectMany(leaf => leaf.Vertices).Select(vertex => vertex.Position).ToArray();
        return (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
    }
}
