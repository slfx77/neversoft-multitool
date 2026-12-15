using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class SoftwareRasterizerTests
{
    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 110)]
    public void WiiOverlay_UsesSecondUvAndAcceptsEqualDepth(bool perspective, byte expectedRed)
    {
        var image = new DecodedImage(2, 1, new byte[] { 0, 0, 0, 255, 110, 0, 0, 255 });
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            TextureData = [0, 0, 0, 255],
            TextureWidth = 1,
            TextureHeight = 1,
            WiiOverlay = new WiiGxOverlayRaster([], image, false)
        };
        var triangle = new RenderTriangle
        {
            Sx1 = 2f,
            Sy2 = 2f,
            Z0 = 1f,
            Z1 = 0.5f,
            Z2 = 0.25f,
            R0 = 1f,
            R1 = 1f,
            R2 = 1f,
            A0 = 1f,
            A1 = 1f,
            A2 = 1f,
            OverlayUvs = new WiiOverlayUvs(Vector2.Zero, Vector2.UnitX, Vector2.UnitX, perspective)
        };
        var pixels = new byte[4];
        // Pixel centre has screen weights (1/2,1/4,1/4) and reciprocal depth 11/16.
        float[] depth = [11f / 16f];
        SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [submesh]);
        Assert.Equal([expectedRed, (byte)0, (byte)0, (byte)255], pixels);
    }

    [Fact]
    public void RasterizeTriangle_TexturedOverbrightColorModulatesInLinearSpace()
    {
        var pixels = new byte[4];
        var depth = new[] { float.NegativeInfinity };
        var modulation = PsxGeometryHelpers.DisplayRgbToLinear(
            new Vector4(144f / 128f, 144f / 128f, 144f / 128f, 1f),
            true);
        var triangle = new RenderTriangle
        {
            Sx0 = 0f,
            Sy0 = 0f,
            Z0 = 1f,
            Sx1 = 0f,
            Sy1 = 2f,
            Z1 = 1f,
            Sx2 = 2f,
            Sy2 = 0f,
            Z2 = 1f,
            R0 = modulation.X,
            G0 = modulation.Y,
            B0 = modulation.Z,
            A0 = 1f,
            R1 = modulation.X,
            G1 = modulation.Y,
            B1 = modulation.Z,
            A1 = 1f,
            R2 = modulation.X,
            G2 = modulation.Y,
            B2 = modulation.Z,
            A2 = 1f,
            HasVertexColors = true,
            FlatShade = 1f
        };
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            TextureData = [131, 131, 131, 255],
            TextureWidth = 1,
            TextureHeight = 1
        };

        SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [submesh]);

        Assert.InRange(pixels[0], 143, 144);
        Assert.InRange(pixels[1], 143, 144);
        Assert.InRange(pixels[2], 143, 144);
        Assert.Equal(255, pixels[3]);
    }

    [Fact]
    public void RasterizeTriangle_MaskedMaterialWithZeroFactorAlpha_PreservesColorAndDepth()
    {
        AssertZeroAlphaFragmentIsDiscarded(0f, 1f, false);
    }

    [Fact]
    public void RasterizeTriangle_MaskedMaterialWithZeroVertexAlpha_PreservesColorAndDepth()
    {
        AssertZeroAlphaFragmentIsDiscarded(1f, 0f, true);
    }

    [Theory]
    [InlineData(true, 255, 63, 0)]
    [InlineData(false, 200, 50, 0)]
    public void RasterizeTriangle_UntexturedMaterial_AppliesBaseColorFactor(
        bool hasVertexColors,
        byte expectedRed,
        byte expectedGreen,
        byte expectedBlue)
    {
        var pixels = new byte[4];
        var depth = new[] { float.NegativeInfinity };
        var triangle = new RenderTriangle
        {
            Sx0 = 0f,
            Sy0 = 0f,
            Z0 = 1f,
            Sx1 = 0f,
            Sy1 = 2f,
            Z1 = 1f,
            Sx2 = 2f,
            Sy2 = 0f,
            Z2 = 1f,
            R0 = 1f,
            G0 = 1f,
            B0 = 1f,
            A0 = 1f,
            R1 = 1f,
            G1 = 1f,
            B1 = 1f,
            A1 = 1f,
            R2 = 1f,
            G2 = 1f,
            B2 = 1f,
            A2 = 1f,
            HasVertexColors = hasVertexColors,
            FlatShade = 1f
        };
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            BaseColorR = 1f,
            BaseColorG = 0.25f,
            BaseColorB = 0f
        };

        SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [submesh]);

        Assert.Equal([expectedRed, expectedGreen, expectedBlue, (byte)255], pixels);
    }

    /// <summary>A logo on a shirt lies at the depth of the cloth. It is drawn once, and the cloth shows through and around it.</summary>
    [Theory]
    [InlineData(0.25f, TextureWrapMode.CLAMP_TO_EDGE, 127, 127)]
    [InlineData(1.25f, TextureWrapMode.CLAMP_TO_EDGE, 0, 255)]
    [InlineData(1.25f, TextureWrapMode.REPEAT, 127, 127)]
    [InlineData(1.75f, TextureWrapMode.MIRRORED_REPEAT, 127, 127)]
    [InlineData(1.25f, TextureWrapMode.MIRRORED_REPEAT, 0, 255)]
    public void ABlendedLayerIsMixedWithTheSolidSurfaceAtItsDepth(float u, TextureWrapMode wrap, byte red, byte green)
    {
        var cloth = new RenderSubmesh { Positions = [], Triangles = [], BaseColorR = 0f, BaseColorB = 0f };
        // The left half is red and half transparent. The right half is empty.
        var logo = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            TextureData = [255, 0, 0, 128, 0, 0, 0, 0],
            TextureWidth = 2,
            TextureHeight = 1,
            AlphaMode = 2,
            IsUnlit = true,
            WrapU = wrap
        };
        var triangles = new List<RenderTriangle> { Triangle(1, u, false), Triangle(0, 0f, true) };
        var pixels = new byte[4];
        var depth = new[] { float.NegativeInfinity };

        foreach (var triangle in RenderOrder.Of(triangles, [cloth, logo]))
        {
            SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [cloth, logo]);
        }

        Assert.InRange(pixels[0], red == 0 ? 0 : red - 1, red + 1);
        Assert.InRange(pixels[1], green - 1, green == 255 ? 255 : green + 1);
        Assert.Equal((0, 255), (pixels[2], pixels[3]));
        Assert.Equal(1f, depth[0]);
    }

    private static RenderTriangle Triangle(int submesh, float u, bool hasVertexColors) => new()
    {
        Sy1 = 2f,
        Sx2 = 2f,
        Z0 = 1f,
        Z1 = 1f,
        Z2 = 1f,
        U0 = u,
        U1 = u,
        U2 = u,
        R0 = 1f, G0 = 1f, B0 = 1f, A0 = 1f,
        R1 = 1f, G1 = 1f, B1 = 1f, A1 = 1f,
        R2 = 1f, G2 = 1f, B2 = 1f, A2 = 1f,
        HasVertexColors = hasVertexColors,
        FlatShade = 1f,
        SubmeshIndex = submesh
    };

    private static void AssertZeroAlphaFragmentIsDiscarded(
        float baseColorAlpha,
        float vertexAlpha,
        bool hasVertexColors)
    {
        byte[] pixels = [11, 22, 33, 44];
        var depth = new[] { float.NegativeInfinity };
        var triangle = new RenderTriangle
        {
            Sx0 = 0f,
            Sy0 = 0f,
            Z0 = 1f,
            Sx1 = 0f,
            Sy1 = 2f,
            Z1 = 1f,
            Sx2 = 2f,
            Sy2 = 0f,
            Z2 = 1f,
            R0 = 1f,
            G0 = 1f,
            B0 = 1f,
            A0 = vertexAlpha,
            R1 = 1f,
            G1 = 1f,
            B1 = 1f,
            A1 = vertexAlpha,
            R2 = 1f,
            G2 = 1f,
            B2 = 1f,
            A2 = vertexAlpha,
            HasVertexColors = hasVertexColors,
            FlatShade = 1f
        };
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            TextureData = [255, 255, 255, 255],
            TextureWidth = 1,
            TextureHeight = 1,
            BaseColorA = baseColorAlpha,
            AlphaMode = 1,
            AlphaCutoff = 0.5f
        };

        SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [submesh]);

        Assert.Equal([11, 22, 33, 44], pixels);
        Assert.Equal(float.NegativeInfinity, depth[0]);
    }
}
