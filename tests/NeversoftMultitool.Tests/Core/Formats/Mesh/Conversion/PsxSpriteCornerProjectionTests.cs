// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks the sprite corner rule against values worked out apart from it, its clip-space form (the arithmetic of
///     the packet shader's sprite vertex stage) against the view-space form, and the two checks of what the clip-space
///     form assumes about a camera and a node.
/// </summary>
public sealed class PsxSpriteCornerProjectionTests
{
    /// <summary>The constants every NTSC build with an expansion gives: c = 1.6000305, s = 1.5998535.</summary>
    private static readonly PsxSpriteExpansion Ntsc = new(10485, 6553, 4096);

    /// <summary>The constants of the PAL Spider-Man 2 final: c = 1.706543, s = 1.5.</summary>
    private static readonly PsxSpriteExpansion Pal = new(10485, 6144, 4096);

    /// <summary>The constants of Apocalypse, which stretches row 0 by 8/5: c = 1.599884, s = 1.6.</summary>
    private static readonly PsxSpriteExpansion Apocalypse = new(10485, 8, 5);

    /// <summary>The positions of Spider-Man final l3a1a_o mesh 4 in the emitted basis (Y up), in stored units.</summary>
    private static readonly Vector3[] BoardPositions =
    [
        new(0f, -529f, 0f), new(0f, -529f, 0f), new(0f, 528f, 0f), new(0f, 528f, 0f)
    ];

    /// <summary>The four corners of that mesh: anchor, mate and stored half-width.</summary>
    private static readonly (int Anchor, int Mate, float HalfWidth)[] BoardCorners =
    [
        (0, 2, 900f), (1, 2, -898f), (2, 0, -898f), (3, 0, 900f)
    ];

    /// <summary>
    ///     A build with SetResolution keeps, bit for bit, the scales it had when the expansion carried PixelAspectY:
    ///     c = R11 / PixelAspectY and s = PixelAspectY / 4096 in single precision. Apocalypse's are 52425 / 32768 and
    ///     8 / 5.
    /// </summary>
    [Fact]
    public void TheScalesAreTheSingleDivisionsOfTheConstants()
    {
        Assert.Equal(BitConverter.SingleToInt32Bits(10485f / 6553), BitConverter.SingleToInt32Bits(Ntsc.CornerScale));
        Assert.Equal(BitConverter.SingleToInt32Bits(6553 / 4096f), BitConverter.SingleToInt32Bits(Ntsc.AspectScale));
        Assert.Equal(BitConverter.SingleToInt32Bits(10485f / 6144), BitConverter.SingleToInt32Bits(Pal.CornerScale));
        Assert.Equal(BitConverter.SingleToInt32Bits(6144 / 4096f), BitConverter.SingleToInt32Bits(Pal.AspectScale));
        Assert.Equal(BitConverter.SingleToInt32Bits(52425f / 32768f),
            BitConverter.SingleToInt32Bits(Apocalypse.CornerScale));
        Assert.Equal(BitConverter.SingleToInt32Bits(8f / 5f), BitConverter.SingleToInt32Bits(Apocalypse.AspectScale));
        Assert.Equal(10485 / (4096 * 1.6), Apocalypse.CornerScale, 6);
    }

    /// <summary>
    ///     A corner of half-width one lies across the anchor-to-mate line as that line appears on screen, at the
    ///     anchor's depth: c to the side of a vertical axis, one below a horizontal axis, and between the two for an
    ///     axis that is diagonal or leans away from the camera.
    /// </summary>
    [Theory]
    [InlineData(0f, 1f, -10f, 0f, -1f, -10f, -1.60003f, 1f)]
    [InlineData(-1f, 0f, -10f, 1f, 0f, -10f, -1f, -1f)]
    [InlineData(0f, 0f, -10f, 1f, 1f, -10f, 0.84807f, -0.84798f)]
    [InlineData(2f, 1f, -10f, 2f, -1f, -12f, 0.46365f, 1.27931f)]
    public void ACornerLiesAcrossItsAxisAtTheAnchorsDepth(float anchorX, float anchorY, float anchorZ, float mateX,
        float mateY, float mateZ, float expectedX, float expectedY)
    {
        var anchor = new Vector3(anchorX, anchorY, anchorZ);
        var corner = PsxSpriteCornerProjection.ExpandInView(anchor, new Vector3(mateX, mateY, mateZ), 1f,
            Ntsc.CornerScale, Ntsc.AspectScale);

        AssertNear(expectedX, corner.X, 2e-5f);
        AssertNear(expectedY, corner.Y, 2e-5f);
        Assert.Equal(anchor.Z, corner.Z);
    }

