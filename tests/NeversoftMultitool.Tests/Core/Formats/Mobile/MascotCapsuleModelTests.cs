using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsuleModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticAffineCompositionAndOriginalQuadsArePreserved(bool normals)
    {
        var model = MascotCapsuleModel.Parse(MascotModelFixture.Build(normals), TestContext.Current.CancellationToken);
        Assert.Equal(4, model.Vertices.Length);
        Assert.Equal(normals ? 4 : 0, model.Normals.Length);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (byte)i), model.Footer);
        var matrices = model.BuildStaticBoneTransforms();
        Assert.Equal(new Vector3(10, 0, 0), Vector3.Transform(Vector3.Zero, matrices[0]));
        Assert.Equal(new Vector3(10, 20, 0), Vector3.Transform(Vector3.Zero, matrices[1]));
        var document = MascotCapsuleGeometryWriter.BuildDocument(model, "fixture", token: TestContext.Current.CancellationToken);
        Assert.Equal(normals, document.PreserveVertexNormals);
        Assert.Equal(3, document.TriangleCount);
        var quad = Assert.Single(document.Meshes, mesh => mesh.Name.EndsWith("0011", StringComparison.Ordinal)).Primitives.Single();
        Assert.Equal([0, 1, 2, 2, 1, 3], quad.Indices);
        Assert.Equal(new Vector3(8, 22, 0), quad.Vertices[3].Position);
        Assert.Equal([0, 1, 2, 3], model.Polygons[1].Indices);
        Assert.Equal(17, model.Polygons[1].Material);
    }

    [Fact]
    public void EveryTruncationAndExtraPayloadByteIsRejected()
    {
        var source = MascotModelFixture.Build();
        for (var size = 0; size < source.Length; size++)
        {
            Assert.Throws<InvalidDataException>(() => MascotCapsuleModel.Parse(source.AsSpan(0, size), TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => MascotCapsuleModel.Parse([.. source, 0], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CountsParentsIndicesAndBitWidthsAreBoundedBeforeUse()
    {
        var source = MascotModelFixture.Build();
        var model = MascotCapsuleModel.Parse(source, TestContext.Current.CancellationToken);
        foreach (var change in new (int Bit, int Width, int Value)[]
                 {
                     (8 * 8, 16, 65535), (14 * 8, 16, 0), (22 * 8, 16, 2), (30 * 8, 16, 0),
                     (model.VertexOffset * 8, 8, 63),
                     (model.NormalOffset * 8 + 7, 3, 7),
                     (model.PolygonOffset * 8 + 8, 8, 17),
                     (model.Polygons[0].BitOffset, 8, 8),
                     (model.Polygons[0].BitOffset + 8, 3, 4),
                     ((model.Bones[0].Offset + 2) * 8, 16, -2),
                     ((model.Bones[1].Offset + 2) * 8, 16, 1),
                     (model.Bones[1].Offset * 8, 16, 3)
                 })
        {
            Assert.Throws<InvalidDataException>(() => MascotCapsuleModel.Parse(MascotModelFixture.ReplaceBits(source, change.Bit, change.Width, change.Value), TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void OpaqueFooterAndPaddingAreRetainedWithoutIntegrityClaims()
    {
        var source = MascotModelFixture.Build();
        source[^1] ^= 255;
        var model = MascotCapsuleModel.Parse(source, TestContext.Current.CancellationToken);
        Assert.Equal(source[^20..], model.Footer);
        var pad = model.SectionPadding[^1];
        Assert.True(pad.BitCount > 0);
        var changed = MascotCapsuleModel.Parse(MascotModelFixture.ReplaceBits(source, pad.BitOffset, pad.BitCount, 1), TestContext.Current.CancellationToken);
        Assert.Equal(1, changed.SectionPadding[^1].Value);
    }

    [Fact]
    public void IndexedTextureKeepsDuplicateRgbOpaqueExceptForIndexZero()
    {
        var texture = MascotCapsuleTexture.Parse(MascotModelFixture.Bmp());
        Assert.Equal(new byte[] { 0, 1, 1, 0 }, texture.Indices);
        Assert.Equal(new byte[] { 0, 255, 255, 0 }, texture.DecodeRgba(true).Where((_, index) => index % 4 == 3));
        Assert.All(texture.DecodeRgba(false).Where((_, index) => index % 4 == 3), alpha => Assert.Equal(255, alpha));
        var model = MascotCapsuleModel.Parse(MascotModelFixture.Build(), TestContext.Current.CancellationToken);
        var document = MascotCapsuleGeometryWriter.BuildDocument(model, "textured", texture, token: TestContext.Current.CancellationToken);
        Assert.Equal(2, document.Textures.Count);
        Assert.All(document.Textures, value =>
        {
            Assert.True(value.NearestFilter);
            Assert.Equal(ModelTextureWrap.ClampToEdge, value.WrapU);
        });
        var quad = document.Meshes.Single(mesh => mesh.Name.EndsWith("0011", StringComparison.Ordinal)).Primitives.Single();
        Assert.Equal(new Vector2(1, 1), quad.Vertices[3].TexCoord); // No half-texel vertex offset.
    }

    /// <summary>Shared expansion preserves straight alpha, duplicate colors and hidden RGB without mutating its inputs.</summary>
    /// <param name="colorKey">Whether the original index-zero color-key rule is requested.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexedExpansionPreservesStraightRgbaAndBorrowedInputs(bool colorKey)
    {
        byte[] indices = [0, 1, 0];
        byte[] palette = [37, 81, 123, 201, 37, 81, 123, 255];
        var originalIndices = indices.ToArray();
        var originalPalette = palette.ToArray();
        byte[] expected = [37, 81, 123, colorKey ? (byte)0 : (byte)201,
            37, 81, 123, 255, 37, 81, 123, colorKey ? (byte)0 : (byte)201];
        var texture = new MascotCapsuleTexture(3, 1, indices, palette);

        Assert.Equal(expected, texture.DecodeRgba(colorKey, TestContext.Current.CancellationToken));
        Assert.Equal(expected, texture.DecodeRgba(colorKey));
        Assert.Equal(originalPalette, palette);
        Assert.Equal(originalIndices, indices);
        Assert.Equal(originalPalette[..4], texture.DecodeRgba(false)[..4]);
    }

    /// <summary>Unused partial palette tails remain accepted instead of becoming a new Shared-shape rejection.</summary>
    /// <param name="tailLength">The number of unused bytes following the sole complete palette entry.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void UnreferencedPartialPaletteTailRemainsCompatible(int tailLength)
    {
        byte[] indices = [0];
        byte[] color = [17, 29, 43, 211];
        byte[] keyed = [17, 29, 43, 0];
        var palette = color.Concat(Enumerable.Repeat((byte)97, tailLength)).ToArray();
        var originalPalette = palette.ToArray();
        var texture = new MascotCapsuleTexture(1, 1, indices, palette);

        Assert.Equal(color, texture.DecodeRgba(false, TestContext.Current.CancellationToken));
        Assert.Equal(keyed, texture.DecodeRgba(true, TestContext.Current.CancellationToken));
        Assert.Equal(originalPalette, palette);
    }

    /// <summary>Manually constructed invalid records retain their old missing-entry exception in both overloads.</summary>
    /// <param name="paletteLength">Zero, incomplete, or insufficient complete palette storage.</param>
    /// <param name="index">The missing original byte-index identity.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(5, 1)]
    [InlineData(4, 255)]
    public void MissingReferencedPaletteEntryRetainsLegacyException(int paletteLength, byte index)
    {
        byte[] indices = [index];
        var palette = Enumerable.Repeat((byte)173, paletteLength).ToArray();
        var originalPalette = palette.ToArray();
        var texture = new MascotCapsuleTexture(1, 1, indices, palette);

        Assert.Throws<ArgumentOutOfRangeException>(() => texture.DecodeRgba(false));
        Assert.Throws<ArgumentOutOfRangeException>(() => texture.DecodeRgba(true, TestContext.Current.CancellationToken));
        Assert.Equal(originalPalette, palette);
        Assert.Equal(index, Assert.Single(indices));
    }

    /// <summary>Empty manual records continue ignoring unused palette shape and dimensions.</summary>
    [Fact]
    public void EmptyManualTextureRetainsLegacyConversionBehavior()
    {
        byte[] indices = [];
        byte[] palette = [17, 29, 43];
        var texture = new MascotCapsuleTexture(-1, 0, indices, palette);
        Assert.Empty(texture.DecodeRgba(false));
        Assert.Empty(texture.DecodeRgba(true, TestContext.Current.CancellationToken));
        Assert.Empty(new MascotCapsuleTexture(0, -1, indices, null!).DecodeRgba(true));
    }

    /// <summary>Explicit cancellation rejects expansion without publishing or mutating borrowed source buffers.</summary>
    [Fact]
    public void CanceledIndexedExpansionRetainsBorrowedBuffers()
    {
        byte[] palette = [17, 29, 43, 255, 71, 89, 107, 255];
        var indices = Enumerable.Repeat((byte)1, 2048).ToArray();
        var originalPalette = palette.ToArray();
        var originalIndices = indices.ToArray();
        var texture = new MascotCapsuleTexture(2048, 1, indices, palette);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        var failure = Assert.Throws<OperationCanceledException>(() => texture.DecodeRgba(true, canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(originalPalette, palette);
        Assert.Equal(originalIndices, indices);
    }

    [Fact]
    public void PatternIndexMapsToItsOwnBitAndCancellationPrecedesParsing()
    {
        Assert.True(MascotCapsuleGeometryWriter.IsPatternVisible(0, 0));
        Assert.False(MascotCapsuleGeometryWriter.IsPatternVisible(1, 1));
        Assert.True(MascotCapsuleGeometryWriter.IsPatternVisible(1, 2));
        Assert.True(MascotCapsuleGeometryWriter.IsPatternVisible(6, 64));
        Assert.Throws<OperationCanceledException>(() => MascotCapsuleModel.Parse([], new CancellationToken(true)));
    }
}
