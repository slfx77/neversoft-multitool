using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Presentation;
using static NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare.RwNeversoftMaterialFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class RwBspStaticVisibilityTests(TestPaths paths)
{
    [Fact]
    public void OriginalLeafOrderKeepsPlaneCrossingsAndBoundaryContacts()
    {
        byte[][] leaves = [
            Leaf(new(-9, -9, -4), new(9, 9, -2)),        // Encloses the view with every corner outside.
            Leaf(new(1, -1, -3), new(2, 1, -2)),        // Touches the right plane.
            Leaf(new(-1, -1, -7), new(1, 1, -6)),       // Beyond the far plane.
            Leaf(new(-1, -1, 2), new(1, 1, 3)),          // Behind the eye.
            Leaf(new(-1, -1, -2), new(1, 1, 2)),         // Crosses the near plane.
            Leaf(Vector3.Zero, Vector3.Zero, vertices: 0)
        ];
        var world = RwBspFile.Parse(Chain(leaves));
        var visibility = Assert.IsType<RwBspStaticVisibility>(world.StaticVisibility);
        Assert.Equal(5, visibility.SectorCount);
        var camera = new CameraFrame(CameraPose.LookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY),
            CameraLens.Orthographic(2, 1, 5), 1);
        Assert.Equal(new[] { 0, 1, 4 }, visibility.VisibleSectors(camera));
        var cancelled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => visibility.VisibleSectors(camera, cancelled));
    }

    [Theory]
    [InlineData("child type")]
    [InlineData("trailing child")]
    [InlineData("terminal geometry")]
    [InlineData("nonfinite bounds")]
    [InlineData("inverted bounds")]
    [InlineData("LOD")]
    [InlineData("flags")]
    [InlineData("truncated vertex table")]
    public void UnsupportedLayoutRetainsLegacyGeometry(string difference)
    {
        var minimum = difference switch
        {
            "nonfinite bounds" => new Vector3(float.NaN),
            "inverted bounds" => Vector3.One,
            _ => -Vector3.One
        };
        var body = Leaf(minimum, Vector3.Zero, lod: difference == "LOD" ? 16 : 0,
            flags: (ushort)(difference == "flags" ? 4 : 0), missingTable: difference == "truncated vertex table");
        var sentinel = Leaf(Vector3.Zero, Vector3.Zero, vertices: difference == "terminal geometry" ? 1 : 0);
        var world = RwBspFile.Parse(Chain([body, sentinel], difference));
        Assert.Null(world.StaticVisibility);
        Assert.Equal(2, world.Sections.Length);
        Assert.Single(world.Sections[0].Vertices);
    }

    [CorpusFact]
    public void RetailFoundrySubmitsOppositeCameraFrustaToOriginalMaterialFifos()
    {
        var file = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "Foun.bsp");
        Assert.SkipWhen(file is null, "The retail THPS3 PS2 Foundry BSP is unavailable.");
        var world = RwBspFile.Parse(file);
        var visibility = Assert.IsType<RwBspStaticVisibility>(world.StaticVisibility);
        Assert.Equal(532, visibility.SectorCount);
        Assert.Empty(world.Sections[532].Vertices);
        Assert.Empty(world.Sections[532].Triangles);
        Assert.Equal(78, world.Sections.Count(s => !s.RenderInfo!.VertexColorSequenceIndices.IsEmpty));
        var assigned = world.Sections.Select(s => s.RenderInfo!).Where(s => s.HasVertexColorSequenceAssignments).ToArray();
        Assert.Equal(23, assigned.Length);
        var indices = assigned.SelectMany(s => s.VertexColorSequenceIndices.ToArray()).ToArray();
        Assert.Equal(2132, indices.Length);
        Assert.Equal(8, indices.Count(i => i == 0));
        Assert.Equal(1672, indices.Count(i => i == 1));
        Assert.Equal(452, indices.Count(i => i == 4));
        Assert.All(assigned, s => Assert.True(s.VertexColorStartKeyIndices.Span.IndexOfAnyExcept((byte)0) < 0));
        // The admitted retail material reader requires an absent key table. Assignment alone leaves the prelight intact.
        Assert.All(world.Materials, material => Assert.NotNull(material.NeversoftMaterial));
        Assert.Equal(1, world.Sections[202].RenderInfo!.VertexColorSequenceIndices.Span[0]);
        var prelight = world.Sections[202].Colors![0];
        Assert.Equal(((byte)155, (byte)158, (byte)196, (byte)255), (prelight.R, prelight.G, prelight.B, prelight.A));
        var draw = RwBspDrawGeometry.Prepare(world, default);
        CheckCamera(Vector3.UnitZ, 73, 1, 522, 62);
        CheckCamera(-Vector3.UnitZ, 128, 13, 506, 100);

        void CheckCamera(Vector3 direction, int expectedCount, int expectedFirst, int expectedLast, int drawableSectors)
        {
            var eye = new Vector3(-4040, 0, 1500);
            var camera = new CameraFrame(CameraPose.LookAt(eye, eye + direction, Vector3.UnitY),
                CameraLens.Orthographic(1000, 10, 2600), 1);
            var sectors = visibility.VisibleSectors(camera);
            Assert.Equal(expectedCount, sectors.Count);
            Assert.Equal(expectedFirst, sectors[0]);
            Assert.Equal(expectedLast, sectors[^1]);
            Assert.Equal(sectors.Order(), sectors);
            var buckets = draw.OrderVisibleSectors(camera);
            var submitted = buckets.SelectMany(b => b.Batches).Select(b => b.SectorIndex).Distinct().Order().ToArray();
            Assert.Equal(drawableSectors, submitted.Length);
            Assert.Equal(sectors.Where(s => world.Sections[s].SourceBinMesh!.Meshes.Any(b =>
                b.Indices.Count != 0 && (world.Materials[b.MaterialIndex].NeversoftMaterial!.PassHeader2 & 2) == 0)), submitted);
            Assert.All(buckets, bucket =>
            {
                var order = bucket.Batches.Select(batch => (batch.SectorIndex, batch.BatchIndex)).ToArray();
                Assert.Equal(order.Order(), order);
            });
        }
    }

    private static byte[] Chain(byte[][] leaves, string? difference = null)
    {
        var right = leaves[^1];
        for (var i = leaves.Length - 2; i >= 0; i--)
        {
            var plane = new byte[24];
            BinaryPrimitives.WriteInt32LittleEndian(plane.AsSpan(8), 1);
            var rightIsWorld = i == leaves.Length - 2 && difference != "child type";
            BinaryPrimitives.WriteInt32LittleEndian(plane.AsSpan(12), rightIsWorld ? 1 : 0);
            byte[] extra = difference == "trailing child" ? Plugin([], type: RwChunkReader.RW_ATOMIC_SECTION) : [];
            right = Plugin([.. Plugin(plane, type: RwChunkReader.RW_STRUCT), .. leaves[i], .. right, .. extra],
                type: RwChunkReader.RW_PLANE_SECTION);
        }
        var world = new byte[52];
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(32), leaves.Length - 1);
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(36), leaves.Length - 1);
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(40), leaves.Length);
        return Plugin([.. Plugin(world, type: RwChunkReader.RW_STRUCT), .. right], type: RwChunkReader.RW_WORLD);
    }

    private static byte[] Leaf(Vector3 minimum, Vector3 maximum, int vertices = 1,
        float lod = 0, ushort flags = 0, bool missingTable = false)
    {
        var body = new byte[44 + vertices * 12];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), vertices);
        float[] coordinates = [minimum.X, minimum.Y, minimum.Z, maximum.X, maximum.Y, maximum.Z];
        for (var i = 0; i < coordinates.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(12 + 4 * i), coordinates[i]);
        var metadata = new byte[15];
        BinaryPrimitives.WriteInt32LittleEndian(metadata, 6);
        BinaryPrimitives.WriteSingleLittleEndian(metadata.AsSpan(4), lod);
        BinaryPrimitives.WriteUInt16LittleEndian(metadata.AsSpan(12), flags);
        metadata[14] = (byte)(missingTable ? 1 : 0);
        return Plugin([.. Plugin(body, type: RwChunkReader.RW_STRUCT), .. Extension(Plugin(metadata))],
            type: RwChunkReader.RW_ATOMIC_SECTION);
    }
}