    /// <summary>
    ///     The offset's length runs from one (a horizontal axis) to c (a vertical one). For an axis that leans away
    ///     from the camera the offset is perpendicular to the axis on screen, not in space.
    /// </summary>
    [Fact]
    public void TheOffsetIsPerpendicularOnScreenNotInSpace()
    {
        var diagonal = PsxSpriteCornerProjection.ExpandInView(new Vector3(0f, 0f, -10f), new Vector3(1f, 1f, -10f),
            1f, Ntsc.CornerScale, Ntsc.AspectScale) - new Vector3(0f, 0f, -10f);
        AssertNear(1.19929f, diagonal.Length(), 2e-5f);

        var anchor = new Vector3(2f, 1f, -10f);
        var mate = new Vector3(2f, -1f, -12f);
        var leaning = PsxSpriteCornerProjection.ExpandInView(anchor, mate, 1f, Ntsc.CornerScale, Ntsc.AspectScale) -
                      anchor;
        AssertNear(1.56154f, leaning.Length(), 2e-5f);
        AssertNear(-0.55861f, Vector3.Dot(leaning, mate - anchor), 2e-5f);
    }

    /// <summary>The PAL build's constants widen a vertical-axis sprite to 1.706543 and leave a horizontal one at one.</summary>
    [Fact]
    public void ThePalConstantsWidenAVerticalAxisOnly()
    {
        var vertical = PsxSpriteCornerProjection.ExpandInView(new Vector3(0f, 1f, -10f), new Vector3(0f, -1f, -10f),
            1f, Pal.CornerScale, Pal.AspectScale) - new Vector3(0f, 1f, -10f);
        var horizontal = PsxSpriteCornerProjection.ExpandInView(new Vector3(-1f, 0f, -10f),
            new Vector3(1f, 0f, -10f), 1f, Pal.CornerScale, Pal.AspectScale) - new Vector3(-1f, 0f, -10f);

        AssertNear(1.706543f, vertical.Length(), 2e-6f);
        AssertNear(1f, horizontal.Length(), 2e-6f);
    }

    /// <summary>
    ///     Seen head-on from any distance, the board of l3a1a_o mesh 4 has its corners c times the half-width to the
    ///     side of the axis: 1440.03 and 1436.83 stored units, each 0.03 from the 1.6 the exported bake uses.
    /// </summary>
    /// <param name="distance">The camera's distance from the axis.</param>
    [Theory]
    [InlineData(4000f)]
    [InlineData(20000f)]
    public void TheBoardSeenHeadOnMatchesTheExportedBake(float distance)
    {
        var toView = Matrix4x4.CreateTranslation(0f, 0f, -distance);
        for (var index = 0; index < BoardCorners.Length; index++)
        {
            var (anchor, mate, halfWidth) = BoardCorners[index];
            // The far pair names the axis from the other end, which turns the side its half-width points to.
            var side = BoardPositions[mate].Y > BoardPositions[anchor].Y ? 1f : -1f;
            var corner = PsxSpriteCornerProjection.ExpandInView(Vector3.Transform(BoardPositions[anchor], toView),
                Vector3.Transform(BoardPositions[mate], toView), halfWidth, Ntsc.CornerScale, Ntsc.AspectScale);

            AssertNear(Ntsc.CornerScale * halfWidth * side, corner.X, 0.01f);
            AssertNear(PsxSpriteVertexResolver.VerticalAxisWidthFactor * halfWidth * side, corner.X, 0.05f);
            Assert.Equal(BoardPositions[anchor].Y, corner.Y);
            Assert.Equal(-distance, corner.Z);
        }
    }

