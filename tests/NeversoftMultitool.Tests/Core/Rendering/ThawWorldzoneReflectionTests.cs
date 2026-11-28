using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneReflectionTests
{
    private const int Size = 16;

    [Fact]
    public void OriginalScaleAndDepthCoefficientsProduceUnclampedCoordinates()
    {
        // EE 001CA018 divides each signed scale by 512 and uses 1.4 for Z.
        // VU 568-589 computes .5 + scaled normal XY - scaled position XY / scaled Z.
        var actual = ThawWorldzoneReflection.Project(new Vector3(2, -3, -10),
            new Vector3(0.25f, -0.5f, 0.75f), 768, 256);

        AssertUv(new Vector2(1.089285714f, 0.142857143f), actual);
        Assert.True(actual.X > 1);
    }

    [Fact]
    public void NegativeAndIndependentScalesRemainSigned()
    {
        var actual = ThawWorldzoneReflection.Project(new Vector3(2, -3, -10),
            new Vector3(0.25f, -0.5f, 0.75f), -256, 1024);

        AssertUv(new Vector2(0.303571429f, -0.928571429f), actual);
    }

    [Fact]
    public void ZeroScalesSelectTheTextureCentre()
    {
        var actual = ThawWorldzoneReflection.Project(new Vector3(200, -300, -10),
            new Vector3(0.75f, -0.5f, 0.25f), 0, 0);

        AssertUv(new Vector2(0.5f), actual);
    }

    [Fact]
    public void NormalZDoesNotChangeTheTwoGeneratedCoordinates()
    {
        var position = new Vector3(2, -3, -10);
        var positive = ThawWorldzoneReflection.Project(position, new Vector3(0.25f, -0.5f, 0.75f), 768, 256);
        var negative = ThawWorldzoneReflection.Project(position, new Vector3(0.25f, -0.5f, -0.25f), 768, 256);

        Assert.Equal(positive, negative);
        AssertUv(new Vector2(1.089285714f, 0.142857143f), positive);
    }

    [Fact]
    public void ViewDirectionUsesTheOriginalRatioWithoutNormalizingPosition()
    {
        var normal = new Vector3(0.25f, -0.5f, 0.75f);
        var near = ThawWorldzoneReflection.Project(new Vector3(2, -3, -10), normal, 768, 256);
        var far = ThawWorldzoneReflection.Project(new Vector3(200, -300, -1000), normal, 768, 256);

        AssertUv(near, far);
        AssertUv(new Vector2(1.089285714f, 0.142857143f), far);
    }

    [Fact]
    public void OnAxisZeroDepthUsesFiniteVuReciprocalBehaviour()
    {
        var actual = ThawWorldzoneReflection.Project(Vector3.Zero,
            new Vector3(0.25f, -0.5f, 0.75f), 512, 128);

        AssertUv(new Vector2(0.75f, 0.375f), actual);
        Assert.True(float.IsFinite(actual.X));
        Assert.True(float.IsFinite(actual.Y));
    }

    [Fact]
    public void CameraAndLeafCentreAreTruncatedSeparatelyTowardZero()
    {
        var centre = new Vector3(0.03f, -0.03f, 0.04f);
        var input = new Ps2WorldzoneReflectionInput(new[] { Vector3.UnitZ }, 512, 512) { Center = centre };
        var state = new Ps2GsRenderMetadata(null, null, null, null, null, null, null, null, null, "fixture");
        var draw = new Ps2WorldzonePreparedDraw(new Ps2WorldzoneDrawId("fixture.mdl", 0, "main", 0), 0, 0,
            ReadOnlyMemory<Ps2Vertex>.Empty, ReadOnlyMemory<int>.Empty, Matrix4x4.Identity, state,
            default, null, 0x80808080, 0x4002, default, null) { Reflection = input };
        var projection = ThawWorldzoneReflection.For(draw, new Vector3(0.04f, -0.04f, 1.03f),
            Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);

        Assert.True(projection.HasValue);
        // The original fixed-point sum is exactly (2,3,-11), rather than rounding
        // the combined float displacement or taking floor for negative coordinates.
        AssertUv(new Vector2(0.629870130f, 0.694805195f),
            projection.Value.Coordinates(centre + new Vector3(2, 3, -10), 0));
        Assert.Null(ThawWorldzoneReflection.For(draw with { Reflection = null }, Vector3.Zero,
            Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ));
    }

    [Fact]
    public void OriginalFacadeInputHasTheMeasuredSourceProjectionAtTheInspectionCamera()
    {
        // Original z_sm leaf 2299: node at PAK+6554A0, first V4_16 at +5849EC,
        // normal V3_16 at +584940, and signed scales 768/768 at +6554D4.
        // This is source/formula evidence, not a captured retail GS pixel comparison.
        var centre = new Vector3(-10020, 361.09375f, 16620);
        var localPosition = new Vector3(2880, -7690, 6720) / 16;
        var eye = new Vector3(-6000, 3300, 24500);
        var target = new Vector3(-11300, -200, 17700);
        var relative = TruncateSixteenths(centre) + localPosition + TruncateSixteenths(-eye);
        Assert.Equal(-3419.5625f, relative.Y);

        var back = Vector3.Normalize(eye - target);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, back));
        var up = Vector3.Cross(back, right);
        var normal = new Vector3(0, 0, 32766) / 32768;
        var cameraPosition = InBasis(relative, right, up, back);
        var cameraNormal = InBasis(normal, right, up, back);

        Assert.InRange(MathF.Abs(cameraPosition.Z - -8925.300327f), 0, 0.002f);
        var actual = ThawWorldzoneReflection.Project(cameraPosition, cameraNormal, 768, 768);
        AssertUv(new Vector2(-0.235117495f, 0.046934657f), actual, 0.000002f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(90f)]
    public void PerspectiveUsesOriginalReflectionNormalsInsteadOfStoredPortableUvs(float yaw)
    {
        var rotation = Matrix4x4.CreateRotationY(float.DegreesToRadians(yaw));
        var normal = Vector3.TransformNormal(Vector3.UnitZ, rotation);
        var positions = new[]
        {
            new Vector3(-5, 5, -10), new Vector3(5, 5, -10),
            new Vector3(5, -5, -10), new Vector3(-5, -5, -10)
        };
        var vertices = positions.Select(position => new Ps2Vertex(Vector3.Transform(position, rotation),
            Vector3.UnitY, 128, 128, 128, 128, 0, 0, true, true, true, false)).ToArray();
        byte[] pixels = [220, 20, 40, 128, 20, 210, 60, 128, 30, 40, 220, 128, 230, 220, 10, 128];
        var state = new Ps2GsRenderMetadata(null, 0x50000, 1UL << 34, null, null,
            null, null, null, null, "fixture", 0) { Prim = 24, Zbuf = 0 };
        var draw = new Ps2WorldzonePreparedDraw(new Ps2WorldzoneDrawId("fixture.mdl", 0, "main", 0), 0, 0,
            vertices, new[] { 0, 1, 2, 0, 2, 3 }, Matrix4x4.Identity, state, default,
            new GsTexture(2, 2, pixels), 0x80808080, 0x4002, default, null)
        {
            IsStaticLevel = true,
            DrawDispatch = 62,
            Reflection = new Ps2WorldzoneReflectionInput(new[] { normal, normal, normal, normal }, 768, 512)
        };
        var camera = new ThawWorldzonePerspective(Vector3.Zero,
            Vector3.TransformNormal(-Vector3.UnitZ, rotation), 90, Size, Size);
        var token = TestContext.Current.CancellationToken;
        var scene = new Ps2WorldzonePreparedScene("zone", WorldzoneTimeOfDay.Day, 1, [draw]);

        var reflected = ThawWorldzoneRasterizer.Render(scene, Size, 0, 0, token, camera);
        var ordinary = ThawWorldzoneRasterizer.Render(scene with { Draws = [draw with { Reflection = null }] },
            Size, 0, 0, token, camera);

        Assert.Equal(new byte[] { 20, 210, 60, 255 }, Center(reflected));
        Assert.Equal(new byte[] { 220, 20, 40, 255 }, Center(ordinary));
        Assert.All(vertices, vertex =>
        {
            Assert.Equal(0, vertex.U);
            Assert.Equal(0, vertex.V);
            Assert.Equal(Vector3.UnitY, vertex.Normal);
        });
        Assert.Equal(0, reflected.MissingTextureDraws);
    }

    private static Vector3 TruncateSixteenths(Vector3 value) =>
        new(MathF.Truncate(value.X * 16) / 16, MathF.Truncate(value.Y * 16) / 16,
            MathF.Truncate(value.Z * 16) / 16);

    private static Vector3 InBasis(Vector3 value, Vector3 right, Vector3 up, Vector3 back) =>
        new(Vector3.Dot(value, right), Vector3.Dot(value, up), Vector3.Dot(value, back));

    private static byte[] Center(ThawWorldzoneFrame frame) =>
        frame.ReadDisplay().AsSpan((Size * (Size / 2) + Size / 2) * 4, 4).ToArray();

    private static void AssertUv(Vector2 expected, Vector2 actual, float tolerance = 0.000001f)
    {
        Assert.InRange(MathF.Abs(expected.X - actual.X), 0, tolerance);
        Assert.InRange(MathF.Abs(expected.Y - actual.Y), 0, tolerance);
    }
}
