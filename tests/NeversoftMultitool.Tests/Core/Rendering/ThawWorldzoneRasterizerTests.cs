using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneRasterizerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedEdgeReceivesOneAdditiveWrite(bool clockwise)
    {
        var frame = new ThawWorldzoneFrame(4, 4);
        // (source - 0) * FIX / 128 + destination, with FIX == 128.
        var shader = new ThawWorldzoneFragment(0, 0, 0, (128UL << 32) | 0x68, 0, 0, true, false, null);
        var a = Vertex(0, 0, 80);
        var b = Vertex(4, 0, 80);
        var c = Vertex(4, 4, 80);
        var d = Vertex(0, 4, 80);
        var token = TestContext.Current.CancellationToken;
        frame.DrawTriangle(a, clockwise ? b : c, clockwise ? c : b, shader, null, true, token);
        frame.DrawTriangle(a, clockwise ? c : d, clockwise ? d : c, shader, null, true, token);

        var rgba = frame.ReadDisplay();
        for (var pixel = 0; pixel < 16; pixel++)
        {
            Assert.Equal((byte)80, rgba[pixel * 4]);
            Assert.Equal((byte)255, rgba[pixel * 4 + 3]);
        }
    }

    [Fact]
    public void FlatShadingUsesKickVertexAndKeepsNearerTriangle()
    {
        var frame = new ThawWorldzoneFrame(4, 4);
        var shader = new ThawWorldzoneFragment(0, 0, 0, 0, 0x50000, 0, false, true, null);
        var a = Vertex(0, 0, 40);
        var b = Vertex(0, 4, 80);
        var c = Vertex(4, 0, 160);
        var token = TestContext.Current.CancellationToken;
        frame.DrawTriangle(a, b, c, shader, null, false, token);
        frame.DrawTriangle(a with { Z = 2 }, c with { Z = 2 }, b with { Z = 2 }, shader, null, false, token);
        var rgba = frame.ReadDisplay();
        Assert.Equal((byte)160, rgba[0]);
        Assert.Equal((byte)255, rgba[3]);
        Assert.Equal((byte)0, rgba[^1]);
    }

    private static ThawRasterVertex Vertex(int x, int y, byte red) =>
        new(x * 16, y * 16, 200, Vector2.Zero, new Vector4(red, 0, 0, 128));

    [Fact]
    public void TileListsRetainSubmissionOrderAcrossPartialViewportTiles()
    {
        const int width = 17;
        const int height = 9;
        var upperLeft = Vertex(0, 0, 32);
        Assert.True(ThawWorldzoneGpuTriangle.TryCreate(upperLeft, Vertex(width, 0, 32), Vertex(0, height, 32),
            width, height, false, null, 0, 1, out var background));
        Assert.True(ThawWorldzoneGpuTriangle.TryCreate(Vertex(7, 0, 0), Vertex(9, 0, 0), Vertex(7, 1, 0),
            width, height, false, null, 1, 4, out var mask));

        var storage = new ThawWorldzoneGpuFrameStorage();
        var token = TestContext.Current.CancellationToken;
        var bins = ThawWorldzoneTileBins.Build(width, height, [background, mask], storage, token);

        Assert.Equal((3, 2), (bins.Columns, bins.Rows));
        // The right corner of the bounding rectangle cannot contain a sample for either triangle.
        uint[] expected = [12, 2, 14, 1, 15, 0, 15, 1, 16, 0, 16, 0, 0, 1, 0, 0];
        Assert.Equal(expected, bins.Words.ToArray());

        var empty = ThawWorldzoneTileBins.Build(8, 8, [], storage, token);
        Assert.Equal(new uint[] { 2, 0 }, empty.Words.ToArray());
        var reused = ThawWorldzoneTileBins.Build(width, height, [background, mask], storage, token);
        Assert.Equal(expected, reused.Words.ToArray());
    }

    [Fact]
    public void PerspectiveWeightsTexelsByReciprocalDistanceAndColourByScreenPosition()
    {
        var frame = new ThawWorldzoneFrame(16, 16);
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var texture = new GsTexture(2, 1, [80, 128, 0, 128, 170, 128, 0, 128]);
        var shader = new ThawWorldzoneFragment(1UL << 34, 0, 5, 0, 0, 0, false, true, texture);
        var a = new ThawWorldzonePerspective.ClipVertex(new Vector3(-1, 1, 1), Vector2.Zero, new Vector4(128, 0, 0, 128));
        var b = new ThawWorldzonePerspective.ClipVertex(new Vector3(4, 4, 4), Vector2.UnitX, new Vector4(128));
        var c = a with { Position = new Vector3(-1, -1, 1) };
        camera.DrawTriangle(frame, a, b, c, shader, texture, true, 0, TestContext.Current.CancellationToken);

        // At (8.5,1.5), screen weight for b is 8.5/16. Reciprocal correction gives U=0.221.
        var rgba = frame.ReadDisplay();
        var pixel = (16 + 8) * 4;
        Assert.Equal(80, rgba[pixel]);
        Assert.Equal(68, rgba[pixel + 1]);
        Assert.Equal(255, rgba[pixel + 3]);
    }

    [Fact]
    public void PerspectiveClipsStraddlingTriangleAndKeepsSubmittedFlatColour()
    {
        var frame = new ThawWorldzoneFrame(16, 16);
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var shader = new ThawWorldzoneFragment(0, 0, 0, 0, 0, 0, false, true, null);
        var a = new ThawWorldzonePerspective.ClipVertex(new Vector3(-1, 1, 2), default, new Vector4(40));
        var b = a with { Position = new Vector3(1, 1, 2) };
        var c = a with { Position = new Vector3(0, -1, 0.5f), Color = new Vector4(170) };
        camera.DrawTriangle(frame, a, b, c, shader, null, false, 0, TestContext.Current.CancellationToken);
        var rgba = frame.ReadDisplay();
        Assert.Equal(170, rgba[(16 * 8 + 8) * 4]);
        Assert.Equal(255, rgba[(16 * 8 + 8) * 4 + 3]);
        Assert.Equal(0, rgba[(16 * 15 + 8) * 4 + 3]);
    }

    [Fact]
    public void PerspectiveClippedFanKeepsItsSourceTriangleAndFlatColour()
    {
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var a = new ThawWorldzonePerspective.ClipVertex(new Vector3(-1, .25f, 2), default, new Vector4(40));
        var b = a with { Position = new Vector3(1, .25f, 2) };
        var c = a with { Position = new Vector3(0, -.1f, .5f), Color = new Vector4(170) };
        var triangles = new List<(int Index, ThawRasterVertex A, ThawRasterVertex B, ThawRasterVertex C)>();

        camera.EmitTriangle(19, a, b, c, false, 0, new TriangleCollector(triangles), TestContext.Current.CancellationToken);

        Assert.Equal(2, triangles.Count);
        Assert.All(triangles, triangle =>
        {
            Assert.Equal(19, triangle.Index);
            Assert.Equal(c.Color, triangle.A.Color);
            Assert.Equal(c.Color, triangle.B.Color);
            Assert.Equal(c.Color, triangle.C.Color);
        });
    }

    private readonly struct TriangleCollector(List<(int Index, ThawRasterVertex A, ThawRasterVertex B, ThawRasterVertex C)> items)
        : IThawWorldzoneTriangleTarget
    {
        public void Emit(int sourceTriangleIndex, ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c,
            CancellationToken token) => items.Add((sourceTriangleIndex, a, b, c));
    }

    [Fact]
    public void PerspectiveTruncatesSubpixelCoordinatesBeforeTestingCoverage()
    {
        var frame = new ThawWorldzoneFrame(16, 16);
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var shader = new ThawWorldzoneFragment(0, 0, 0, 0, 0, 0, false, true, null);
        var a = new ThawWorldzonePerspective.ClipVertex(new Vector3(0.06875f, 1, 1), default, new Vector4(128));
        var b = a with { Position = new Vector3(1, 1, 1) };
        var c = a with { Position = new Vector3(a.Position.X, -1, 1) };
        camera.DrawTriangle(frame, a, b, c, shader, null, true, 0, TestContext.Current.CancellationToken);

        // The left edge at 8.55 lands on the 8.5 sample after truncating to 1/16 pixel.
        var rgba = frame.ReadDisplay();
        Assert.Equal(0, rgba[(16 + 7) * 4 + 3]);
        Assert.Equal(255, rgba[(16 + 8) * 4 + 3]);
    }

    [Theory]
    [InlineData(240.1f, 0, 50)]
    [InlineData(240.1f, 1, 180)]
    [InlineData(240.22f, 1, 50)]
    [InlineData(1000.55f, 1, 180)]
    [InlineData(1000.85f, 1, 50)]
    public void AuthoredProjectionBiasCanLiftOnlyANearbySeparateSurface(float overlayDistance, float tag, byte red)
    {
        var camera = new ThawWorldzonePerspective(Vector3.Zero, -Vector3.UnitZ, 90, 16, 16);
        var frame = new ThawWorldzoneFrame(16, 16);
        var shader = new ThawWorldzoneFragment(0, 0, 0, 0, 0x50000, 0, false, true, null);
        var token = TestContext.Current.CancellationToken;
        Draw(overlayDistance < 500 ? 240 : 1000, 0, 50);
        Draw(overlayDistance, tag, 180);
        Assert.Equal(red, frame.ReadDisplay()[(8 * 16 + 8) * 4]);

        void Draw(float d, float depthTag, byte colour)
        {
            var a = new ThawWorldzonePerspective.ClipVertex(new Vector3(-d, d, d), default, new Vector4(colour));
            var b = a with { Position = new Vector3(d, d, d) };
            var c = a with { Position = new Vector3(0, -d, d) };
            camera.DrawTriangle(frame, a, b, c, shader, null, false, depthTag, token);
        }
    }

    [Theory]
    [InlineData(Ps2BillboardKind.ScreenAligned, -5, -7, 0, 8, 10)]
    [InlineData(Ps2BillboardKind.LongAxis, -5, -7, -3, 8, 10)]
    [InlineData(Ps2BillboardKind.ShortAxis, 7, 3, 3, -10, -8)]
    public void BillboardCornersFollowRetailKickOrderIndependentlyOfTextureCoordinates(
        Ps2BillboardKind kind, int x, int y, int z, int firstStep, int secondStep)
    {
        var view = new ThawWorldzonePerspective(new Vector3(0, 0, 10), Vector3.Zero, 45, 32, 32).CreateView(1);
        var descriptor = new Ps2BillboardDescriptor(default, new Vector2(4, 5), new Vector3(1, 2, 3),
            Vector3.UnitY, kind);
        var placement = view.GetBillboardPlacement(descriptor, Matrix4x4.Identity);
        var corner = new Vector3(x, y, z);
        // All four source vertices have the same ST here, isolating the physical strip order.
        Assert.Equal(corner, placement.Position(default, 0));
        Assert.Equal(corner + Vector3.UnitX * firstStep, placement.Position(default, 1));
        Assert.Equal(corner + Vector3.UnitY * secondStep, placement.Position(default, 2));
        Assert.Equal(corner + Vector3.UnitX * firstStep + Vector3.UnitY * secondStep, placement.Position(default, 3));
    }

    [Fact]
    public void OffCentreAxialBillboardUsesAnchorToEyeAndMasksTransverseCornerDepth()
    {
        var eye = new Vector3(10, 0, 10);
        var view = new ThawWorldzonePerspective(eye, eye - Vector3.UnitZ, 45, 32, 32).CreateView(2);
        var descriptor = new Ps2BillboardDescriptor(Vector3.Zero, Vector2.One, Vector3.UnitX, Vector3.UnitY,
            Ps2BillboardKind.LongAxis);
        var placement = view.GetBillboardPlacement(descriptor, Matrix4x4.CreateScale(2));
        // Transverse is (1,0,-1)/sqrt(2). The pivot uses XYZ; the corner step updates only XY.
        var corner = placement.Position(default, 0);
        var next = placement.Position(default, 1);
        Assert.Equal(MathF.Sqrt(2), corner.Z, 5);
        Assert.Equal(corner.Z, next.Z);
        Assert.Equal(2 * MathF.Sqrt(2), next.X - corner.X, 5);
    }

    [Theory]
    [InlineData(true, 160)]
    [InlineData(false, 40)]
    public void RetailBillboardNodeTintPreservesSourceAlpha(bool retailBillboard, int expectedAlpha)
    {
        var tint = Ps2WorldzoneVertexColour.FromNode(0x20_80_40_10u, retailBillboard);
        var rgba = tint.Apply(new Vector4(80, 60, 140, 160));
        Assert.Equal(new Vector4(10, 30, 140, expectedAlpha), rgba);
    }
}
