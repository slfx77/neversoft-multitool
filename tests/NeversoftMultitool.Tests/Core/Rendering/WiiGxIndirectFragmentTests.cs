// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class WiiGxIndirectFragmentTests
{
    private static readonly WiiGxTextureLod BaseMip = new(0, true);

    [Fact]
    public void StageScalesRoundAndClampBeforeLightingAndHighlight()
    {
        var bump = Image(1, 1, static (_, _) => new(128, 128, 128, 128));
        var diffuse = Image(1, 1, static (_, _) => new(100, 80, 40, 0));
        var lit = Image(64, 64, static (_, _) => new(131, 131, 131, 206));
        var program = Program([diffuse], [bump], lit);

        // Raster ×2 gives 80,180,255. The next ×2 gives 63,113,80. The lookup adds 20.
        var rgb = program.EvaluateRgb(default, default, default, default, BaseMip, BaseMip, new(40, 90, 160, 0));
        Assert.Equal(new Vector3(52, 78, 61), rgb);
        Assert.Equal(rgb, program.EvaluateRgb(default, default, default, default, BaseMip, BaseMip, new(40, 90, 160, 255)));
        var white = Image(1, 1, static (_, _) => new(255));
        Assert.Equal(new Vector3(255), Program([white], [bump], white).EvaluateRgb(default, default, default,
            default, BaseMip, BaseMip, new(255)));
    }

    [Fact]
    public void IndependentlyScaledAuxiliaryInputMovesTheNativeLookupByAlphaAndIntensity()
    {
        var base0 = Image(2, 1, static (_, _) => new(255));
        var base1 = Image(1, 1, static (_, _) => new(0, 0, 0, 255));
        var aux0 = Image(2, 1, static (x, _) => x == 0 ? new(128, 128, 128, 128) : new(64, 64, 64, 192));
        var aux1 = Image(1, 1, static (_, _) => new(192, 192, 192, 64));
        var lut = Image(64, 64, static (x, y) => new((4 * x + 8 * y) & 255, (4 * x + 8 * y) & 255,
            (4 * x + 8 * y) & 255, 0));
        var scaled = Program([base0, base1], [aux0, aux1], lut, scale: 1, matrixScale: 15);
        var direct = Program([base0, base1], [aux0, aux1], lut, scale: 0, matrixScale: 15);
        var nextMip = new WiiGxTextureLod(16, true);

        Vector3 Shade(WiiGxIndirectFragment program, WiiGxTextureLod baseLod, WiiGxTextureLod bumpLod) =>
            program.EvaluateRgb(new(192, 64), new(2048, 0), new(0, 2048), new(1088, 1088),
                baseLod, bumpLod, new(255));

        // The unperturbed lookup coordinate is the center of texel (8,8). BP25 halves UV0
        // for the bump read, producing (A,I)=(144,112), then moves the lookup by (+1/4,-1/4) texel.
        Assert.Equal(new Vector3(95), Shade(scaled, BaseMip, BaseMip));
        Assert.Equal(new Vector3(92), Shade(direct, BaseMip, BaseMip));
        Assert.Equal(new Vector3(100), Shade(scaled, BaseMip, nextMip));
        Assert.Equal(Vector3.Zero, Shade(scaled, nextMip, BaseMip));
    }

    [Fact]
    public void GeneratedRuntimeLookupUsesClampAndTheSuppliedAmbient()
    {
        var lookup = WiiGxIndirectFragment.CreateLookupSampler(.25f, 0, Vector3.UnitZ);
        var color = new WiiGxTextureSampler([Image(1, 1, static (_, _) => new(255))], 0x01C0B5, 0);
        var bump = new WiiGxTextureSampler([Image(1, 1, static (_, _) => new(128))], 0x0020D5, 0);
        var program = new WiiGxIndirectFragment(color, bump, lookup, 0, 0, 17);

        var edge = program.EvaluateRgb(default, default, default, new(-4096, -4096), BaseMip, BaseMip, new(255));
        var center = program.EvaluateRgb(default, default, default, new(4096, 4096), BaseMip, BaseMip, new(255));
        Assert.Equal(new Vector3(63), edge);
        Assert.InRange(center.X, 250f, 255f);
    }

    [Fact]
    public void EdinburghStartupBuildsTheFourOriginalCoordinateLanes()
    {
        var scene = JsonNode.Parse("""
            {"neversoftWiiGxStartupLight": {"kind":"wii_gx_startup_light",
              "pitch":45,"heading":180,"ambient":0.7,"specularPower":1}}
            """);
        var lighting = WiiGxIndirectLighting.Read(scene);
        Assert.NotNull(lighting);
        // Sector AEACF124, first original tuple in retail z_edn09.
        var basis = new NgcWiiNormalBasis(new Vector3(-2090, -8841, -13633) / 16384f,
            Vector3.UnitY, new Vector3(-15927, 3841, -27) / 16384f);
        var lanes = lighting.Generate(new Vector2(0, 1f - 741f / 1024), basis, new Vector2(256), new Vector2(128));

        Assert.Equal((0, 23712), Fixed(lanes.Base));
        Assert.Equal((0, 11585), Fixed(lanes.Tangent));
        Assert.Equal((15927, 2696), Fixed(lanes.Binormal));
        Assert.Equal((4618, 123), Fixed(lanes.Lookup));
        Assert.Null(WiiGxIndirectLighting.Read(new JsonObject()));

        static (int, int) Fixed(Vector2 value) => ((int)(value.X * 128f), (int)(value.Y * 128f));
    }

    [Fact]
    public void AuxiliaryLodPrecedesTheIndirectCoordinateShift()
    {
        var images = new[]
        {
            Image(8, 8, static (_, _) => new(128)), Image(4, 4, static (_, _) => new(128)),
            Image(2, 2, static (_, _) => new(128)), Image(1, 1, static (_, _) => new(128))
        };
        var program = Program(images, images, images[3], scale: 1, matrixScale: 15);
        Assert.Equal(new WiiGxTextureLod(40, true), program.SelectAuxiliaryLod(new Vector2(4, 0), Vector2.Zero));
    }

    [Fact]
    public void NegativeMatrixProductsShiftArithmeticallyAndCoordinateAdditionWrapsAt24Bits()
    {
        var tex = Image(1, 1, static (_, _) => Vector4.One);
        var program = Program([tex], [tex], tex, matrixScale: 16);
        Assert.Equal(new WiiGxTexelCoord(-8388556, 8388552), program.LookupCoordinate(
            new(1025, -257), new(257, -257), new(8388600, -8388600), -1, 127));
        Assert.Equal(new WiiGxTexelCoord(-8388608, 8388607), new WiiGxTexelCoord(8388608, -8388609));
    }

    private static WiiGxIndirectFragment Program(DecodedImage[] color, DecodedImage[] bump, DecodedImage lookup,
        int scale = 0, int matrixScale = 17) => new(
        new WiiGxTextureSampler(color, 0x01C0B5, (uint)(color.Length - 1) << 12),
        new WiiGxTextureSampler(bump, 0x0020D5, (uint)(bump.Length - 1) << 12),
        new WiiGxTextureSampler([lookup], 0x90, 0), scale, scale, matrixScale);

    private static DecodedImage Image(int w, int h, Func<int, int, Vector4> texel)
    {
        var bytes = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = texel(x, y);
                var offset = ((h - 1 - y) * w + x) * 4;
                bytes[offset] = (byte)v.X;
                bytes[offset + 1] = (byte)v.Y;
                bytes[offset + 2] = (byte)v.Z;
                bytes[offset + 3] = (byte)v.W;
            }
        }
        return new DecodedImage(w, h, bytes);
    }
}
