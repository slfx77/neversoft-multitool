using System.Numerics;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SharpGLTF.Scenes;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class GlbModelLoaderImageTests
{
    // Literal two-row samples include linear gAMA, colored transparent pixels and
    // values on both sides of RGBA16-to-RGBA8 rounding boundaries.
    private const string Rgba8 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAABGdBTUEAAYagMeiWXwAAABpJREFUeJxj4BKRYxDRsGlg+M/A8J+RifkfABw3BDcoe7yyAAAAAElFTkSuQmCC";
    private const string Rgba16 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAYAAAAiJtFnAAAABGdBTUEAAYagMeiWXwAAACVJREFUeJwVx0ERADAIwLCiAFA8lFNu+QXAYCbiOfy5imZWde8ewkANVUAgthUAAAAASUVORK5CYII=";
    private const string Indexed = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACAgMAAAAP2OW3AAAABGdBTUEAAYagMeiWXwAAAAxQTFRFChQeFCg8/wAAAQIDAtOOngAAAAR0Uk5TAID//puHX3MAAAAMSURBVHicYxBg2AAAAOQAwSeo6FcAAAAASUVORK5CYII=";
    private const string Animated = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAABAAAAAQAAAAAAAAAAAAEAZAAAg0U8LgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC";

    [Theory]
    [InlineData(Rgba8)]
    [InlineData(Rgba16)]
    [InlineData(Indexed)]
    public void Load_EmbeddedPngRetainsExactRootPixelsAndMaterial(string encoded)
    {
        AssertTexture(Convert.FromBase64String(encoded));
    }

    [Fact]
    public void Load_EmbeddedJpegRetainsRootPixelsAndDimensions()
    {
        // Use one gray color so JPEG codec rounding does not obscure the route check.
        using var image = new Image<Rgba32>(2, 2, new Rgba32(128, 128, 128, 255));
        using var encoded = new MemoryStream();
        image.SaveAsJpeg(encoded);
        AssertTexture(encoded.ToArray());
    }

    [Fact]
    public void Load_ValidAnimatedTexturePublishesOnlyDefaultImagePixels()
    {
        var png = Convert.FromBase64String(Animated);
        using var legacy = SixLabors.ImageSharp.Image.Load<Rgba32>(png);
        Assert.Equal(2, legacy.Frames.Count);

        var submesh = Assert.Single(GlbModelLoader.Load(Model(png), null, 0f).Submeshes);

        Assert.Equal(1, submesh.TextureWidth);
        Assert.Equal(1, submesh.TextureHeight);
        Assert.Equal(new byte[] { 20, 40, 60, 128 }, submesh.TextureData);
        Assert.Equal(new Rgba32(20, 40, 60, 128), legacy[0, 0]);
    }

    [Fact]
    public void Load_MalformedLaterApngFrameFailsWithoutChangingSource()
    {
        // First frame is valid; the second fcTL declares width zero with a valid CRC.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAAAAAAAAQAAAAAAAAAAAAEAZAAAVKe8dgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC");
        var original = png.ToArray();
        var model = Model(png);

        Assert.Throws<InvalidDataException>(() => GlbModelLoader.Load(model, null, 0f));

        Assert.Equal(original, png);
        AssertTexture(Convert.FromBase64String(Rgba8));
    }

    [Theory]
    [InlineData(true, true, 20, 40, 60)]
    [InlineData(true, false, 20, 40, 60)]
    [InlineData(false, true, 136, 136, 136)]
    [InlineData(false, false, 136, 136, 136)]
    public void Rasterize_LoadedUnlitMaterialPreservesBaseColor(bool textured, bool hasNormals,
        int expectedRed, int expectedGreen, int expectedBlue)
    {
        var texture = textured ? Convert.FromBase64String(Animated) : null;
        var scene = GlbModelLoader.Load(Model(texture, unlit: true), null, 0f);
        Assert.True(Assert.Single(scene.Submeshes).IsUnlit);
        var triangle = new RenderTriangle
        {
            Sy1 = 2,
            Sx2 = 2,
            Z0 = 1,
            Z1 = 1,
            Z2 = 1,
            HasNormals = hasNormals,
            Ny0 = 1,
            Ny1 = 1,
            Ny2 = 1,
            FlatShade = 0.2f
        };
        var pixels = new byte[4];
        SoftwareRasterizer.RasterizeTriangle(pixels, [float.NegativeInfinity], 1, 1, triangle, scene.Submeshes);

        Assert.InRange((int)pixels[0], expectedRed - 1, expectedRed);
        Assert.InRange((int)pixels[1], expectedGreen - 1, expectedGreen);
        Assert.InRange((int)pixels[2], expectedBlue - 1, expectedBlue);
        Assert.Equal(255, pixels[3]);
    }

    private static void AssertTexture(byte[] encoded)
    {
        var original = encoded.ToArray();
        using var legacy = SixLabors.ImageSharp.Image.Load<Rgba32>(encoded);
        var expected = new byte[legacy.Width * legacy.Height * 4];
        legacy.CopyPixelDataTo(expected);
        var model = Model(encoded);

        var submesh = Assert.Single(GlbModelLoader.Load(model, null, 0f).Submeshes);

        Assert.Equal(legacy.Width, submesh.TextureWidth);
        Assert.Equal(legacy.Height, submesh.TextureHeight);
        Assert.Equal(expected, submesh.TextureData);
        Assert.Equal(original, encoded);
        Assert.Equal(1, submesh.AlphaMode);
        Assert.Equal(0.25f, submesh.AlphaCutoff);
        Assert.True(submesh.IsDoubleSided);
        Assert.Equal(new[] { 0, 1, 2 }, submesh.Triangles);
        Assert.Equal(new[] { 0f, 0f, 1f, 0f, 0f, 1f }, submesh.TexCoords);
        Array.Fill(encoded, (byte)0xCC);
        Assert.Equal(expected, submesh.TextureData);
    }

    private static ModelRoot Model(byte[]? encoded, bool unlit = false)
    {
        var material = new MaterialBuilder("material");
        if (unlit)
        {
            material.WithUnlitShader();
        }
        material.WithBaseColor(encoded is null ? new Vector4(0.25f, 0.25f, 0.25f, 1) : Vector4.One)
            .WithDoubleSide(true)
            .WithAlpha(SharpGLTF.Materials.AlphaMode.MASK, 0.25f);
        if (encoded is not null)
        {
            material.WithChannelImage(KnownChannel.BaseColor, new MemoryImage(encoded));
        }
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>("triangle");
        mesh.UsePrimitive(material).AddTriangle(
            Vertex(Vector3.Zero, Vector2.Zero),
            Vertex(Vector3.UnitX, Vector2.UnitX),
            Vertex(Vector3.UnitY, Vector2.UnitY));
        var scene = new SceneBuilder();
        scene.AddRigidMesh(mesh, Matrix4x4.Identity);
        return scene.ToGltf2();
    }

    private static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> Vertex(
        Vector3 position, Vector2 uv) => new(new VertexPositionNormal(position, Vector3.UnitZ),
        new VertexTexture1(uv));
}
