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

    [Fact]
    public void ASheetThatTakesOnePointOfAPictureIsOneColor()
    {
        // V 2.0 on every corner is the seam between the picture's last row and its first: any rounding in between speckles.
        const int size = 64;
        var pixels = new byte[size * size * 4];
        var depth = new float[size * size];
        Array.Fill(depth, float.NegativeInfinity);
        var triangle = new RenderTriangle
        {
            Sx0 = -3.3f,
            Sy0 = -2.7f,
            Z0 = 0.013f,
            Sx1 = 130.1f,
            Sy1 = 11.9f,
            Z1 = 0.0071f,
            Sx2 = 17.3f,
            Sy2 = 141.7f,
            Z2 = 0.0032f,
            V0 = 2f,
            V1 = 2f,
            V2 = 2f,
            IsPerspective = true,
            IsDoubleSided = true,
            FlatShade = 1f
        };
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            TextureData = [255, 255, 255, 255, 0, 0, 0, 255],
            TextureWidth = 1,
            TextureHeight = 2,
            IsNearestFiltered = true
        };

        SoftwareRasterizer.RasterizeTriangle(pixels, depth, size, size, triangle, [submesh]);

        var drawn = Enumerable.Range(0, size * size).Where(pixel => pixels[pixel * 4 + 3] != 0).ToArray();
        Assert.True(drawn.Length > 1000);
        Assert.All(drawn, pixel => Assert.InRange(pixels[pixel * 4], (byte)254, (byte)255));
    }

    [Fact]
    public void AGroundSheetThatPassesUnderTheEyeHasNoHoles()
    {
        // The Airport runway's triangle that single precision ruled holes into, from the camera that showed them.
        const int width = 550;
        const int height = 310;
        var pose = new ViewPose(new Vector3(-14000f, 900f, -9000f), 180f, -25f, 65f, width, height);
        var ground = new RenderTriangle
        {
            Sx0 = -17904f,
            Sy0 = -1238f,
            Z0 = -1701f,
            Sx1 = -15822f,
            Sy1 = -1237f,
            Z1 = -3394f,
            Sx2 = -25643f,
            Sy2 = -1237f,
            Z2 = -12770f,
            IsDoubleSided = true,
            FlatShade = 1f
        };
        var pixels = new byte[width * height * 4];
        var depth = new float[width * height];
        Array.Fill(depth, float.NegativeInfinity);

        foreach (var part in PerspectiveProjector.Project([ground], pose, width, height, 4.7f))
        {
            SoftwareRasterizer.RasterizeTriangle(pixels, depth, width, height, part);
        }

        var drawn = 0;
        for (var row = 0; row < height; row++)
        {
            var filled = Enumerable.Range(0, width).Where(x => !float.IsNegativeInfinity(depth[row * width + x])).ToArray();
            drawn += filled.Length;
            Assert.True(filled.Length == 0 || filled[^1] - filled[0] + 1 == filled.Length, $"Row {row} has holes.");
        }

        Assert.True(drawn > 5000, $"Only {drawn} pixels were drawn.");
    }

    [Theory]
    [InlineData(false, 128)]
    [InlineData(true, 0)]
    public void ACameraViewMixesTexelsUnlessTheMaterialAsksNotTo(bool isNearest, byte expected)
    {
        var pixels = new byte[4];
        float[] depth = [float.NegativeInfinity];
        var triangle = Triangle(0, 0.5f, false);
        triangle.IsPerspective = true;
        var submesh = new RenderSubmesh
        {
            Positions = [],
            Triangles = [],
            IsUnlit = true,
            TextureData = [255, 255, 255, 255, 0, 0, 0, 255],
            TextureWidth = 2,
            TextureHeight = 1,
            IsNearestFiltered = isNearest
        };

        SoftwareRasterizer.RasterizeTriangle(pixels, depth, 1, 1, triangle, [submesh]);

        Assert.InRange(pixels[0], Math.Max(0, expected - 1), expected + 1);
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
