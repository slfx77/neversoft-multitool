using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class RwBspNativeSceneTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SecondaryUvBitsSurviveWhenOnlyFiniteValuesCanBeUsedAsCoordinates(bool dormant)
    {
        var token = TestContext.Current.CancellationToken;
        var xBits = dormant ? 0xffc12345u : BitConverter.SingleToUInt32Bits(1.25f);
        var yBits = dormant ? 0x7f800000u : BitConverter.SingleToUInt32Bits(-2.5f);
        Vector2[] uv1 = [new(BitConverter.UInt32BitsToSingle(xBits), BitConverter.UInt32BitsToSingle(yBits)),
            new(BitConverter.UInt32BitsToSingle(0x80000000u), 0), Vector2.One];
        Vector2[] uv0 = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY];
        var sector = new RwBspSection
        {
            MatListWindowBase = 0, Vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            Normals = [Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX],
            PackedNormals = [new(0, 0, 127, 0x91), new(0, 0, 0, 0x92), new(-128, 0, 0, 0x93)],
            Colors = [new(255, 255, 255, 255), new(255, 255, 255, 255), new(255, 255, 255, 255)],
            UVs = uv0, SecondaryUVs = uv1, Triangles = [new(0, 1, 2, 0)]
        };
        int[] corners = [0, 1, 2];
        var batch = new RwBspDrawBatch(0, 0, sector, new RwBinMeshBatch(0, corners), corners);
        var draw = RwBspScenePrimitive.Create(batch, token);
        var scene = new Slfx77.Multitool.Core.Models.ModelDocument("BSP", "sector", [new SceneDefinition("sector", [0])],
            [new SceneNode("sector", Matrix4x4.Identity, meshIndex: 0)], [new SceneMesh("sector", [draw])],
            [new SceneMaterial("world", Vector4.One)]);
        SceneValidation.ValidateStructure(scene, token);

        Assert.Equal(uv0, draw.Vertices.Select(vertex => vertex.TexCoord));
        if (dormant) Assert.Empty(draw.AdditionalTextureCoordinates);
        else Assert.Equal(uv1, Assert.Single(draw.AdditionalTextureCoordinates).Values);
        var stream = draw.Attributes[RwBspScenePrimitive.SecondaryUvAttribute];
        Assert.Equal(SceneAttributeComponentType.UInt32, stream.ComponentType);
        var bytes = stream.CopyContent();
        Assert.Equal(new uint[] { xBits, yBits, 0x80000000, 0, 0x3f800000, 0x3f800000 },
            Enumerable.Range(0, bytes.Length / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 * i))));
        Assert.Equal(new byte[] { 0, 0, 127, 0x91, 0, 0, 0, 0x92, 128, 0, 0, 0x93 },
            draw.Attributes[RwBspScenePrimitive.PackedNormalAttribute].CopyContent());
    }

    [CorpusFact]
    public void FoundryPreservesOriginalBatchOrderCornerStreamsAndAuthoredMipPixels()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var path = paths.FindSampleFiles(build, "Foun.bsp").SingleOrDefault(p =>
            p.Replace('\\', '/').EndsWith("/Levels/Foun/Foun.bsp", StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(path is null, "The retail THPS3 PS2 Foundry level is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var source = new FileSystemAssetSource(path);
        var doc = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "Foun", SourceKind = ModelSourceKind.RenderWareBsp,
            CancellationToken = token
        });
        Assert.True(RwBspNativeScene.TryPrepare(doc, source.DisplayName, out var result, out var reason, token), reason);
        var draws = Assert.Single(result.Scene.Meshes).Primitives;
        Assert.Equal(1143, draws.Count);
        Assert.Equal(39778, draws.Sum(p => p.Indices.Count / 3));
        Assert.Equal(264, result.Materials.Count);
        Assert.Equal(draws.Count, result.Batches.Count);
        var last = result.Batches.Select(batch => batch.Source.MaterialIndex).Distinct().TakeLast(2).ToArray();
        Assert.Equal([261, 260], last);
        foreach (var group in result.Batches.GroupBy(batch => batch.Source.MaterialIndex))
        {
            var actual = group.Select(batch => (batch.SectorIndex, batch.BatchIndex)).ToArray();
            Assert.Equal(actual.OrderBy(item => item.SectorIndex).ThenBy(item => item.BatchIndex), actual);
        }
        // Check all corners of a multi-UV batch against the original sector triangle and its point.
        var check = result.Batches.Select((batch, index) => (batch, index)).First(row =>
            draws[row.index].AdditionalTextureCoordinates.Count > 0 &&
            draws[row.index].Vertices.Zip(draws[row.index].AdditionalTextureCoordinates[0].Values)
                .Any(uv => uv.First.TexCoord != uv.Second));
        var draw = draws[check.index];
        var batch = check.batch;
        var sector = batch.Sector;
        var packed = draw.Attributes[RwBspScenePrimitive.PackedNormalAttribute].CopyContent();
        var uvBytes = draw.Attributes[RwBspScenePrimitive.SecondaryUvAttribute].CopyContent();
        for (var i = 0; i < draw.Indices.Count; i++)
        {
            var corner = batch.TriangleCorners.Span[i];
            var tri = sector.Triangles[corner / 3];
            var point = (corner % 3) switch { 0 => tri.V0, 1 => tri.V1, _ => tri.V2 };
            var vertex = draw.Indices[i];
            Assert.Equal(point, draw.PointIndices!.Values[vertex]);
            Assert.Equal(sector.Vertices[point], draw.Vertices[vertex].Position);
            Assert.Equal(sector.UVs![point], draw.Vertices[vertex].TexCoord);
            Assert.Equal(sector.SecondaryUVs![point], draw.AdditionalTextureCoordinates[0].Values[vertex]);
            Assert.Equal(sector.SecondaryUVs[point], new Vector2(
                BinaryPrimitives.ReadSingleLittleEndian(uvBytes.AsSpan(8 * vertex)),
                BinaryPrimitives.ReadSingleLittleEndian(uvBytes.AsSpan(8 * vertex + 4))));
            var rgba = sector.Colors![point];
            Assert.Equal(new Vector4(rgba.R, rgba.G, rgba.B, rgba.A) / 255f, draw.Vertices[vertex].Color);
            var n = sector.PackedNormals![point];
            Assert.Equal((n.X, n.Y, n.Z, n.FourthLane), (unchecked((sbyte)packed[4 * vertex]),
                unchecked((sbyte)packed[4 * vertex + 1]), unchecked((sbyte)packed[4 * vertex + 2]), packed[4 * vertex + 3]));
        }
        var grate = result.Scene.Materials.First(m => m.Name == "Foun_CG_floor_Grate_01.png");
        var binding = grate.Texture!.Value;
        Assert.Equal(SceneTextureFilter.LinearMipmapLinear, result.Scene.Samplers[binding.SamplerIndex].MinFilter);
        var texture = result.Scene.Images[binding.ImageIndex];
        using var mip = Image.Load<Rgba32>(texture.MipLevels[^1].CopyContent());
        Assert.Equal((16, 16), (mip.Width, mip.Height));
        Assert.Equal(new Rgba32(53, 53, 53, 65), mip[8, 8]);
        var depthMasked = result.Materials.Where(p => p.Queue!.MasksDepthWrites).ToArray();
        Assert.Equal(29, depthMasked.Length);
        Assert.All(result.Materials, program =>
        {
            var state = result.Scene.Materials[program.MaterialIndex].RenderState;
            Assert.NotNull(state);
            Assert.NotNull(state.AlphaTest);
            Assert.Equal(SceneCompareFunction.Greater, state.AlphaTest.Compare);
            Assert.Equal(0ul, state.AlphaTest.RawReference);
            Assert.False(state.AlphaTest.Evaluate(0));
            Assert.True(state.AlphaTest.Evaluate(1.0 / 255));
            Assert.NotNull(state.Depth);
            Assert.True(state.Depth.Test);
            Assert.Equal(SceneCompareFunction.GreaterEqual, state.Depth.Compare);
            Assert.Equal(!program.Queue!.MasksDepthWrites, state.Depth.Write);
            Assert.NotNull(state.DrawOrder);
            Assert.Equal(0, state.DrawOrder.Priority);
            Assert.Equal(SceneDrawSort.Authored, state.DrawOrder.Sort);
        });
        Assert.Equal(187, result.Batches.Count(batch =>
            result.Materials[batch.Source.MaterialIndex].Rgb is not RwBspColorEquation.SourceColor &&
            result.Scene.Materials[batch.Source.MaterialIndex].RenderState!.Depth!.Write));
        Assert.All(result.Materials.Where(p => p.Rgb == RwBspColorEquation.SourceColor),
            p => Assert.Equal(SceneAlphaMode.Mask, result.Scene.Materials[p.MaterialIndex].AlphaMode));
    }
}
