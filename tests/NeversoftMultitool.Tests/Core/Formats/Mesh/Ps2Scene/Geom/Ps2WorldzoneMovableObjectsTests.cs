// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2WorldzoneMovableObjectsTests(TestPaths paths)
{
    private const string AmericanWasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string ProvingGround = "Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)";
    private const uint Door = 0x1234;
    private const uint Bush = 0x5678;

    [Fact]
    public void PlaceObjects_MovesOnlyTheObjectsWithEverythingThatHasAPlace()
    {
        var bounds = new Ps2WorldzoneNodeBounds(new Vector3(3, 0, 0), 5, new Vector3(3, 2, 1));
        var door = new Ps2GeomLeaf
        {
            Checksum = 1,
            LevelNode = new Ps2GeomSectorColour.Leaf(1, 0, new Ps2GeomSectorColour(Door, null, null))
            {
                Bounds = new Ps2WorldzoneLeafBounds(bounds, bounds)
            },
            Reflection = new Ps2WorldzoneReflectionInput(new[] { Vector3.UnitX }, 1, 1) { Center = new Vector3(3, 0, 0) },
            Vertices = [At(0, 0, 0), At(6, 2, 0)]
        };
        var wall = new Ps2GeomLeaf { Checksum = 2, Vertices = [At(7, 8, 9)] };
        var node = new Ps2WorldzonePlacedModels.PlacedNode(Door, new Vector3(100, 10, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), false, new Ps2WorldzoneNodeGates(true, 0, 0, false));

        var level = Ps2WorldzonePlacedModels.PlaceObjects(new Ps2GeomScene { Leaves = [door, wall] },
            new Ps2WorldzonePlacedModels.Placements([], new Dictionary<uint, Ps2WorldzonePlacedModels.PlacedNode> { [Door] = node },
                new Dictionary<uint, List<Ps2WorldzonePlacedModels.PlacedCopy>>()));

        Assert.Same(wall, level.Leaves[1]);
        var placed = level.Leaves[0];
        AssertNear(new Vector3(100, 10, 0), placed.Vertices[0].Position);
        AssertNear(new Vector3(100, 12, -6), placed.Vertices[1].Position);
        var moved = Assert.NotNull(placed.LevelNode?.Bounds).Leaf;
        AssertNear(new Vector3(100, 10, -3), moved.Center);
        AssertNear(new Vector3(1, 2, 3), moved.HalfExtents);
        Assert.Equal(5, moved.Radius);
        AssertNear(new Vector3(100, 10, -3), placed.Reflection!.Center);
        AssertNear(-Vector3.UnitZ, placed.Reflection.Normals.Span[0]);
    }

    [Fact]
    public void PlaceObjects_DrawsWhatIsCopiedOnlyWhereItsCopiesStand()
    {
        var bounds = new Ps2WorldzoneNodeBounds(new Vector3(1, 0, 0), 2, new Vector3(1, 2, 0));
        var bush = new Ps2GeomLeaf
        {
            Checksum = 1,
            LevelNode = new Ps2GeomSectorColour.Leaf(1, 0, new Ps2GeomSectorColour(Bush, null, null))
            {
                Bounds = new Ps2WorldzoneLeafBounds(bounds, bounds)
            },
            Vertices = [At(0, 0, 0), At(2, 2, 0)]
        };
        var wall = new Ps2GeomLeaf { Checksum = 2, Vertices = [At(7, 8, 9)] };
        Ps2WorldzonePlacedModels.PlacedCopy[] copies =
        [
            new(0x11, Matrix4x4.CreateTranslation(10, 0, 0)),
            new(0x12, Matrix4x4.CreateScale(1, 3, 1) * Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(20, 0, 0))
        ];

        var level = Ps2WorldzonePlacedModels.PlaceObjects(new Ps2GeomScene { Leaves = [bush, wall], Inch = 0.0254f },
            new Ps2WorldzonePlacedModels.Placements([], new Dictionary<uint, Ps2WorldzonePlacedModels.PlacedNode>(),
                new Dictionary<uint, List<Ps2WorldzonePlacedModels.PlacedCopy>> { [Bush] = [.. copies] }));

        Assert.Equal(0.0254f, level.Inch);
        Assert.Equal(new uint[] { 0x11, 0x12 }, level.Leaves.Take(2).Select(static leaf => leaf.ActivationChecksum));
        Assert.Same(wall, level.Leaves[2]);
        AssertNear(new Vector3(12, 2, 0), level.Leaves[0].Vertices[1].Position);
        AssertNear(new Vector3(20, 6, -2), level.Leaves[1].Vertices[1].Position);
        var grown = Assert.NotNull(level.Leaves[1].LevelNode?.Bounds).Leaf;
        AssertNear(new Vector3(20, 0, -1), grown.Center);
        AssertNear(new Vector3(0, 6, 1), grown.HalfExtents);
        Assert.Equal(6, grown.Radius, 4);
    }

    [CorpusTheory]
    [InlineData(AmericanWasteland, 528)]
    [InlineData(ProvingGround, 68)]
    public void EveryMovableObjectIsStoredAroundItsOwnOrigin(string build, int expected)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The games are not available");
        var zones = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), "DATAP/worlds/worldzones");
        Assert.SkipUnless(Directory.Exists(zones), $"{build} is not available");
        var found = 0;
        foreach (var path in Directory.EnumerateFiles(zones, "z_*.pak.ps2", SearchOption.AllDirectories))
        {
            if (path.Contains("_net.", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            var entries = PakArchive.GetTypedEntries(bytes);
            var objects = Ps2WorldzonePlacedModels.Read(bytes, entries, TestContext.Current.CancellationToken).Objects;
            foreach (var (type, entry) in entries)
            {
                if (type != Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash || objects.Count == 0)
                {
                    continue;
                }

                var data = bytes.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
                var level = Ps2GeomFile.ParsePakMdl(Ps2WorldzoneMdlPreamble.ExtendLevelMdlPreambleIfNeeded(bytes, entry, data));
                foreach (var part in level.Leaves.Where(leaf => objects.ContainsKey(leaf.ActivationChecksum))
                             .GroupBy(static leaf => leaf.ActivationChecksum))
                {
                    // Stored in the level's space, it would be close to its node. A beam of light ends at its origin instead.
                    var corners = part.SelectMany(static leaf => leaf.Vertices).Select(static corner => corner.Position).ToList();
                    var low = corners.Aggregate(Vector3.Min);
                    var high = corners.Aggregate(Vector3.Max);
                    var middle = (low + high) / 2;
                    var holdsOrigin = Vector3.Clamp(Vector3.Zero, low - Vector3.One, high + Vector3.One) == Vector3.Zero;
                    Assert.True(holdsOrigin || middle.Length() < Vector3.Distance(middle, objects[part.Key].Position),
                        $"{Path.GetFileName(path)} {QbChecksum.TryResolve(part.Key) ?? $"{part.Key:X8}"}: {low} to {high}");
                    found++;
                }
            }
        }

        Assert.Equal(expected, found);
    }

    [CorpusFact]
    public void SantaMonicasFerrisWheelHoldsItsCars()
    {
        var path = paths.FindSampleFile(AmericanWasteland, "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "American Wasteland is not available");
        var document = new ModelDocument { Name = "z_sm" };
        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(document, File.ReadAllBytes(path), "z_sm.pak.ps2", null, null, null, null, null,
            WorldzoneTimeOfDay.All, 1f,
            visibilityOverrides: new Dictionary<string, bool>
            {
                [Ps2WorldzoneVisibility.StoryStateIdPrefix + "nodeflag_z_sm_ferrisaframe_before"] = true,
                [Ps2WorldzoneVisibility.StoryStateIdPrefix + "nodeflag_z_sm_ferrisaframe_after"] = false
            });

        // The script that turns the wheel fixes the twelve cars to it, 576 units from its middle.
        var middle = new Vector3(-10296, 323.55f, 21966.67f);
        var rim = Corners(static name => name.Contains("_world_", StringComparison.Ordinal))
            .Where(corner => MathF.Abs(corner.X - middle.X) < 70 && Distance(corner) is > 570 and < 600).ToList();
        var cars = Corners(static name => name.Contains("_qb_", StringComparison.Ordinal))
            .Where(corner => MathF.Abs(corner.X - middle.X) < 200 && Distance(corner) < 800).ToList();

        Assert.NotEmpty(cars);
        for (var car = 0; car < 12; car++)
        {
            var (sine, cosine) = MathF.SinCos(car * MathF.PI / 6);
            var hook = new Vector3(0, sine, cosine) * 576;
            Assert.True(Near(rim, hook), $"no rim at car {car}");
            Assert.True(Near(cars, hook), $"no car {car}");
        }

        float Distance(Vector3 corner) => new Vector2(corner.Y - middle.Y, corner.Z - middle.Z).Length();

        bool Near(List<Vector3> corners, Vector3 hook) =>
            corners.Exists(corner => Vector3.Distance((corner - middle) with { X = 0 }, hook) < 60);

        List<Vector3> Corners(Func<string, bool> isWanted) =>
        [
            .. document.Nodes.Where(node => node.MeshIndex is not null && isWanted(node.Name))
                .SelectMany(node => document.Meshes[node.MeshIndex!.Value].Primitives.SelectMany(static primitive => primitive.Vertices)
                    .Select(vertex => Vector3.Transform(vertex.Position, node.Transform)))
        ];
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"{actual} instead of {expected}");

    private static Ps2Vertex At(float x, float y, float z) =>
        new(new Vector3(x, y, z), Vector3.Zero, 128, 128, 128, 128, 0, 0, false, true, false, false);
}
