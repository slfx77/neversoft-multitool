// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks native still framing against independently calculated indexed geometry and the existing PNG camera contract.</summary>
public sealed class MeshNativePngCapturePlanTests
{
    private static readonly int[] TriangleIndices = [0, 1, 2];
    private static readonly int[] SingleRoot = [0];
    private static readonly int[] TransformedRoots = [0, 2];
    private static readonly int[] TransformedChild = [1];
    private static readonly RenderView[] ReviewViews =
    [
        new("front_left", -45, 20), new("front_right", 45, 20),
        new("rear_right", 135, 20), new("rear_left", -135, 20), new("top", -45, 75)
    ];

    /// <summary>Hierarchy and nonuniform scale affect the crop, while unused vertices and hidden placements do not.</summary>
    [Fact]
    public void IndexedTransformedGeometryFramesWithoutUnusedOrHiddenOutliers()
    {
        var vertices = Vertices(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new Vector3(10000));
        var local = Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateRotationY(MathF.PI / 2);
        var source = new SharedModelDocument("fixture", "transformed",
            [new SceneDefinition("scene", TransformedRoots)],
            [
                new SceneNode("parent", Matrix4x4.CreateTranslation(10, 20, 30), TransformedChild),
                new SceneNode("mesh", local, meshIndex: 0),
                new SceneNode("hidden", Matrix4x4.CreateTranslation(10000, 20000, 30000), meshIndex: 0)
                    { Visible = false }
            ], [new SceneMesh("mesh", [new ScenePrimitive("triangle", vertices, TriangleIndices)])]);
        var (pose, presentation) = Rest(source);
        var before = pose.GetWorldPositions(0).ToArray();
        var poseVersion = pose.Version;
        var presentationVersion = presentation.Version;

        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 120, 0, 0, TestContext.Current.CancellationToken);

