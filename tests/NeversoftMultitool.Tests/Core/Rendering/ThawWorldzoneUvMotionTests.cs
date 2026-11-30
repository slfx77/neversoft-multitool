// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneUvMotionTests
{
    [Fact]
    public void OriginalClockWrapRetainsTheSignedFirstTableFraction()
    {
        // These source parameters occur in Santa Monica MDL 003A11E0 at section-relative 0xD40.
        var motion = new Ps2WorldzoneUvMotion(Vector2.Zero, new(2, 1), Vector2.One, new(5, 5));
        Assert.Equal(-2f, motion.Sample(3343296).X * 4096);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothViewsSampleTheGameClockWithoutMutatingDrawVertices(bool perspective)
    {
        const int size = 16;
        Vector3[] positions = [new(-5, 5, -10), new(5, 5, -10), new(5, -5, -10), new(-5, -5, -10)];
        var vertices = positions.Select(position => new Ps2Vertex(position, Vector3.UnitY,
            128, 128, 128, 128, .125f, 0, true, true, true, false)).ToArray();
        var texture = new GsTexture(2, 1, [80, 0, 0, 128, 170, 0, 0, 128]);
        var state = new Ps2GsRenderMetadata(null, 0x50000, 1UL << 34, null, null, null, null, null,
            null, "fixture", 0) { Prim = 24, Zbuf = 0 };
        var draw = new Ps2WorldzonePreparedDraw(default, 0, 0, vertices, new[] { 0, 1, 2, 0, 2, 3 },
            Matrix4x4.Identity, state, default, texture, 0x80808080, 0x202, default, null)
        {
            IsStaticLevel = true,
            DrawDispatch = 72,
            UvMotion = new Ps2WorldzoneUvMotion(new(.5f, 0), default, default, default)
        };
        var scene = new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, [draw]);
        var camera = perspective ? new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, size, size) : null;
        Assert.Equal(80, Red(0));
        Assert.Equal(170, Red(1000));
        Assert.Equal(80, Red(0));
        Assert.All(vertices, vertex => Assert.Equal(.125f, vertex.U));

        byte Red(uint milliseconds)
        {
            var frame = ThawWorldzoneRasterizer.Render(scene, size, -90, 0, TestContext.Current.CancellationToken,
                camera, gameTimeMilliseconds: milliseconds);
            return frame.ReadDisplay()[(frame.Width * (frame.Height / 2) + frame.Width / 2) * 4];
        }
    }
}
