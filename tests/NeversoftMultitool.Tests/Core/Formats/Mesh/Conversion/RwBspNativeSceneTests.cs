using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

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

    [Fact]
    public void FoundryVertexDepthUsesSavedPerspectiveCoefficientsAndTruncatesToGsInteger()
    {
        var clips = new Thps3Ps2ClipDistances(12, 20_000);
        var depth = Assert.IsType<RwBspGsDepth>(RwBspGsDepth.FromFoundryClipDistances(clips));
        Assert.Equal(65_528u, depth.ProjectVertex(clips.Near));
        Assert.Equal(32_747u, depth.ProjectVertex(24));
        Assert.Equal(18_699u, depth.ProjectVertex(42)); // Recomputing the offset with host rounding loses one unit.
        Assert.Equal(7_834u, depth.ProjectVertex(100));
        Assert.Equal(6u, depth.ProjectVertex(clips.Far));
        Assert.Throws<ArgumentOutOfRangeException>(() => depth.ProjectVertex(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => depth.ProjectVertex(20_001));
        Assert.Null(RwBspGsDepth.FromFoundryClipDistances(new Thps3Ps2ClipDistances(12, 10_000)));
    }

    [Fact]
    public void FoundryClipsNearIntersectionsBeforePerspectiveTextureAndColorPacking()
    {
        var depth = Assert.IsType<RwBspGsDepth>(RwBspGsDepth.FromFoundryClipDistances(new(12, 20_000)));
        var camera = new RwBspRasterCamera(Matrix4x4.Identity, Vector3.UnitZ, 640, 448, new(1728, 1824));
        var a = new RwBspClipVertex(new(1, 1, 6), Vector2.Zero, Vector4.Zero);
        var b = new RwBspClipVertex(new(12, 3, 18), Vector2.UnitX, new(129));
        var c = new RwBspClipVertex(new(6, 15, 18), Vector2.UnitY, new(63));
        Span<ThawRasterVertex> polygon = stackalloc ThawRasterVertex[RwBspRasterCamera.MaximumPolygonVertices];
        Assert.Equal(4, camera.ProjectTriangle(a, b, c, depth, polygon));

        Assert.Equal(Vector2.UnitY / 2, polygon[0].UV);
        Assert.Equal(Vector2.UnitX / 2, polygon[1].UV);
        Assert.Equal(new Vector4(31), polygon[0].Color);
        Assert.Equal(new Vector4(64), polygon[1].Color);
        Assert.Equal(1f / 12, polygon[0].Q);
        Assert.Equal(1f / 12, polygon[1].Q);
        Assert.Equal(65_528d, polygon[0].Z);
        Assert.Equal(65_528d, polygon[1].Z);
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
        Assert.Equal(new Thps3Ps2ClipDistances(12, 20_000), result.Depth.Clips);
        var inspection = result.BuildInspectionScene(token);
        var draws = Assert.Single(inspection.Meshes).Primitives;
        Assert.Equal(1107, draws.Count);
        Assert.Equal(38_282, draws.Sum(p => p.Indices.Count / 3));
        Assert.Equal(264, result.Materials.Count);
        Assert.Equal(draws.Count, result.Batches.Count);
        Assert.Equal([12, 36, 36, 36, 36, 36], result.StartupDraws.Select(draw => draw.TriangleIndices.Length / 3));
        Assert.Equal(3, result.StartupDraws.Select(draw => draw.Raster).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(result.StartupDraws, draw =>
        {
            var lights = Assert.IsType<RwBspStartupLightSelection>(draw.Lights);
            Assert.Equal(1 << 2, lights.DirectionalMask);
            Assert.True(lights.AmbientEnabled);
            var directional = lights.Setup.Directions[2].Color;
            Assert.Equal(((byte)142, (byte)116, (byte)98), (directional.R, directional.G, directional.B));
        });
        var last = result.Batches.Select(batch => batch.Source.MaterialIndex).Distinct().TakeLast(2).ToArray();
        // Materials 260 and 261 are the cooling vat's splash, whose pieces a script creates.
        Assert.Equal([176, 206], last);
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
        var grate = inspection.Materials.First(m => m.Name == "Foun_CG_floor_Grate_01.png");
        var binding = grate.Texture!.Value;
        Assert.Equal(SceneTextureFilter.LinearMipmapLinear, inspection.Samplers[binding.SamplerIndex].MinFilter);
        var texture = inspection.Images[binding.ImageIndex];
        using var mip = Image.Load<Rgba32>(texture.MipLevels[^1].CopyContent());
        Assert.Equal((16, 16), (mip.Width, mip.Height));
        Assert.Equal(new Rgba32(53, 53, 53, 65), mip[8, 8]);
        var depthMasked = result.Materials.Where(p => p.Queue!.MasksDepthWrites).ToArray();
        Assert.Equal(29, depthMasked.Length);
        Assert.All(result.Materials, program =>
        {
            var state = inspection.Materials[program.MaterialIndex].RenderState;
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
        Assert.Equal(182, result.Batches.Count(batch =>
            result.Materials[batch.Source.MaterialIndex].Rgb is not RwBspColorEquation.SourceColor &&
            inspection.Materials[batch.Source.MaterialIndex].RenderState!.Depth!.Write));
        Assert.All(result.Materials.Where(p => p.Rgb == RwBspColorEquation.SourceColor),
            p => Assert.Equal(SceneAlphaMode.Mask, inspection.Materials[p.MaterialIndex].AlphaMode));

        var native = Assert.IsType<RenderWareBspNativeSource>(doc.NativeSource);
        var geometry = native.PrepareDrawGeometry(token);
        AssertVisiblePrimitives(result, geometry, native.AbsentSectors, Vector3.UnitZ, 62, token);
        AssertVisiblePrimitives(result, geometry, native.AbsentSectors, -Vector3.UnitZ, 94, token);
    }

    [CorpusFact]
    public void FoundryRigidPropsSubmitBetweenTheTwoWorldFlushesAndAffectTheNativeFrame()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var path = paths.FindSampleFiles(build, "Foun.bsp").SingleOrDefault(p =>
            p.Replace('\\', '/').EndsWith("/Levels/Foun/Foun.bsp", StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(path is null, "The retail THPS3 PS2 Foundry level is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var input = new FileSystemAssetSource(path);
        var plain = new RwBspGpuScene(Prepare(false), token);
        var scene = Prepare(true);
        var composed = new RwBspGpuScene(scene, token);
        var camera = RwBspRasterCamera.FromLookAt(new(-3860, -42, 535), new(-3530, -267, 785),
            Vector3.UnitY, 58, null, 640, 448);
        var terrainPixels = new ThawWorldzoneFrame(camera.Width, camera.Height);
        var composedPixels = new ThawWorldzoneFrame(camera.Width, camera.Height);
        var terrain = plain.BuildFrame(camera, 0, token: token, reference: terrainPixels);
        var frame = composed.BuildFrame(camera, 0, token: token, reference: composedPixels);

        const int ordinaryDrawCount = 142;
        var expectedProps = scene.StartupDraws.Reverse().ToArray();
        Assert.Equal(6, expectedProps.Length);
        Assert.Equal(terrain.Draws.Length + expectedProps.Length, frame.Draws.Length);
        Assert.True(terrain.Draws[..ordinaryDrawCount].SequenceEqual(frame.Draws[..ordinaryDrawCount]));
        Assert.True(terrain.Draws[ordinaryDrawCount..].SequenceEqual(frame.Draws[(ordinaryDrawCount + expectedProps.Length)..]));
        for (var i = 0; i < expectedProps.Length; i++)
        {
            var packet = frame.Draws[ordinaryDrawCount + i];
            Assert.Equal((uint)(expectedProps[i].Raster.Tex0 >> 32), packet.Tex0High);
            Assert.Equal((0x60u, 0xFC0u, 0u, 0u), (packet.Tex1Low, packet.Tex1High, packet.ClampLow, packet.ClampHigh));
            Assert.Equal(0x5800Du, packet.Framebuffer.Test);
        }

        var before = terrainPixels.ReadDisplay();
        var after = composedPixels.ReadDisplay();
        var changedPixels = 0;
        for (var i = 0; i < before.Length; i += 4)
        {
            if (!before.AsSpan(i, 4).SequenceEqual(after.AsSpan(i, 4)))
            {
                changedPixels++;
            }
        }
        Assert.True(changedPixels > 500);

        RwBspNativeScene Prepare(bool objects)
        {
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = input, FileName = input.EntryName, OutputStem = "Foun", SourceKind = ModelSourceKind.RenderWareBsp,
                IncludeLevelObjects = objects, CancellationToken = token
            });
            Assert.True(RwBspNativeScene.TryPrepare(document, input.DisplayName, out var prepared, out var error, token), error);
            return prepared;
        }
    }

    // The pieces that are not there when the level starts are never submitted, even when the camera sees their sectors.
    private static void AssertVisiblePrimitives(RwBspNativeScene scene, RwBspDrawGeometry geometry, IReadOnlySet<int> absent,
        Vector3 direction, int expectedDrawableSectors, CancellationToken token)
    {
        var eye = new Vector3(-4040, 0, 1500);
        var camera = new CameraFrame(CameraPose.LookAt(eye, eye + direction, Vector3.UnitY),
            CameraLens.Orthographic(1000, 10, 2600), 1);
        var expected = geometry.OrderVisibleSectors(camera, token).SelectMany(bucket => bucket.Batches)
            .Where(batch => !absent.Contains(batch.SectorIndex)).ToArray();
        var indices = scene.VisiblePrimitiveIndices(camera, token);
        var submitted = indices.Select(index => scene.Batches[index]).ToArray();
        Assert.Equal(expectedDrawableSectors, submitted.Select(batch => batch.SectorIndex).Distinct().Count());
        Assert.Equal(expected.Select(batch => (batch.SectorIndex, batch.BatchIndex)),
            submitted.Select(batch => (batch.SectorIndex, batch.BatchIndex)));
    }
}