    /// <summary>
    ///     The writer emits the board's quad as the triangles (4, 6, 5) and (5, 6, 7). Both stay counter-clockwise on
    ///     a screen with Y up, the packet route's front face, from every camera: the board turns to face it.
    /// </summary>
    [Fact]
    public void TheBoardFacesEveryCamera()
    {
        Assert.True(TryProjectBoard(Matrix4x4.CreateTranslation(0f, 0f, -4000f), out var headOn));
        Assert.True(SignedArea(headOn[0], headOn[2], headOn[1]) > 0f);
        Assert.True(SignedArea(headOn[1], headOn[2], headOn[3]) > 0f);

        var random = new Random(7);
        var cameras = 0;
        for (var attempt = 0; attempt < 100_000 && cameras < 1000; attempt++)
        {
            var direction = new Vector3(Next(random, -1f, 1f), Next(random, -1f, 1f), Next(random, -1f, 1f));
            var length = direction.Length();
            // Looking nearly along the axis leaves it almost no length on screen.
            if (length is < 0.1f or > 1f || MathF.Abs(direction.Y) > 0.95f * length)
            {
                continue;
            }

            var distance = Next(random, 3000f, 20000f);
            var view = Camera(direction / length, distance, Next(random, -0.3f, 0.3f) * distance,
                Next(random, -0.3f, 0.3f) * distance, Next(random, 0f, MathF.Tau));
            Assert.True(TryProjectBoard(view, out var screen), "The board is in front of every such camera.");
            cameras++;
            Assert.True(SignedArea(screen[0], screen[2], screen[1]) > 0f, $"Camera {cameras} sees the board's back.");
            Assert.True(SignedArea(screen[1], screen[2], screen[3]) > 0f, $"Camera {cameras} sees the board's back.");
        }

        Assert.Equal(1000, cameras);
    }

    /// <summary>The clip-space form places a corner where the view-space form does, at the anchor's clip depth.</summary>
    [Theory]
    [InlineData(0f, 1f, -10f, 0f, -1f, -10f)]
    [InlineData(-1f, 0f, -10f, 1f, 0f, -10f)]
    [InlineData(0f, 0f, -10f, 1f, 1f, -10f)]
    [InlineData(2f, 1f, -10f, 2f, -1f, -12f)]
    public void TheClipFormEqualsTheViewForm(float anchorX, float anchorY, float anchorZ, float mateX, float mateY,
        float mateZ)
    {
        var anchor = new Vector3(anchorX, anchorY, anchorZ);
        var mate = new Vector3(mateX, mateY, mateZ);
        var lens = Lens();

        var view = PsxSpriteCornerProjection.ExpandInView(anchor, mate, 1f, Ntsc.CornerScale, Ntsc.AspectScale);
        var clip = PsxSpriteCornerProjection.ExpandInClip(anchor, mate, 1f, Matrix4x4.Identity, lens,
            Ntsc.CornerScale, Ntsc.AspectScale);

        AssertNear(view.X, clip.X / lens.M11, 1e-5f);
        AssertNear(view.Y, clip.Y / lens.M22, 1e-5f);
        AssertNear(view.Z, -clip.W, 1e-5f);
        var anchorClip = Vector4.Transform(new Vector4(anchor, 1f), lens);
        Assert.Equal(anchorClip.Z, clip.Z);
        Assert.Equal(anchorClip.W, clip.W);
    }

    /// <summary>
    ///     A node that turns, moves and scales by two places the anchor and mate and doubles the half-width; the
    ///     clip-space form then agrees with the view-space form applied to the placed positions.
    /// </summary>
    [Fact]
    public void TheClipFormPlacesAndScalesByTheNode()
    {
        var world = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.3f, 0.2f) *
                    Matrix4x4.CreateTranslation(3f, -2f, 5f);
        var camera = Matrix4x4.CreateLookAt(new Vector3(30f, 12f, 40f), new Vector3(2f, -1f, 4f), Vector3.UnitY);
        var lens = Lens();
        var anchor = new Vector3(0f, -1f, 0f);
        var mate = new Vector3(0.5f, 1.5f, 0.25f);

