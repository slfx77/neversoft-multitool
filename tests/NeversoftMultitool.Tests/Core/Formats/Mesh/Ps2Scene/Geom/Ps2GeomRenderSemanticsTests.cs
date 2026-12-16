using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2GeomRenderSemanticsTests
{
    [Fact]
    public void OrderWorldzoneLeavesForDraw_UsesRenderGroupThenOriginalLeafIndex()
    {
        var overlay = MakeLeaf(12, 0x44);
        var wear = MakeLeaf(6, 0x44);
        var baseLayer = MakeLeaf(5);

        var ordered = Ps2GeomRenderSemantics.OrderWorldzoneLeavesForDraw([overlay, wear, baseLayer]);

        Assert.Equal([2, 1, 0], ordered.Select(static item => item.LeafIndex).ToArray());
        Assert.Equal([0, 1, 2], ordered.Select(static item => item.DrawIndex).ToArray());
    }

    [Fact]
    public void ClassifyWorldzoneAlphaMode_IgnoresArefWhenAlphaTestIsDisabled()
    {
        var leaf = MakeLeaf(alpha: 0x0A, test: 0x10);

        Assert.Equal("OPAQUE", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(leaf));
    }

    [Fact]
    public void ClassifyWorldzoneAlphaMode_PrefersBlendEquationOverAlphaTestCutout()
    {
        var leaf = MakeLeaf(alpha: 0x44, test: 0x5001B);

        Assert.Equal("BLEND", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(leaf));
    }

    [Fact]
    public void ClassifyWorldzoneAlphaMode_MapsFixedStandardBlendByFixThreshold()
    {
        var lowFix = MakeLeaf(alpha: 0x64UL | (32UL << 32));
        var highFix = MakeLeaf(alpha: 0x64UL | (128UL << 32));

        Assert.Equal("BLEND", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(lowFix));
        Assert.Equal("OPAQUE", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(highFix));
    }

    [Fact]
    public void ClassifyWorldzoneAlphaMode_DoesNotMaskFramebufferOnlyAlphaTestFailure()
    {
        var framebufferOnlyFailure = MakeLeaf(alpha: 0x0A, test: MakeTest(6, 32, 1));
        var keepFailure = MakeLeaf(alpha: 0x0A, test: MakeTest(6, 32));

        Assert.Equal("OPAQUE", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(framebufferOnlyFailure));
        Assert.Equal("MASK", Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(keepFailure));
    }

    [Fact]
    public void ComputeAlphaMaskCutoff_UsesExclusiveThresholdForGreaterThanAlphaTest()
    {
        // Cutoffs live in the exported-PNG alpha domain (GS alpha ×255/128),
        // so AREF scales by /128, not /255 (two-domain rule).
        Assert.Equal(32 / 128f, Ps2GeomRenderSemantics.ComputeAlphaMaskCutoff(MakeTest(5, 32)));
        Assert.Equal(33 / 128f, Ps2GeomRenderSemantics.ComputeAlphaMaskCutoff(MakeTest(6, 32)));
    }

    [Fact]
    public void BlendUsesSourceAlpha_DetectsBlendFactorSource()
    {
        Assert.True(Ps2GeomRenderSemantics.BlendUsesSourceAlpha(0x44));
        Assert.False(Ps2GeomRenderSemantics.BlendUsesSourceAlpha(0x54));
        Assert.False(Ps2GeomRenderSemantics.BlendUsesSourceAlpha(0x64));
        Assert.True(Ps2GeomRenderSemantics.UsesFixedSourceAlphaBlend(0x64));
        Assert.False(Ps2GeomRenderSemantics.UsesFixedSourceAlphaBlend(0x44));
    }

    [Fact]
    public void TryGetDestinationAlphaSourceMaskMode_DetectsForwardAndInverseMasks()
    {
        Assert.True(Ps2GeomRenderSemantics.TryGetDestinationAlphaSourceMaskMode(0x54, out var forwardInvert));
        Assert.False(forwardInvert);

        Assert.True(Ps2GeomRenderSemantics.TryGetDestinationAlphaSourceMaskMode(0x11, out var inverseInvert));
        Assert.True(inverseInvert);

        Assert.False(Ps2GeomRenderSemantics.TryGetDestinationAlphaSourceMaskMode(0x44, out _));
    }

    [Fact]
    public void WritesFramebufferAlpha_DetectsFrameAlphaWriteMask()
    {
        Assert.True(Ps2GeomRenderSemantics.WritesFramebufferAlpha(MakeLeaf(frame: 0)));
        Assert.True(Ps2GeomRenderSemantics.WritesFramebufferAlpha(MakeLeaf(frame: MakeFrame(0x00FFFFFF))));
        Assert.False(Ps2GeomRenderSemantics.WritesFramebufferAlpha(MakeLeaf(frame: MakeFrame(0xFF000000))));
    }

    [Theory]
    [InlineData(5, 1, 0, true, true)]
    [InlineData(6, 0, 0, true, true)]
    // Depth alone is kept of the failed texels, so no colour shows.
    [InlineData(5, 1, 2, true, true)]
    // Failed texels still reach the picture.
    [InlineData(5, 1, 1, true, false)]
    // Every texel passes.
    [InlineData(5, 0, 0, true, false)]
    // The alpha comes from the corners, not from the picture.
    [InlineData(5, 1, 0, false, false)]
    public void LeavesOutTransparentTexels_FollowsTheAlphaTest(int atst, int aref, int afail, bool usesPictureAlpha, bool expected)
    {
        var leaf = MakeLeaf(test: MakeTest(atst, aref, afail), tex0: usesPictureAlpha ? 1UL << 34 : 0);

        Assert.Equal(expected, Ps2GeomRenderSemantics.LeavesOutTransparentTexels(leaf));
    }

    private static Ps2GeomLeaf MakeLeaf(
        uint groupChecksum = 0,
        ulong alpha = 0x0A,
        ulong test = 0,
        ulong frame = 0,
        bool isBillboard = false,
        ulong tex0 = 0)
    {
        return new Ps2GeomLeaf
        {
            Checksum = 0,
            TextureChecksum = 0,
            GroupChecksum = groupChecksum,
            BoundingSphere = Vector4.Zero,
            Vertices =
            [
                new Ps2Vertex(Vector3.Zero, Vector3.UnitZ, 128, 128, 128, 128, 0, 0, true, true, true, false),
                new Ps2Vertex(Vector3.UnitX, Vector3.UnitZ, 128, 128, 128, 128, 1, 0, true, true, true, false),
                new Ps2Vertex(Vector3.UnitY, Vector3.UnitZ, 128, 128, 128, 128, 0, 1, true, true, true, false)
            ],
            DmaAlpha1 = alpha,
            DmaTest1 = test,
            DmaFrame1 = frame,
            DmaTex0 = tex0,
            IsBillboard = isBillboard
        };
    }

    private static ulong MakeFrame(uint fbmsk)
    {
        return (ulong)fbmsk << 32;
    }

    private static ulong MakeTest(int atst, int aref, int afail = 0)
    {
        return 0x1UL |
               ((ulong)(atst & 0x7) << 1) |
               ((ulong)(aref & 0xFF) << 4) |
               ((ulong)(afail & 0x3) << 12);
    }
}