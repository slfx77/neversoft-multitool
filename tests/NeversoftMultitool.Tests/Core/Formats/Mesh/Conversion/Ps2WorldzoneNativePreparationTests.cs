using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneNativePreparationTests(TestPaths paths)
{
    private static readonly ulong?[] ExpectedAlphaRegisters = [0x44, 0x0A, 0x54];
    private static readonly int[] ExpectedDrawOrder = [0, 1, 2];
    private static readonly int[] ExpectedQuadIndices = [0, 1, 2, 2, 1, 3];
    private static readonly int[] ExpectedAdcStripIndices = [0, 1, 2, 2, 3, 4, 4, 3, 5];
    private static readonly int[] ExpectedBatchStarts = [0, 3];
    private static readonly int[] ExpectedIndependentTriangles = [0, 1, 2, 3, 4, 5];

    [Fact]
    public void OverlappingOriginalPassesSurviveCompatibilitySuppressionAndKeepSourceOrder()
    {
        var blend = Leaf(0x44);
        var opaque = Leaf(0x0A);
        var destination = Leaf(0x54);
        var leaves = new List<Ps2GeomLeaf> { blend, opaque, destination };
        var document = new ModelDocument { Name = "overlap" };
        Ps2WorldzoneGeometryWriter.PopulatePs2WorldzoneLeaves(document,
            new Ps2GeomScene { Leaves = leaves }, "mdl", [], static _ => null, [],
            null, null, null, 1, "world");

        // The old portable path intentionally removes the large repeated source-alpha pass.
        Assert.Equal(2, document.Meshes.Count);
        var native = Prepare(leaves);

        Assert.Equal(3, native.Draws.Count);
        Assert.Equal(ExpectedAlphaRegisters, native.Draws.Select(static draw => draw.State.Alpha));
        Assert.Equal(ExpectedDrawOrder, native.Draws.Select(static draw => draw.Id.LeafIndex));
        Assert.Equal(ExpectedDrawOrder, native.Draws.Select(static draw => draw.DrawOrdinal));
        Assert.All(native.Draws, static draw =>
        {
            Assert.Equal(0x1234u, draw.TextureResolution.Checksum);
            Assert.Equal(0x1234u, draw.State.TextureChecksum);
            Assert.Equal(Matrix4x4.Identity, draw.Transform);
            Assert.Equal(ExpectedQuadIndices, draw.Indices.ToArray());
        });
    }

    [Fact]
    public void SourceColorsUvNormalsAndAlphaWritesAreDetachedFromPortableNormalization()
    {
        var leaf = Leaf(0x54, frame: 0x00FFFFFF00000000);
        var original = leaf.Vertices[0];
        var native = Prepare([leaf]);
        var draw = Assert.Single(native.Draws);
        var document = new ModelDocument { Name = "portable" };
        Ps2WorldzoneGeometryWriter.PopulatePs2WorldzoneLeaves(document,
            new Ps2GeomScene { Leaves = [leaf] }, "mdl", [], static _ => null, [],
            null, null, null, 1, "world");
        var portable = Assert.Single(Assert.Single(document.Meshes).Primitives).Vertices[0];

        Assert.Equal(1f, portable.Color.X);
        Assert.Equal(1 - original.V, portable.TexCoord.Y);
        Assert.Equal(original, draw.Vertices.Span[0]);
        Assert.Equal((byte)240, draw.Vertices.Span[0].R);
        Assert.Equal((byte)192, draw.Vertices.Span[0].A);
        Assert.Equal(new Vector3(0, 0, 2), draw.Vertices.Span[0].Normal);
        Assert.Equal(0x00FFFFFF00000000UL, draw.State.Frame);
        leaf.Vertices[0] = default;
        Assert.Equal(original, draw.Vertices.Span[0]);
    }

    [Fact]
    public void ResolvedSectorRgbReachesPortableColoursAndKeepsTheNativeSnapshotUnmodified()
    {
        const uint packed = 0x07818121;
        var scene = new Ps2GeomScene { Leaves = [Leaf(0x0A)] };
        var document = new ModelDocument { Name = "portable" };
        Ps2WorldzoneGeometryWriter.PopulatePs2WorldzoneLeaves(document, scene, "mdl", [], static _ => null, [],
            null, null, null, 1, "world", sectorColour: static _ => packed);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        // Raw RGB (240,64,128) times (33,129,129)/128 becomes (61,64,129).
        // Portable vertex colour uses 128 as white. The packed high byte does not scale alpha.
        Assert.All(primitive.Vertices, vertex => Assert.Equal(new Vector4(61 / 128f, 0.5f, 1, 1), vertex.Color));

        var preparation = new Ps2WorldzoneNativePreparation(1, null, TestContext.Current.CancellationToken);
        Ps2WorldzoneGeometryWriter.PopulatePs2WorldzoneLeaves(new ModelDocument { Name = "native" }, scene, "mdl",
            [], static _ => null, [], null, null, null, 1, "world", nativePreparation: preparation,
            sectorColour: static _ => packed);
        var draw = Assert.Single(preparation.Complete("zone", WorldzoneTimeOfDay.Day).Draws);
        Assert.Equal(packed, draw.SectorColour);
        Assert.Equal(scene.Leaves[0].Vertices[0], draw.Vertices.Span[0]);
    }

    [Fact]
    public void StripAdcSkipsOnlyItsKickAndRetainsDegenerateAndProvokingIndices()
    {
        var vertices = new[]
        {
            Vertex(Vector3.Zero), Vertex(Vector3.UnitX), Vertex(Vector3.UnitY),
            Vertex(Vector3.One, adc: true), Vertex(Vector3.UnitZ), Vertex(Vector3.UnitZ)
        };
        var scene = Prepare([new Ps2GeomLeaf { Vertices = vertices }]);

        Assert.Equal(ExpectedAdcStripIndices, Assert.Single(scene.Draws).Indices.ToArray());
    }

    [Fact]
    public void IndependentVifBatchesCannotInventCrossBatchTrianglesOrLeakParity()
    {
        // Three vertices per batch makes global strip parity differ from each local strip.
        var bytes = new byte[72];
        for (var batch = 0; batch < 2; batch++)
        {
            var offset = batch * 36;
            bytes[offset] = 1;
            bytes[offset + 3] = 0x05; // STMOD(1)
            bytes[offset + 6] = 3;
            bytes[offset + 7] = 0x6D; // Three V4_16 source positions, all ADC clear.
            for (var vertex = 0; vertex < 3; vertex++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 8 + vertex * 8),
                    (short)(16 * (batch * 10 + vertex)));
            }
            bytes[offset + 35] = 0x14; // MSCAL
        }
        var vertices = Ps2GeomVifVertexDecoder.ExtractVerticesFromVif(bytes, 0, bytes.Length,
            Vector3.Zero, out var starts);
        Assert.Equal(ExpectedBatchStarts, starts);
        Assert.Equal(6, vertices.Length);
        Assert.True(vertices[3].IsStripRestart); // Preserve historical compatibility array.
        Assert.False(vertices[4].IsStripRestart);
        var native = Prepare([new Ps2GeomLeaf { Vertices = vertices, SourceBatchStarts = starts }]);

        Assert.Equal(ExpectedIndependentTriangles, Assert.Single(native.Draws).Indices.ToArray());
    }

    [Fact]
    public void SourceIdentitySurvivesFilteringAndEveryPlacementUsesRequestedScale()
    {
        var leaves = new List<Ps2GeomLeaf> { Leaf(0), Leaf(0x44) };
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var placements = new List<(Vector3 Position, Quaternion Rotation)>
        {
            (new Vector3(4, 5, 6), rotation), (new Vector3(-3, 0, 9), Quaternion.Identity)
        };
        var preparation = new Ps2WorldzoneNativePreparation(2, null, TestContext.Current.CancellationToken);
        preparation.Append(new Ps2GeomScene { Leaves = leaves }, "00000100", placements,
            leaf => ReferenceEquals(leaf, leaves[0]) ? "disabled" : null, null, "local");
        var snapshot = preparation.Complete("zone", WorldzoneTimeOfDay.Night);

        Assert.Equal(2, snapshot.Draws.Count);
        for (var index = 0; index < placements.Count; index++)
        {
            var draw = snapshot.Draws[index];
            Assert.Equal(new Ps2WorldzoneDrawId("00000100", 1, "local", index), draw.Id);
            var source = draw.Vertices.Span[1].Position;
            var expected = (Vector3.Transform(source, placements[index].Rotation) + placements[index].Position) * 2;
            Assert.True(Vector3.Distance(expected, Vector3.Transform(source, draw.Transform)) < 0.0001f);
        }
        preparation.Append(new Ps2GeomScene { Leaves = leaves }, "later", [], static _ => null, null, "world");
        Assert.Equal(2, snapshot.Draws.Count);
        Assert.Equal(WorldzoneTimeOfDay.Night, snapshot.TimeOfDay);
    }

    [Fact]
    public void MissingRegistersRemainUnknownWhileExplicitZerosAndBillboardDescriptorSurvive()
    {
        var unknown = new Ps2GeomLeaf { Vertices = Leaf(0).Vertices };
        var descriptor = new Ps2BillboardDescriptor(new Vector3(1, 2, 3), new Vector2(4, 5),
            new Vector3(6, 7, 8), Vector3.UnitY, Ps2BillboardKind.LongAxis);
        var known = new Ps2GeomLeaf
        {
            Vertices = Leaf(0).Vertices,
            IsBillboard = true,
            BillboardDescriptor = descriptor,
            SourceGsContext = new Ps2GeomGsContext
            {
                Present = GsRegisterMask.Prim | GsRegisterMask.Prmodecont | GsRegisterMask.Prmode |
                          GsRegisterMask.Zbuf1 | GsRegisterMask.Frame1 | GsRegisterMask.Texa
            }
        };
        var scene = Prepare([unknown, known]);

        Assert.Null(scene.Draws[0].State.Prim);
        Assert.Null(scene.Draws[0].State.Zbuf);
        Assert.Null(scene.Draws[0].State.Frame);
        Assert.Null(scene.Draws[0].State.Texa);
        Assert.Equal(0UL, scene.Draws[1].State.Prim);
        Assert.Equal(0UL, scene.Draws[1].State.Prmodecont);
        Assert.Equal(0UL, scene.Draws[1].State.Prmode);
        Assert.Equal(0UL, scene.Draws[1].State.Zbuf);
        Assert.Equal(0UL, scene.Draws[1].State.Frame);
        Assert.Equal(0UL, scene.Draws[1].State.Texa);
        Assert.Equal(descriptor, scene.Draws[1].Billboard);
    }

    [Fact]
    public void FramebufferWritesRetainInheritedMatrixAndExplicitDisable()
    {
        const ulong matrix = 0x6071243571603524UL;
        var inherited = new Ps2GeomGsContext();
        Ps2GeomGsSource.Apply(ref inherited, 0x44, matrix);
        Ps2GeomGsSource.Apply(ref inherited, 0x45, 1);
        var overrides = new Ps2GeomGsContext();
        Ps2GeomGsSource.Apply(ref overrides, 0x45, 0);
        Ps2GeomGsSource.Apply(ref overrides, 0x4A, 1);
        var merged = new Ps2GeomGsContextScan(overrides, overrides.Present).MergeWith(inherited);
        var vertices = Leaf(0).Vertices;
        var draws = Prepare([
            new Ps2GeomLeaf { Vertices = vertices, SourceGsContext = inherited },
            new Ps2GeomLeaf { Vertices = vertices, SourceGsContext = merged }
        ]).Draws;

        Assert.Equal(matrix, draws[0].State.Dimx);
        Assert.Equal(1UL, draws[0].State.Dthe);
        Assert.Null(draws[0].State.Fba);
        Assert.Equal(matrix, draws[1].State.Dimx);
        Assert.Equal(0UL, draws[1].State.Dthe);
        Assert.Equal(1UL, draws[1].State.Fba);
    }

    [Fact]
    public void CancellationBeforePublicationCannotReturnPartiallyPreparedDraws()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var preparation = new Ps2WorldzoneNativePreparation(1, null, cancellation.Token);
        preparation.Append(new Ps2GeomScene { Leaves = [Leaf(0)] }, "first", [], static _ => null, null, "world");
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => preparation.Complete("zone", WorldzoneTimeOfDay.Day));
        Assert.Throws<OperationCanceledException>(() => preparation.Append(
            new Ps2GeomScene { Leaves = [Leaf(0)] }, "second", [], static _ => null, null, "world"));
    }

    [CorpusFact]
    public void OriginalSantaMonicaRetainsOriginalDestinationAlphaPassesAndGsTextures()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        // A detached PAK must still use its original embedded .stex records; no filesystem hint exists.
        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(path, "z_sm.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Day, 0.0254f,
            token: TestContext.Current.CancellationToken);

        Assert.NotEmpty(scene.Draws);
        Assert.Equal(scene.Draws.Count, scene.Draws.Select(static draw => draw.Id).Distinct().Count());
        Assert.Contains(scene.Draws, static draw => draw.State.Alpha is { } alpha &&
            Ps2GeomRenderSemantics.UsesDestinationAlphaBlend((byte)alpha));
        Assert.Contains(scene.Draws, static draw => draw.Billboard is not null);
        Assert.Contains(scene.Draws, static draw => draw.Billboard is not null &&
            draw.State.DrawPrimTemplate == 0x7C && draw.State.Prim == 0x7C);
        Assert.Contains(scene.Draws, static draw => draw.State.DrawPrimTemplate == 0x7C &&
            draw.State.Prim is null && draw.State.DrawSingleSided == true);
        Assert.Contains(scene.Draws, static draw => draw.Texture is not null);
        Assert.All(scene.Draws, static draw =>
        {
            Assert.Equal("ps2_worldzone_original", draw.State.Source);
            Assert.Equal(draw.TextureResolution.Checksum == 0 ? null : (uint?)draw.TextureResolution.Checksum,
                draw.State.TextureChecksum);
            Assert.Equal(0.0254f, new Vector3(draw.Transform.M11, draw.Transform.M12, draw.Transform.M13).Length(), 5);
            Assert.All(draw.Indices.ToArray(), index => Assert.InRange(index, 0, draw.Vertices.Length - 1));
        });
    }

    private static Ps2WorldzonePreparedScene Prepare(List<Ps2GeomLeaf> leaves)
    {
        var preparation = new Ps2WorldzoneNativePreparation(1, null, TestContext.Current.CancellationToken);
        preparation.Append(new Ps2GeomScene { Leaves = leaves }, "mdl", [], static _ => null, null, "world");
        return preparation.Complete("zone", WorldzoneTimeOfDay.Day);
    }

    private static Ps2GeomLeaf Leaf(ulong alpha, ulong frame = 0)
    {
        return new Ps2GeomLeaf
        {
            TextureChecksum = 0x1234,
            DmaAlpha1 = alpha,
            DmaFrame1 = frame,
            SourceGsContext = new Ps2GeomGsContext
            {
                Present = GsRegisterMask.Alpha1 | GsRegisterMask.Frame1,
                Alpha1 = alpha,
                Frame1 = frame
            },
            Vertices = [Vertex(Vector3.Zero), Vertex(new Vector3(300, 0, 0)),
                Vertex(new Vector3(0, 300, 0)), Vertex(new Vector3(300, 300, 0))]
        };
    }

    private static Ps2Vertex Vertex(Vector3 position, bool adc = false)
        => new(position, new Vector3(0, 0, 2), 240, 64, 128, 192, -0.25f, 0.375f,
            true, true, true, adc);
}
