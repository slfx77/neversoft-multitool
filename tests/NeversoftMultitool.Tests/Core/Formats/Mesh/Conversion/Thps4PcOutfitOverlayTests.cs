using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps4PcOutfitOverlayTests
{
    private static readonly Rgba32 Base = new(10, 20, 30, 173);
    private static readonly Rgba32 Red = new(255, 0, 0, 255);
    private static readonly Rgba32 Green = new(0, 255, 0, 255);

    [Theory]
    [InlineData(XbxPass.Wrap, 255, 0)]
    [InlineData(XbxPass.Clamp, 0, 255)]
    public void UsesOverlayUvsAndOriginalAddressingOnlyOnCoveredTexels(uint address, int r, int g)
    {
        var mesh = Mesh([1.25f]);
        var layer = Png(2, 1, [Red, Green]);
        var result = Assert.Single(Thps4PcOutfitOverlay.Bake(Material(address), BasePng(), _ => layer, [mesh],
            TestContext.Current.CancellationToken));

        Assert.Equal(1, result.CompositedCount);
        Assert.Null(result.Triangles);
        using var image = Image.Load<Rgba32>(result.Png);
        Assert.Equal(new Rgba32((byte)r, (byte)g, 0, Base.A), image[0, 0]);
        Assert.Equal(Base, image[3, 3]);
    }

    [Fact]
    public void ConflictingArtworkSplitsFacesAcrossVariantsAndCompatibleFacesReuseTheFirst()
    {
        var mesh = Mesh([0.25f, 0.75f, 0.25f]);
        var layer = Png(2, 1, [Red, Green]);
        var result = Thps4PcOutfitOverlay.Bake(Material(0), BasePng(), _ => layer, [mesh],
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Count);
        Assert.Equal(new ushort[] { 0, 1, 2, 6, 7, 8 }, result[0].Triangles![mesh]);
        Assert.Equal(new ushort[] { 3, 4, 5 }, result[1].Triangles![mesh]);
        using var first = Image.Load<Rgba32>(result[0].Png);
        using var second = Image.Load<Rgba32>(result[1].Png);
        Assert.Equal(new Rgba32(255, 0, 0, Base.A), first[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, Base.A), second[0, 0]);
    }

    [Fact]
    public void TransparentPlaceholderReturnsTheOriginalTextureWithoutSplittingGeometry()
    {
        var basePng = BasePng();
        var layer = Png(1, 1, [new Rgba32(255, 255, 255, 0)]);
        var result = Assert.Single(Thps4PcOutfitOverlay.Bake(Material(0), basePng, _ => layer, [Mesh([0.25f, 0.75f])],
            TestContext.Current.CancellationToken));
        Assert.Same(basePng, result.Png);
        Assert.Equal(0, result.CompositedCount);
        Assert.Null(result.Triangles);
    }

    [Fact]
    public void RejectsUnboundedSingleFaceCoverageBeforeRasterizing()
    {
        var mesh = Mesh([0.25f]);
        mesh.Vertices[2].TexCoord = new Vector2(0, 1e12f);
        var layer = Png(2, 1, [Red, Green]);
        var error = Assert.Throws<InvalidDataException>(() =>
            Thps4PcOutfitOverlay.Bake(Material(0), BasePng(), _ => layer, [mesh], TestContext.Current.CancellationToken));
        Assert.Contains("span", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static XbxMaterial Material(uint address) => new()
    {
        NumPasses = 2,
        Passes = [new XbxPass { TextureChecksum = 1 }, new XbxPass { TextureChecksum = 2, BlendMode = 5, UAddressing = address }]
    };

    private static XbxMesh Mesh(float[] overlayUs)
    {
        var vertices = new List<XbxVertex>();
        var extra = new List<Vector2>();
        Vector2[] baseUvs = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY];
        foreach (var u in overlayUs)
        {
            foreach (var uv in baseUvs)
            {
                vertices.Add(new XbxVertex { Position = new Vector3(uv, 0), TexCoord = uv });
                extra.Add(new Vector2(u, 0.5f));
            }
        }

        return new XbxMesh
        {
            Vertices = vertices.ToArray(),
            ExtraTexCoords = [extra.ToArray()],
            FaceIndices = Enumerable.Range(0, vertices.Count).Select(i => (ushort)i).ToArray(),
            IsPreTriangulated = true
        };
    }

    private static byte[] BasePng() => Png(4, 4, Enumerable.Repeat(Base, 16).ToArray());

    private static byte[] Png(int width, int height, Rgba32[] pixels)
    {
        using var image = Image.LoadPixelData<Rgba32>(pixels, width, height);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }
}