        var view = PsxSpriteCornerProjection.ExpandInView(Vector3.Transform(anchor, world * camera),
            Vector3.Transform(mate, world * camera), 0.75f * 2f, Ntsc.CornerScale, Ntsc.AspectScale);
        var clip = PsxSpriteCornerProjection.ExpandInClip(anchor, mate, 0.75f, world, camera * lens,
            Ntsc.CornerScale, Ntsc.AspectScale);

        AssertNear(view.X, clip.X / lens.M11, 1e-4f);
        AssertNear(view.Y, clip.Y / lens.M22, 1e-4f);
        AssertNear(view.Z, -clip.W, 1e-4f);
    }

    /// <summary>
    ///     In the clip-space form a mate on the camera plane or behind it, on the same line from the anchor as a mate
    ///     in front, leaves the corner where the mate in front puts it: c to the side of the axis, not turned to the
    ///     other side.
    /// </summary>
    /// <param name="along">How far along the line from the anchor the mate lies; 10 is the camera plane.</param>
    [Theory]
    [InlineData(5f)]
    [InlineData(10f)]
    [InlineData(15f)]
    public void AnEndBehindTheCameraPlaneLeavesTheCornerOnItsSide(float along)
    {
        var anchor = new Vector3(0f, 0f, -10f);
        var mate = anchor + along * new Vector3(0f, 1f, 1f);
        var lens = Lens();

        var clip = PsxSpriteCornerProjection.ExpandInClip(anchor, mate, 1f, Matrix4x4.Identity, lens,
            Ntsc.CornerScale, Ntsc.AspectScale);

        AssertNear(Ntsc.CornerScale, clip.X / lens.M11, 1e-5f);
        AssertNear(0f, clip.Y, 1e-5f);
        Assert.Equal(10f, clip.W);
    }

    /// <summary>An anchor and mate that project to one point leave the corner on the anchor in both forms.</summary>
    [Fact]
    public void AnAxisWithNoLengthOnScreenLeavesTheCornerOnItsAnchor()
    {
        var anchor = new Vector3(0f, 0f, -10f);
        var mate = new Vector3(0f, 0f, -20f);
        var lens = Lens();

        Assert.Equal(anchor, PsxSpriteCornerProjection.ExpandInView(anchor, mate, 3f, Ntsc.CornerScale,
            Ntsc.AspectScale));
        Assert.Equal(Vector4.Transform(new Vector4(anchor, 1f), lens), PsxSpriteCornerProjection.ExpandInClip(anchor,
            mate, 3f, Matrix4x4.Identity, lens, Ntsc.CornerScale, Ntsc.AspectScale));
    }

    /// <summary>
    ///     The clip-space form holds for a symmetric perspective lens behind a rigid view, and for no other camera:
    ///     not an orthographic lens, a lens shifted off its axis, a mirrored view or a sheared one.
    /// </summary>
    /// <param name="camera">The camera under test.</param>
    /// <param name="admitted">Whether the sprite vertex stage may draw with it.</param>
    [Theory]
    [InlineData("perspective", true)]
    [InlineData("perspective-identity-view", true)]
    [InlineData("orthographic", false)]
    [InlineData("off-centre", false)]
    [InlineData("mirrored", false)]
    [InlineData("sheared", false)]
    public void OnlyASymmetricPerspectiveBehindARigidViewIsAdmitted(string camera, bool admitted)
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(30f, 12f, 40f), new Vector3(2f, -1f, 4f), Vector3.UnitY);
        var shear = Matrix4x4.Identity;
        shear.M21 = 0.5f;
        var viewProjection = camera switch
        {
            "perspective" => view * Lens(),
            "perspective-identity-view" => Lens(),
            "orthographic" => view * Matrix4x4.CreateOrthographic(100f, 100f, 0.1f, 1000f),
            "off-centre" => view * Matrix4x4.CreatePerspectiveOffCenter(-0.05f, 0.15f, -0.05f, 0.05f, 0.1f, 1000f),
            "mirrored" => view * Matrix4x4.CreateScale(-1f, 1f, 1f) * Lens(),
            "sheared" => shear * Lens(),
            _ => throw new ArgumentOutOfRangeException(nameof(camera))
        };

        Assert.Equal(admitted, PsxSpriteCornerProjection.IsSymmetricRigidPerspective(viewProjection));
    }

    /// <summary>The half-width follows a node's scale only when the node has one scale: its axes agree and are square.</summary>
    /// <param name="node">The node transform under test.</param>
    /// <param name="scale">The node's one scale, or zero when it has none.</param>
    [Theory]
    [InlineData("identity", 1f)]
    [InlineData("turned-moved-doubled", 2f)]
    [InlineData("stretched", 0f)]
    [InlineData("sheared", 0f)]
    [InlineData("projective", 0f)]
    public void OnlyANodeWithOneScaleIsAdmitted(string node, float scale)
    {
        var shear = Matrix4x4.Identity;
        shear.M21 = 0.5f;
        var world = node switch
        {
            "identity" => Matrix4x4.Identity,
            "turned-moved-doubled" => Matrix4x4.CreateScale(2f) * Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.3f, 0.2f) *
                                      Matrix4x4.CreateTranslation(3f, -2f, 5f),
            "stretched" => Matrix4x4.CreateScale(1f, 2f, 1f),
            "sheared" => shear,
            "projective" => Lens(),
            _ => throw new ArgumentOutOfRangeException(nameof(node))
        };

        var admitted = PsxSpriteCornerProjection.TryReadUniformScale(world, out var read);

        Assert.Equal(scale > 0f, admitted);
        if (admitted)
        {
            AssertNear(scale, read, 1e-4f);
        }
    }

    /// <summary>A 60 degree lens for a 16:9 picture, as Matrix4x4 builds it: symmetric, looking down -Z.</summary>
    private static Matrix4x4 Lens() => Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 1000f);

    /// <summary>A camera at a distance along a direction from the board, aimed off the board and rolled.</summary>
    /// <param name="direction">The unit direction from the board to the camera.</param>
    /// <param name="distance">The camera's distance.</param>
    /// <param name="aimSide">How far to the side of the board the camera aims.</param>
    /// <param name="aimUp">How far above the board the camera aims.</param>
    /// <param name="roll">The camera's roll about its line of sight, in radians.</param>
    /// <returns>The view matrix.</returns>
    private static Matrix4x4 Camera(Vector3 direction, float distance, float aimSide, float aimUp, float roll)
    {
        var centre = new Vector3(0f, -0.5f, 0f);
        var hint = MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var side = Vector3.Normalize(Vector3.Cross(hint, direction));
        var up = Vector3.Cross(direction, side);
        return Matrix4x4.CreateLookAt(centre + distance * direction, centre + aimSide * side + aimUp * up,
            MathF.Cos(roll) * up + MathF.Sin(roll) * side);
    }

    /// <summary>Expands the board's four corners in a camera's view space and projects them to a screen with Y up.</summary>
    /// <param name="view">The view matrix.</param>
    /// <param name="screen">The four corners, in corner order.</param>
    /// <returns>False when a position of the board is not in front of the camera.</returns>
    private static bool TryProjectBoard(Matrix4x4 view, out Vector2[] screen)
    {
        screen = new Vector2[BoardCorners.Length];
        for (var index = 0; index < BoardCorners.Length; index++)
        {
            var (anchorIndex, mateIndex, halfWidth) = BoardCorners[index];
            var anchor = Vector3.Transform(BoardPositions[anchorIndex], view);
            var mate = Vector3.Transform(BoardPositions[mateIndex], view);
            if (!(anchor.Z < 0f && mate.Z < 0f))
            {
                return false;
            }

            var corner = PsxSpriteCornerProjection.ExpandInView(anchor, mate, halfWidth, Ntsc.CornerScale,
                Ntsc.AspectScale);
            screen[index] = new Vector2(corner.X / -corner.Z, corner.Y / -corner.Z);
        }

        return true;
    }

    /// <summary>Twice the signed area of a screen triangle: positive when its corners run counter-clockwise, Y up.</summary>
    private static float SignedArea(Vector2 first, Vector2 second, Vector2 third) =>
        (second.X - first.X) * (third.Y - first.Y) - (second.Y - first.Y) * (third.X - first.X);

    private static float Next(Random random, float low, float high) => low + (high - low) * random.NextSingle();

    private static void AssertNear(float expected, float actual, float tolerance) =>
        Assert.InRange(actual, expected - tolerance, expected + tolerance);
}
