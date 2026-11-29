// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneKickCullingTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(0x20, false)]
    [InlineData(0x003A0000, true)]
    [InlineData(1, false)]
    [InlineData(null, false)]
    public void ComparesOnlyKnownSourceFlagsForFiniteUnambiguousWinding(int? word, bool reject)
    {
        var a = new Vector3(-1, -1, 5);
        var b = new Vector3(1, -1, 5);
        var kick = new Vector3(0, 1, 5);

        Assert.Equal(reject, ThawWorldzoneKickCulling.Reject(a, b, kick, 1, (uint?)word));
        Assert.True(ThawWorldzoneKickCulling.Reject(b, a, kick, 1, 0x20));
    }

    [Fact]
    public void KeepsNearPlaneCrossingsAndUncertainSilhouettes()
    {
        // As the determinant origin shifts from 0 to 2, this triangle changes sign at 1.5.
        var a = new Vector3(1, 0, 3);
        var b = new Vector3(0, 1, 3);
        var kick = new Vector3(.4f, .4f, 2.7f);

        Assert.False(ThawWorldzoneKickCulling.Reject(a, b, kick, 1, 0));
        Assert.False(ThawWorldzoneKickCulling.Reject(a, b, kick, 1, 0x20));
        Assert.False(ThawWorldzoneKickCulling.Reject(a, b, b, 1, 0x20));
        Assert.False(ThawWorldzoneKickCulling.Reject(a with { Z = .5f }, b, kick, 1, 0));
        // This silhouette crosses at 2.005 once a positive layer shifts the clip origin.
        var offsetKick = kick with { Z = 2.801f };
        Assert.True(ThawWorldzoneKickCulling.Reject(a, b, offsetKick, 1, 0));
        Assert.False(ThawWorldzoneKickCulling.Reject(a, b, offsetKick, 1, 0, 0.006));
    }

    [Theory]
    [InlineData(true, 60, true, false)]
    [InlineData(false, 60, true, true)]
    [InlineData(true, 62, true, true)]
    [InlineData(true, 60, false, true)]
    public void PerspectiveRendererAppliesOnlyTheOriginalStaticSingleSidedDispatch(
        bool isStaticLevel, int dispatch, bool singleSided, bool visible)
    {
        var state = new Ps2GsRenderMetadata(null, 0x50000, null, null, null, null, null, null, null, "fixture", 0)
        {
            Prim = 8,
            Zbuf = 0,
            DrawSingleSided = singleSided
        };
        Ps2Vertex[] vertices = [Vertex(-3, -3), Vertex(3, -3), Vertex(0, 3)];
        var draw = new Ps2WorldzonePreparedDraw(new Ps2WorldzoneDrawId("fixture.mdl", 0, "main", 0), 0, 0,
            vertices, new[] { 0, 1, 2 }, Matrix4x4.Identity, state, default, null, 0x80808080, 1, default, null)
        {
            IsStaticLevel = isStaticLevel,
            DrawDispatch = dispatch
        };
        var scene = new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, [draw]);
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var frame = ThawWorldzoneRasterizer.Render(scene, 16, 0, 0, TestContext.Current.CancellationToken, camera);

        Assert.Equal(visible, frame.ReadDisplay()[(16 * 8 + 8) * 4] > 0);
    }

    private static Ps2Vertex Vertex(float x, float y) =>
        new Ps2Vertex(new Vector3(x, y, -5), Vector3.Zero, 128, 128, 128, 128, 0, 0, true, false, false, false)
        {
            SourcePositionW = 0
        };
}
