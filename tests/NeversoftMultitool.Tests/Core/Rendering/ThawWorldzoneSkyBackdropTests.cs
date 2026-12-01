using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneSkyBackdropTests
{
    private const int Size = 16;
    private const uint NeutralTint = 0x80808080;
    private static readonly Vector4 SkyColour = new(80, 120, 160, 128);
    private static readonly int[] QuadIndices = [0, 1, 2, 0, 2, 3];

    [Fact]
    public void OwnedSkyIsIgnoredUnlessBackdropIsExplicitlySelected()
    {
        var scene = Scene([Quad(64, SkyColour)]);
        var camera = Camera(Vector3.Zero);
        var token = TestContext.Current.CancellationToken;

        var ordinary = ThawWorldzoneRasterizer.Render(scene, Size, 0, 0, token, camera);
        var backdrop = ThawWorldzoneRasterizer.Render(scene, Size, 0, 0, token, camera, skyBackground: true);

        Assert.All(ordinary.ReadDisplay(), value => Assert.Equal((byte)0, value));
        Assert.Equal(new byte[] { 80, 120, 160, 255 }, Center(backdrop));
    }

    [Fact]
    public void ExplicitBackdropRequiresOwnedSky()
    {
        var scene = new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, []);

        Assert.Throws<InvalidDataException>(() => ThawWorldzoneRasterizer.Render(scene, Size, 0, 0,
            TestContext.Current.CancellationToken, Camera(Vector3.Zero), skyBackground: true));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.25f)]
    public void SkyFollowsViewOrientationWithoutCameraTranslationOrExportScale(float coordinateScale)
    {
        var draw = Quad(64, SkyColour) with { Transform = Matrix4x4.CreateScale(coordinateScale) };
        var originalVertices = draw.Vertices.ToArray();
        var scene = Scene([draw]) with { CoordinateScale = coordinateScale };

        var origin = Render(scene, Camera(Vector3.Zero));
        var translated = Render(scene, Camera(new Vector3(3000, -2000, 4000)));
        var turned = Render(scene, new ThawWorldzonePerspective(Vector3.Zero, Vector3.UnitZ, 90, Size, Size));

        Assert.Equal(new byte[] { 80, 120, 160, 255 }, Center(origin));
        Assert.Equal(origin.ReadDisplay(), translated.ReadDisplay());
        Assert.All(turned.ReadDisplay(), value => Assert.Equal((byte)0, value));
        Assert.Equal(originalVertices, draw.Vertices.ToArray());
    }

    [Theory]
    [InlineData(8f, false)]
    [InlineData(16f, true)]
    [InlineData(1600000f, true)]
    [InlineData(1600016f, false)]
    public void PreparedSkyUsesExtraSixteenthScaleAndItsOwnNearFar(float decodedDistance, bool visible)
    {
        var scene = Scene([Quad(decodedDistance, SkyColour)]);
        // Native sky distances are 1..100000 after its extra 1/16 basis scale.
        // The inspection camera's own near plane must not replace that sky interval.
        var frame = Render(scene, Camera(Vector3.Zero, near: 20));

        Assert.Equal(visible ? new byte[] { 80, 120, 160, 255 } : new byte[4], Center(frame));
    }

    [Theory]
    [InlineData(16f, 15u, false)]
    [InlineData(16f, 16u, true)]
    [InlineData(1600000f, 14u, false)]
    [InlineData(1600000f, 15u, true)]
    public void SkyProjectsNearToGsSixteenAndFarToFifteen(float decodedDistance, uint probeDepth, bool probeWins)
    {
        var draw = Quad(decodedDistance, SkyColour);
        var frame = new ThawWorldzoneFrame(Size, Size);
        var camera = Camera(Vector3.Zero).ForSky();
        var view = camera.CreateView(1);
        var shader = new ThawWorldzoneFragment(0, 0, 0, 0, 0x50000, 0, false, true, null);
        var token = TestContext.Current.CancellationToken;
        camera.Draw(frame, draw, view.GetPlacement(draw), Ps2WorldzoneVertexColour.FromSector(NeutralTint),
            1, shader, null, true, token);
        Assert.Equal(new byte[] { 80, 120, 160, 255 }, Center(frame));

        // A literal framebuffer Z probe independently discriminates 15 from 16;
        // comparing only two projected sky triangles would not pin the depth range.
        var colour = new Vector4(210, 30, 40, 128);
        frame.DrawTriangle(
            new ThawRasterVertex(0, 0, probeDepth, default, colour),
            new ThawRasterVertex(32 * 16, 0, probeDepth, default, colour),
            new ThawRasterVertex(0, 32 * 16, probeDepth, default, colour),
            shader, null, true, token);

        Assert.Equal(probeWins ? new byte[] { 210, 30, 40, 255 } : new byte[] { 80, 120, 160, 255 }, Center(frame));
    }

    [Fact]
    public void WorldPassResetsSkyDepthButRetainsOriginalTextureColourAndDestinationAlpha()
    {
        byte[] pixels = [200, 100, 80, 96];
        var texture = new GsTexture(1, 1, pixels);
        var sky = Quad(64, new Vector4(128)) with
        {
            Texture = texture,
            State = State() with { Prim = 24, Tex0 = 1UL << 34 }
        };
        // Source texture * vertex * node tint gives (50,100,40,96) in GS units.
        var scene = Scene([sky], 0x80408020);
        Assert.Equal(new byte[] { 50, 100, 40, 255 }, Center(Render(scene, Camera(Vector3.Zero))));

        // (Cs - 0) * destination alpha / 128 + Cd uses the retained alpha 96,
        // rather than the opaque scanout alpha returned by ReadDisplay().
        // This distant world plane has Z < 15, so retaining sky Z would reject it.
        var foreground = Quad(2000000, new Vector4(128, 0, 0, 0)) with
        {
            State = State() with { Prim = 72, Alpha = 0x58 }
        };
        var composed = scene with { Draws = [foreground] };
        var frame = Render(composed, Camera(Vector3.Zero));

        Assert.Equal(new byte[] { 146, 100, 40, 255 }, Center(frame));
        Assert.Equal(new byte[] { 200, 100, 80, 96 }, pixels);
        Assert.Equal(0, frame.MissingTextureDraws);

        var trace = ThawWorldzoneRasterizer.TracePixel(composed, Size, 0, 0, Size / 2, Size / 2,
            TestContext.Current.CancellationToken, Camera(Vector3.Zero), skyBackground: true);
        Assert.Equal(2, trace.SampleCount);
        var skySample = trace.Samples[0];
        var worldSample = trace.Samples[1];
        Assert.True(skySample.IsSky);
        Assert.False(worldSample.IsSky);
        Assert.NotEqual(0u, skySample.ResultDepth);
        Assert.Equal(0u, worldSample.PreviousDepth);
        Assert.Equal(0x6028_6432u, worldSample.PreviousRgba);
        Assert.Equal(0x0028_6492u, trace.FinalRgba);
    }

    [Fact]
    public void SkyTruncatesTintAtTheVerticesBeforeInterpolating()
    {
        var sky = Quad(64, Vector4.Zero);
        var vertices = sky.Vertices.ToArray();
        for (var i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            vertices[i] = Vertex(p, Vector2.Zero, new Vector4(p.X < 0 ? 3 : 5, 128, 128, 128));
        }
        var scene = Scene([sky with { Vertices = vertices }], 0x80808040);
        // The endpoints 1.5 and 2.5 become 1 and 2 before the centre sample.
        Assert.Equal(new byte[] { 1, 128, 128, 255 }, Center(Render(scene, Camera(Vector3.Zero))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorldSectorReplacesNodeTintAndTruncatesBeforeInterpolation(bool perspective)
    {
        var quad = Quad(64, Vector4.Zero);
        var vertices = quad.Vertices.ToArray();
        for (var i = 0; i < vertices.Length; i++)
        {
            var p = vertices[i].Position;
            vertices[i] = Vertex(p, Vector2.Zero, new Vector4(p.X < 0 ? 3 : 5, 250, 60, 88));
        }
        var world = quad with { Vertices = vertices, NodeFlags = 16, NodeColour = 0, SectorColour = 0x0010FF40 };
        var scene = new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, [world]);
        var camera = perspective ? Camera(Vector3.Zero) : null;
        var frame = ThawWorldzoneRasterizer.Render(scene, Size, -90, 0, TestContext.Current.CancellationToken, camera);
        // The red endpoints 1.5 and 2.5 truncate before interpolation. Green saturates; blue truncates to 7.
        Assert.Equal(new byte[] { 1, 255, 7, 255 }, Center(frame));
        Assert.Equal(88f, Ps2WorldzoneVertexColour.FromSector(0x0010FF40).Apply(new Vector4(3, 250, 60, 88)).W);
    }

    private static ThawWorldzonePerspective Camera(Vector3 eye, float near = 1) =>
        new(eye, eye - Vector3.UnitZ, 90, Size, Size, near);

    private static ThawWorldzoneFrame Render(Ps2WorldzonePreparedScene scene, ThawWorldzonePerspective camera) =>
        ThawWorldzoneRasterizer.Render(scene, Size, 0, 0, TestContext.Current.CancellationToken, camera, skyBackground: true);

    private static byte[] Center(ThawWorldzoneFrame frame) =>
        frame.ReadDisplay().AsSpan((Size * (Size / 2) + Size / 2) * 4, 4).ToArray();

    private static Ps2WorldzonePreparedScene Scene(Ps2WorldzonePreparedDraw[] sky, uint colour = NeutralTint) =>
        new("zone", WorldzoneTimeOfDay.Day, 1, [])
        {
            Sky = new Ps2WorldzonePreparedSky("original-sky", colour, sky)
        };

    private static Ps2GsRenderMetadata State() =>
        new(null, 0x50000, null, null, null, null, null, null, null, "fixture", 0)
        {
            Prim = 8,
            Zbuf = 0
        };

    private static Ps2WorldzonePreparedDraw Quad(float distance, Vector4 colour)
    {
        var half = distance / 2;
        Ps2Vertex[] vertices =
        [
            Vertex(new Vector3(-half, half, -distance), Vector2.Zero, colour),
            Vertex(new Vector3(half, half, -distance), Vector2.UnitX, colour),
            Vertex(new Vector3(half, -half, -distance), Vector2.One, colour),
            Vertex(new Vector3(-half, -half, -distance), Vector2.UnitY, colour)
        ];
        return new Ps2WorldzonePreparedDraw(new Ps2WorldzoneDrawId("fixture.mdl", 0, "main", 0), 0, 0,
            vertices, QuadIndices, Matrix4x4.Identity, State(), default, null,
            NeutralTint, 1, default, null);
    }

    private static Ps2Vertex Vertex(Vector3 position, Vector2 uv, Vector4 colour) =>
        new(position, Vector3.UnitZ, (byte)colour.X, (byte)colour.Y, (byte)colour.Z, (byte)colour.W,
            uv.X, uv.Y, true, true, true, false);
}
