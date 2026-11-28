// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneOrthographicCullingTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(0x20, false)]
    public void StableOrthographicDecisionMatchesIncreasingFiniteEyeDistances(int word, bool rejected)
    {
        var a = Screen(-48, 32);
        var b = Screen(64, 32);
        var kick = Screen(16, -48);
        Assert.Equal(rejected, ThawWorldzoneKickCulling.RejectOrthographic(a, b, kick, (uint)word));
        Assert.Equal(!rejected, ThawWorldzoneKickCulling.RejectOrthographic(b, a, kick, (uint)word));

        // The same source triangle approaches the fitted view as the eye recedes.
        // Unequal depths exercise a real perspective triple product, not a flat XY case.
        foreach (var distance in new[] { 32f, 256f, 4096f })
        {
            var p = new Vector3(-3, -2, distance - 1);
            var q = new Vector3(4, -2, distance + 2);
            var r = new Vector3(1, 3, distance + 0.5f);
            Assert.Equal(rejected, ThawWorldzoneKickCulling.Reject(p, q, r, 1, (uint)word));
            Assert.Equal(!rejected, ThawWorldzoneKickCulling.Reject(q, p, r, 1, (uint)word));
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(1, false)]
    [InlineData(0x8000, false)]
    [InlineData(0x8020, false)]
    [InlineData(0x003A0000, true)]
    [InlineData(0x003A0020, false)]
    public void OnlyKnownLowWordComparisonFlagsCanReject(int? word, bool rejected)
    {
        Assert.Equal(rejected, ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(-48, 32), Screen(64, 32), Screen(16, -48), (uint?)word));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x20)]
    public void RoundedNearCollinearAndDegenerateTrianglesRemainOnTheDrawPath(int word)
    {
        Assert.False(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(0, 0), Screen(100, 100), Screen(200, 201), (uint)word));
        Assert.False(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(0, 0), Screen(2, 0), Screen(0, 4), (uint)word)); // Area equals error bound.
        Assert.False(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(0, 0), Screen(100, 100), Screen(100, 100), (uint)word));
    }

    [Fact]
    public void AreaGuardIsTranslationInvariantAndDoesNotOverflowIntegerProducts()
    {
        Assert.True(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(int.MinValue, int.MinValue), Screen(int.MaxValue, int.MinValue),
            Screen(int.MinValue, int.MaxValue), 0x20));
        Assert.True(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(0, 0), Screen(3, 0), Screen(0, 4), 0x20));
        Assert.True(ThawWorldzoneKickCulling.RejectOrthographic(
            Screen(int.MaxValue - 4, int.MaxValue - 4), Screen(int.MaxValue - 1, int.MaxValue - 4),
            Screen(int.MaxValue - 4, int.MaxValue), 0x20));
    }

    [Theory]
    [InlineData(true, 60, true, 0, false)]
    [InlineData(true, 60, true, 0x20, true)]
    [InlineData(false, 60, true, 0, true)]
    [InlineData(true, 62, true, 0, true)]
    [InlineData(true, 60, false, 0, true)]
    public void DefaultFittedRendererUsesTheSharedSourceEligibility(
        bool staticLevel, int dispatch, bool singleSided, int word, bool visible)
    {
        var draw = Draw([Vertex(-3, -3, 0x8000), Vertex(3, -3, 0x8020), Vertex(0, 3, (uint)word)],
            [0, 1, 2], staticLevel, dispatch, singleSided);
        var frame = Render(draw);
        Assert.Equal(visible, frame.ReadDisplay()[(16 * 8 + 8) * 4] > 0);
    }

    [Theory]
    [InlineData(0x20, false)]
    [InlineData(0, true)]
    public void OddKickUsesUploadOrderInsteadOfParityAdjustedTriangleIndices(int word, bool visible)
    {
        var draw = Draw([
            Vertex(-3, -3, 0x8000), Vertex(3, -3, 0x8020),
            Vertex(-3, 3, 0), Vertex(3, 3, (uint)word)
        ], [0, 1, 2, 2, 1, 3]);

        // The first kick is culled. Pixel (11,5) lies strictly inside the odd triangle.
        Assert.Equal(visible, Render(draw).ReadDisplay()[(16 * 5 + 11) * 4] > 0);
    }

    private static ThawWorldzoneFrame Render(Ps2WorldzonePreparedDraw draw) =>
        ThawWorldzoneRasterizer.Render(new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, [draw]),
            16, -90, 0, TestContext.Current.CancellationToken);

    private static Ps2WorldzonePreparedDraw Draw(Ps2Vertex[] vertices, int[] indices,
        bool staticLevel = true, int dispatch = 60, bool singleSided = true) =>
        new(new Ps2WorldzoneDrawId("fixture", 0, "world", 0), 0, 0, vertices, indices, Matrix4x4.Identity,
            new Ps2GsRenderMetadata(null, 0x50000, null, null, null, null, null, null, null, "fixture")
            { Prim = 8, Zbuf = 0, DrawSingleSided = singleSided }, default, null, 0x80808080, 1, default, null)
        { IsStaticLevel = staticLevel, DrawDispatch = dispatch };

    private static Ps2Vertex Vertex(float x, float y, uint word) =>
        new Ps2Vertex(new Vector3(x, y, 0), Vector3.Zero, 128, 128, 128, 128, 0, 0,
            false, true, false, (word & 0x8000) != 0)
        { SourcePositionW = word };

    private static ThawRasterVertex Screen(int x, int y) => new(x, y, 1, default, default);
}