        Assert.NotNull(plan);
        Assert.Equal(80, plan.Width);
        Assert.Equal(120, plan.Height);
        Assert.False(plan.Camera.Lens.IsPerspective);
        AssertVector(-Vector3.UnitX, plan.Camera.Pose.Forward);
        AssertVector(-Vector3.UnitZ, plan.Camera.Pose.Right);
        AssertVector(Vector3.UnitY, plan.Camera.Pose.Up);
        AssertProjected(plan.Camera, new Vector3(10, 20, 30), new Vector2(-1, -1));
        AssertProjected(plan.Camera, new Vector3(10, 20, 28), new Vector2(1, -1));
        AssertProjected(plan.Camera, new Vector3(10, 23, 30), new Vector2(-1, 1));
        Assert.Equal(before, pose.GetWorldPositions(0).ToArray());
        Assert.Equal(new Vector3(10000), source.Meshes[0].Primitives[0].Vertices[3].Position);
        Assert.Equal(poseVersion, pose.Version);
        Assert.Equal(presentationVersion, presentation.Version);
    }

    /// <summary>Projecting actual indexed corners avoids the larger crop obtained by rotating unrelated world-AABB corners.</summary>
    [Fact]
    public void DiagonalTriangleUsesItsActualProjectedAspect()
    {
        var (pose, presentation) = Rest(Triangle(Vector3.Zero, new Vector3(2, 0, 0), new Vector3(0, 1, 2)));

        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 120, 45, 0, TestContext.Current.CancellationToken);

        Assert.NotNull(plan);
        // Projected width is sqrt(2), height is 1; 120 / sqrt(2) truncates to 84.
        Assert.Equal(120, plan.Width);
        Assert.Equal(84, plan.Height);
        AssertVector(new Vector3(-MathF.Sqrt(.5f), 0, MathF.Sqrt(.5f)), plan.Camera.Pose.Forward);
    }

    /// <summary>The park's course fills each selected view while the surrounding water still participates in the depth interval.</summary>
    /// <param name="azimuth">Requested horizontal orbit angle in degrees.</param>
    /// <param name="elevation">Requested vertical orbit angle in degrees.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(45, 32)]
    [InlineData(-124, -17)]
    public void ParkFocusCentersCourseAtRequestedAnglesAndRetainsFullSceneDepth(float azimuth, float elevation)
    {
        var token = TestContext.Current.CancellationToken;
        var bounds = new Bounds3(new Vector3(10, 4, -6), new Vector3(18, 8, 6));
        var course = new ScenePrimitive("course", Vertices(bounds.Minimum, bounds.Maximum, new Vector3(18, 4, -6)), TriangleIndices);
        var surroundings = new ScenePrimitive("water",
            Vertices(new Vector3(-900, -20, -750), new Vector3(800, -20, -750), new Vector3(800, -20, 750)), TriangleIndices);
        var source = new SharedModelDocument("fixture", "park", [new SceneDefinition("scene", SingleRoot)],
            [new SceneNode("park", Matrix4x4.Identity, meshIndex: 0)], [new SceneMesh("park", [course, surroundings])]);
        var (pose, presentation) = Rest(source);

        var overview = MeshNativePngCapturePlan.Create(pose, presentation, 384, azimuth, elevation, token);
        var focused = MeshNativePngCapturePlan.Create(pose, presentation, 384, azimuth, elevation, token, parkFocus: bounds);

        Assert.NotNull(overview);
        Assert.NotNull(focused);
        AssertVector(overview.Camera.Pose.Forward, focused.Camera.Pose.Forward);
        AssertVector(overview.Camera.Pose.Up, focused.Camera.Pose.Up);
        var center = Project(focused.Camera, bounds.Center);
        Assert.InRange(new Vector2(center.X, center.Y).Length(), 0, .0002f);
        var projected = (from x in new[] { bounds.Minimum.X, bounds.Maximum.X }
                         from y in new[] { bounds.Minimum.Y, bounds.Maximum.Y }
                         from z in new[] { bounds.Minimum.Z, bounds.Maximum.Z }
                         select Project(focused.Camera, new Vector3(x, y, z))).ToArray();
        Assert.InRange(projected.Max(static point => MathF.Abs(point.X)), .98f, 1.0001f);
        Assert.InRange(projected.Max(static point => MathF.Abs(point.Y)), .98f, 1.0001f);
        Assert.Contains(surroundings.Vertices, vertex => MathF.Abs(Project(focused.Camera, vertex.Position).X) > 1);
        foreach (var vertex in surroundings.Vertices)
        {
            Assert.InRange(Project(focused.Camera, vertex.Position).Z, 0, 1);
        }
    }

    /// <summary>Axial and vertical views preserve the legacy handedness and azimuth-specific roll without a degenerate world-up vector.</summary>
    /// <param name="view">The independently specified source camera view.</param>
    /// <param name="azimuth">The captured azimuth in degrees.</param>
    /// <param name="elevation">The captured elevation in degrees.</param>
    [Theory]
    [InlineData("front", -90, 0)]
    [InlineData("right", 0, 0)]
    [InlineData("top", 0, 90)]
    [InlineData("bottom", 0, -90)]
    public void AxialAndPoleCameraBasesRemainFinite(string view, float azimuth, float elevation)
    {
        var (pose, presentation) = Rest(Triangle(Vector3.Zero, new Vector3(4, 1, 0), new Vector3(0, 3, 2)));
        var (forward, right, up) = view switch
        {
            "front" => (-Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            "right" => (-Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
            "top" => (-Vector3.UnitY, -Vector3.UnitZ, -Vector3.UnitX),
            "bottom" => (Vector3.UnitY, -Vector3.UnitZ, Vector3.UnitX),
            _ => throw new ArgumentOutOfRangeException(nameof(view))
        };

        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 120, azimuth, elevation,
            TestContext.Current.CancellationToken);

        Assert.NotNull(plan);
        AssertVector(forward, plan.Camera.Pose.Forward);
        AssertVector(right, plan.Camera.Pose.Right);
        AssertVector(up, plan.Camera.Pose.Up);
        Assert.InRange(plan.Width, 1, 120);
        Assert.InRange(plan.Height, 1, 120);
        foreach (var point in pose.GetWorldPositions(0).ToArray())
        {
            var projected = Project(plan.Camera, point);
            Assert.InRange(projected.X, -1.00002f, 1.00002f);
            Assert.InRange(projected.Y, -1.00002f, 1.00002f);
            Assert.InRange(projected.Z, 0, 1);
        }
    }

    /// <summary>The requested long edge remains exact while wide, tall and subpixel short edges retain truncation and the one-pixel floor.</summary>
    /// <param name="width">The hand-authored projected width.</param>
    /// <param name="height">The hand-authored projected height.</param>
    /// <param name="expectedWidth">The expected integer canvas width.</param>
    /// <param name="expectedHeight">The expected integer canvas height.</param>
    [Theory]
    [InlineData(4, 2, 101, 50)]
    [InlineData(2, 4, 50, 101)]
    [InlineData(.0001f, 1, 1, 101)]
    public void LongEdgeUsesLegacyTruncationAndMinimumPixel(float width, float height, int expectedWidth, int expectedHeight)
    {
        var (pose, presentation) = Rest(Triangle(Vector3.Zero, new Vector3(width, 0, 0), new Vector3(0, height, 0)));

        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 101, -90, 0, TestContext.Current.CancellationToken);

        Assert.NotNull(plan);
        Assert.Equal(expectedWidth, plan.Width);
        Assert.Equal(expectedHeight, plan.Height);
        Assert.Equal(101, Math.Max(plan.Width, plan.Height));
    }

    /// <summary>The PNG view policy reuses the five established ordered names and captures custom single-view angles without a suffix.</summary>
    [Fact]
    public void ViewPolicyPreservesPresetNamesOrderAndCapturedSingleAngles()
    {
        var review = MeshGuiRenderPolicy.ResolvePngViews(true, 17, -8);
        Assert.Same(GlbRenderPresets.ObjectReview, review);
        Assert.Equal(ReviewViews, review);
        var single = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, 17, -8));
        Assert.Equal(new RenderView("", 17, -8), single);
    }

    [Theory]
    [InlineData(true, true, false, 0, false, true)]
    [InlineData(true, false, true, 0, false, false)]
    [InlineData(false, false, true, 0, false, true)]
    [InlineData(false, false, false, 1, true, true)]
    [InlineData(false, false, false, 1, false, false)]
    [InlineData(false, false, false, 2, false, true)]
    public void GifAvailabilityUsesTheSelectedRendererOrCheckedRoster(bool roster, bool idle, bool compatibility,
        int checkedCount, bool checkedRoster, bool expected) =>
        Assert.Equal(expected, MeshGuiRenderPolicy.CanRenderGif(roster, idle, compatibility, checkedCount, checkedRoster));

    /// <summary>No visible indexed geometry or a subthreshold projected point preserves the caller's original transparent-square fallback.</summary>
    /// <param name="kind">Hidden geometry, an empty selected scene, or very small geometry.</param>
    [Theory]
    [InlineData("hidden")]
    [InlineData("empty")]
    [InlineData("tiny")]
    public void UnframeableGeometryReturnsNullInsteadOfInventingACamera(string kind)
    {
        var extent = kind == "tiny" ? .0001f : 1;
        var primitive = new ScenePrimitive("triangle", Vertices(Vector3.Zero, Vector3.UnitX * extent, Vector3.UnitY * extent),
            TriangleIndices);
        var source = new SharedModelDocument("fixture", "empty", [new SceneDefinition("scene", SingleRoot)],
            [new SceneNode("mesh", Matrix4x4.Identity, meshIndex: kind == "empty" ? null : 0) { Visible = kind != "hidden" }],
            [new SceneMesh("mesh", [primitive])]);
        var (pose, presentation) = Rest(source);

        Assert.Null(MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, 0, TestContext.Current.CancellationToken));

        Assert.Equal(1, pose.Version);
        Assert.Equal(1, presentation.Version);
    }

    [Fact]
    public void FixedAnimationCameraContainsBothEndsOfTheMovingSkater()
    {
        var token = TestContext.Current.CancellationToken;
        var vertices = Vertices(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var track = new SceneTransformTrack(0, SceneTransformProperty.Translation, [0, 1], [0, 0, 0, 3, 0, 4]);
        var source = new SharedModelDocument("fixture", "moving",
            [new SceneDefinition("scene", SingleRoot)],
            [new SceneNode("skater", new SceneTrs(Vector3.Zero, Quaternion.Identity, Vector3.One), meshIndex: 0)],
            [new SceneMesh("mesh", [new ScenePrimitive("triangle", vertices, TriangleIndices)])],
            animations: [new SceneAnimation("idle", [], transformTracks: [track], durationSeconds: 1)]);
        var evaluator = new ScenePoseEvaluator(source);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        presentation.Update(pose, null, token);
        var plan = MeshNativePngCapturePlan.Create(pose, presentation, 128, -90, 0, token, 2, index =>
        {
            evaluator.EvaluateClip(pose, 0, index, token);
            presentation.Update(pose, null, token);
        });
        Assert.NotNull(plan);
        Assert.Equal(128, plan.Width);
        foreach (var shift in new[] { Vector3.Zero, new Vector3(3, 0, 4) })
        foreach (var vertex in vertices)
        {
            var p = Project(plan.Camera, vertex.Position + shift);
            Assert.InRange(p.X, -1.00001f, 1.00001f);
            Assert.InRange(p.Y, -1.00001f, 1.00001f);
            Assert.InRange(p.Z, 0, 1);
        }
    }

    /// <summary>A canceled capture request preserves its token and both existing publications instead of returning a partial plan.</summary>
    [Fact]
    public void CanceledPlanningPreservesPublishedPoseAndPresentation()
    {
        var (pose, presentation) = Rest(Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitY));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var failure = Assert.Throws<OperationCanceledException>(() =>
            MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, 0, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, pose.Version);
        Assert.Equal(1, presentation.Version);
    }

    /// <summary>Finite source positions whose projected span overflows cannot silently become a degenerate transparent capture.</summary>
    [Fact]
    public void UnrepresentableProjectedExtentFailsExplicitly()
    {
        var (pose, presentation) = Rest(Triangle(new Vector3(-float.MaxValue, 0, 0),
            new Vector3(float.MaxValue, 0, 0), Vector3.UnitY));

        Assert.Throws<ArithmeticException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, 0,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Invalid user dimensions and nonfinite camera angles are rejected before constructing a capture frame.</summary>
    [Fact]
    public void InvalidCaptureSettingsCannotProduceANativeFrame()
    {
        var (pose, presentation) = Rest(Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitY));
        var token = TestContext.Current.CancellationToken;

        Assert.Throws<ArgumentOutOfRangeException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 15, -90, 0, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 4097, -90, 0, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 64, float.NaN, 0, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, float.PositiveInfinity, token));
    }

    /// <summary>A newer pose invalidates its previous presentation, so queued capture cannot mix two versions.</summary>
    [Fact]
    public void PlanningRejectsStalePresentation()
    {
        var source = Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var evaluator = new ScenePoseEvaluator(source);
        var pose = evaluator.CreateWorkspace(0, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, TestContext.Current.CancellationToken);
        presentation.Update(pose, null, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);

        Assert.Throws<InvalidOperationException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, 0,
            TestContext.Current.CancellationToken));
    }

    /// <summary>A camera-dependent source cannot reuse facing calculated for a different interactive camera.</summary>
    [Fact]
    public void PlanningRejectsCameraDependentPresentation()
    {
        var source = new SharedModelDocument("fixture", "billboard", [new SceneDefinition("scene", SingleRoot)],
            [new SceneNode("card", Matrix4x4.Identity, meshIndex: 0,
                presentation: new SceneNodePresentation(billboard: SceneBillboardMode.CameraPlane))],
            [new SceneMesh("mesh", [new ScenePrimitive("triangle", Vertices(Vector3.Zero, Vector3.UnitX, Vector3.UnitY),
                TriangleIndices)])]);
        var camera = new CameraFrame(new CameraPose(new Vector3(0, 0, 10), -Vector3.UnitZ, Vector3.UnitY),
            CameraLens.Orthographic(4, .1f, 20), 1);
        var (pose, presentation) = Rest(source, camera);

        Assert.Throws<NotSupportedException>(() => MeshNativePngCapturePlan.Create(pose, presentation, 64, -90, 0,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Creates one exact triangle without using an exporter or rasterizer as a geometric oracle.</summary>
    /// <param name="first">The first independently specified point.</param>
    /// <param name="second">The second independently specified point.</param>
    /// <param name="third">The third independently specified point.</param>
    /// <returns>A document with one selected identity-transform mesh.</returns>
    private static SharedModelDocument Triangle(Vector3 first, Vector3 second, Vector3 third)
        => new("fixture", "triangle", [new SceneDefinition("scene", SingleRoot)],
            [new SceneNode("mesh", Matrix4x4.Identity, meshIndex: 0)],
            [new SceneMesh("mesh", [new ScenePrimitive("triangle", Vertices(first, second, third), TriangleIndices)])]);

    /// <summary>Adds finite inert shading attributes to independently specified geometric positions.</summary>
    /// <param name="positions">The original ordered points, including any deliberately unused outlier.</param>
    /// <returns>Owned normalized vertices with unchanged positions.</returns>
    private static SceneVertex[] Vertices(params Vector3[] positions)
        => positions.Select(position => new SceneVertex(position, Vector3.UnitZ, Vector4.One, Vector2.Zero)).ToArray();

    /// <summary>Publishes an actual rest pose and its exact matching presentation with the existing Shared evaluators.</summary>
    /// <param name="source">The immutable independent geometry fixture.</param>
    /// <param name="camera">The optional camera required only by the explicit presentation-exclusion case.</param>
    /// <returns>The current pose and presentation consumed directly by the capture planner.</returns>
    private static (ScenePoseWorkspace Pose, ScenePresentationWorkspace Presentation) Rest(SharedModelDocument source, CameraFrame? camera = null)
    {
        var evaluator = new ScenePoseEvaluator(source);
        var pose = evaluator.CreateWorkspace(0, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, TestContext.Current.CancellationToken);
        presentation.Update(pose, camera, TestContext.Current.CancellationToken);
        return (pose, presentation);
    }

    /// <summary>Checks one hand-calculated viewport location and that native clipping retains its depth.</summary>
    /// <param name="camera">The actual planned native frame.</param>
    /// <param name="point">The independently transformed world point.</param>
    /// <param name="expected">The expected normalized horizontal and upward coordinates.</param>
    private static void AssertProjected(CameraFrame camera, Vector3 point, Vector2 expected)
    {
        var projected = Project(camera, point);
        Assert.InRange(Vector2.Distance(expected, new Vector2(projected.X, projected.Y)), 0, .00002f);
        Assert.InRange(projected.Z, 0, 1);
    }

    /// <summary>Applies the published row-vector camera matrix without reusing any framing calculation.</summary>
    /// <param name="camera">The actual camera under test.</param>
    /// <param name="point">An independently specified world position.</param>
    /// <returns>The normalized Direct3D clip-space position.</returns>
    private static Vector3 Project(CameraFrame camera, Vector3 point)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), camera.ViewProjection);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }

    /// <summary>Compares independently specified camera axes with a small Float32 trigonometric tolerance.</summary>
    /// <param name="expected">The exact signed unit axis or hand-derived diagonal.</param>
    /// <param name="actual">The planned normalized native camera axis.</param>
    private static void AssertVector(Vector3 expected, Vector3 actual)
        => Assert.InRange(Vector3.Distance(expected, actual), 0, .00002f);
}
