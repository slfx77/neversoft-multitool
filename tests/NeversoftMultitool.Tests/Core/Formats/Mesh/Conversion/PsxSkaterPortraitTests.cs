using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxSkaterPortraitTests
{
    [Theory]
    [InlineData("steamr.psx", 4, true, true)]
    [InlineData("steamr_f.psx", 4, true, true)]
    [InlineData("steamr.psx", 3, true, false)]
    [InlineData("steamr.psx", 4, false, false)]
    [InlineData("items.psx", 4, true, false)]
    public void CheckedPngOnlyAdmitsOriginalSkaterCandidates(string name, int revision, bool super, bool expected)
    {
        var file = new PsxMeshFile
        {
            Version = (ushort)revision, IsSuperModel = super, Objects = [], Meshes = [],
            MeshNameHashes = [], TextureHashes = []
        };
        var document = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument.CreateNative(name,
            ModelSourceKind.Psx, new PsxNativeSource(file, _ => null, null));
        Assert.Equal(expected, MeshGuiRenderPolicy.IsSkaterPngCandidate(document, name, false));
    }

    [Theory]
    [InlineData(0, 0f)]
    [InlineData(1, 90f)]
    public void CameraFollowsTheNamedHeadAndCropsOnlyItsDrawnCorners(int headSlot, float yawDegrees)
    {
        var token = TestContext.Current.CancellationToken;
        var yaw = yawDegrees * MathF.PI / 180;
        var transform = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(7, 5, -4);
        var pose = CreatePose(headSlot, "Pro_HeAd", "Pro_torso", transform);
        var bounds = new Bounds3(new Vector3(-10), new Vector3(80));
        Assert.True(PsxSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));

        var face = Vector3.TransformNormal(Vector3.UnitZ, transform);
        var cameraToSkater = frame.Pose.Forward;
        Assert.InRange(Vector3.Dot(-cameraToSkater, face), .94f, .96f);
        Assert.InRange(Vector3.Dot(-cameraToSkater, Vector3.UnitY), .06f, .08f);

        // The face triangle shares a texture batch with two body triangles. Its fourth
        // head-weighted vertex is unreferenced and must not affect the crop.
        var faceCorners = new[] { new Vector3(-.35f, 1, 0), new Vector3(.35f, 1, 0), new Vector3(0, 2, 0) };
        var screen = faceCorners.Select(corner =>
        {
            var projected = Vector4.Transform(new Vector4(Vector3.Transform(corner, transform), 1), frame.ViewProjection);
            return new Vector2((1 + projected.X / projected.W) / 2, (1 - projected.Y / projected.W) / 2);
        }).ToArray();
        Assert.InRange(screen.Min(p => p.Y), .069f, .071f);
        Assert.InRange(screen.Max(p => p.Y), .759f, .761f);
        Assert.InRange((screen.Min(p => p.X) + screen.Max(p => p.X)) / 2, .499f, .501f);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(-120)]
    public void FullBodyReviewFrontAndRearFollowThePoseWhileExplicitAzimuthStaysAbsolute(float yawDegrees)
    {
        var rotation = Matrix4x4.CreateRotationY(yawDegrees * MathF.PI / 180f);
        var pose = CreatePose(1, "pro_head", "pro_torso", rotation);
        var front = Vector3.TransformNormal(Vector3.UnitZ, rotation);
        var views = MeshGuiRenderPolicy.ResolvePngViews(true, 80, 10, pose);
        Assert.Equal(new[] { "front_left", "front_right", "rear_right", "rear_left", "top" }, views.Select(v => v.Name));
        foreach (var view in views.Take(4))
        {
            var angle = view.Azimuth * MathF.PI / 180f;
            var outward = new Vector3(MathF.Cos(angle), 0, -MathF.Sin(angle));
            var facing = Vector3.Dot(front, outward);
            var expected = view.Name.StartsWith("front", StringComparison.Ordinal) ? 1 : -1;
            Assert.InRange(facing * expected, .70f, .71f);
        }
        var single = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, 80, 10, pose));
        Assert.Equal(80, single.Azimuth);
        Assert.Equal(10, single.Elevation);
        var automatic = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, null, 10, pose));
        var angleRadians = automatic.Azimuth * MathF.PI / 180;
        Assert.True(Vector3.Dot(front, new Vector3(MathF.Cos(angleRadians), 0, -MathF.Sin(angleRadians))) > .999f);
    }

    [Theory]
    [InlineData("head", "head_helper")]
    [InlineData("Pro_HEAD", "Other_head")]
    public void RequiresOneUnambiguousSourceHead(string firstJoint, string secondJoint)
    {
        var pose = CreatePose(1, firstJoint, secondJoint, Matrix4x4.Identity);
        Assert.False(PsxSkaterPortrait.TryFrame(pose, new Bounds3(Vector3.Zero, Vector3.One), 1,
            out var frame, TestContext.Current.CancellationToken));
        Assert.Null(frame);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(180)]
    public void OpeningCameraFacesTheFirstClipPose(float degrees)
    {
        var rest = CreatePose(1, "pro_head", "pro_torso", Matrix4x4.Identity).Document;
        var turn = Matrix4x4.CreateRotationY(degrees * MathF.PI / 180f);
        var clip = new SceneAnimation("Character select", [], matrixTracks:
            [new SceneMatrixTrack(2, [0, 1], [turn, Matrix4x4.Identity], SceneMatrixInterpolation.PreviousKey)], durationSeconds: 1);
        var scene = new SharedModelDocument(rest.SourceFormat, rest.Name, rest.Scenes, rest.Nodes, rest.Meshes,
            animations: [clip], skins: rest.Skins);
        var camera = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, TestContext.Current.CancellationToken);
        Assert.NotNull(camera);
        var front = Vector3.TransformNormal(Vector3.UnitZ, turn);
        Assert.True(Vector3.Dot(-camera.Forward, front) > .95f);
        Assert.True(camera.Position.Y > 0);
    }

    private static ScenePoseWorkspace CreatePose(int headSlot, string headName, string otherName, Matrix4x4 transform)
    {
        var token = TestContext.Current.CancellationToken;
        Vector3[] positions = [new(-.35f, 1, 0), new(.35f, 1, 0), new(0, 2, 0), new(50, 60, 70),
            new(-1, -2, 0), new(1, -2, 0), new(1, 0, 0), new(-1, 0, 0)];
        int other = 1 - headSlot;
        var influences = new SceneSkinInfluences(1, [headSlot, headSlot, headSlot, headSlot, other, other, other, other],
            Enumerable.Repeat(1f, positions.Length));
        var primitive = new ScenePrimitive("shared texture",
            positions.Select(p => new SceneVertex(p, Vector3.UnitZ, Vector4.One, Vector2.Zero)),
            [0, 1, 2, 4, 5, 6, 4, 6, 7], skinInfluences: influences);
        int[] palette = headSlot == 0 ? [2, 1] : [1, 2];
        var scene = new SharedModelDocument("PSX", "skater", [new SceneDefinition("skater", [0, 1])],
            [new SceneNode("model_head", Matrix4x4.Identity, meshIndex: 0, skinIndex: 0),
             new SceneNode(otherName, Matrix4x4.Identity, children: [2]), new SceneNode(headName, transform)],
            [new SceneMesh("body", [primitive])],
            skins: [new SceneSkin("skeleton", palette, [Matrix4x4.Identity, Matrix4x4.Identity], 1)]);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, 1024 * 1024, token);
        evaluator.EvaluateRest(pose, token);
        return pose;
    }
}
