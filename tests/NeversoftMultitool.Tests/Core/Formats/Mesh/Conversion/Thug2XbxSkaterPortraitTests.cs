// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2XbxSkaterPortraitTests(TestPaths paths)
{
    [Theory]
    [InlineData(.5f)]
    [InlineData(.1f)]
    public void MixedNeckFaceExcludesLowerBodyBoardAndUnusedVertices(float neckWeight)
    {
        var token = TestContext.Current.CancellationToken;
        var pose = CreatePose(neckWeight, false);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.False(SkinnedPortraitSurface.TryFrame(pose, bounds, 1, 28, Vector3.UnitZ, false, out _, token,
            meshNamePrefix: "body__"));
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));
        Assert.InRange(frame.Lens.VerticalExtent, 1, 3);
        var positions = pose.GetWorldPositions(0).Span;
        var screen = new[] { Project(frame, positions[0]), Project(frame, positions[1]), Project(frame, positions[2]) };
        Assert.InRange(screen.Min(point => point.Y), .069f, .071f);
        Assert.InRange(screen.Max(point => point.Y), .759f, .761f);
        var neckForward = Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[27]);
        Assert.InRange(Vector3.Dot(-frame.Pose.Forward, neckForward), .94f, .96f);
        Assert.Equal(SkinnedPortraitSurface.FacingAzimuth(pose, 27, Vector3.UnitZ), XbxShopSkaterPortrait.FacingAzimuth(pose));
    }

    [Fact]
    public void ExistingHeadSurfaceKeepsItsOwnFacingAndCrop()
    {
        var token = TestContext.Current.CancellationToken;
        var pose = CreatePose(.5f, true);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(SkinnedPortraitSurface.TryFrame(pose, bounds, 1, 28, Vector3.UnitZ, false, out var expected, token,
            meshNamePrefix: "body__"));
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var actual, token));
        Assert.Equal(expected.ViewProjection, actual.ViewProjection);
        Assert.Equal(SkinnedPortraitSurface.FacingAzimuth(pose, 28, Vector3.UnitZ), XbxShopSkaterPortrait.FacingAzimuth(pose));
    }

    [Fact]
    public void ChestOnlySurfaceCannotInventAHead()
    {
        var token = TestContext.Current.CancellationToken;
        var pose = CreatePose(0, false);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.False(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));
        Assert.Null(frame);
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalShrekFramesHisNeckSupportedFace(bool useIdle)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THUG2 Windows install unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Underground 2 (2004-10-5, PC - Final)"),
            "Installed", "Tony Hawk's Underground 2", "Game", "Data");
        Assert.SkipWhen(!File.Exists(Path.Combine(root, "scripts", "game", "skater", "skater_profile.qb")),
            "Original THUG2 Windows scripts unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = Thug2XbxSkaterCatalog.Read(root, token);
        Assert.NotNull(catalog);
        var profile = catalog.FindFixedSkater("skater_shrek");
        Assert.NotNull(profile);
        var document = Thug2XbxSkaterModel.Build(catalog, profile, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, root, out var scene, out var reason, token), reason);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        if (useIdle)
        {
            evaluator.EvaluateClip(pose, 0, .5f, token);
        }
        else
        {
            evaluator.EvaluateRest(pose, token);
        }
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.False(SkinnedPortraitSurface.HasHeadSurface(pose, 28, "body__"));
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));
        Assert.True(frame.Lens.VerticalExtent < (bounds.Maximum.Y - bounds.Minimum.Y) * .6f);
        var crown = new Vector3(0, float.NegativeInfinity, 0);
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            var instance = pose.Instances[i];
            var mesh = scene.Meshes[instance.MeshIndex];
            if (!mesh.Name.StartsWith("body__", StringComparison.Ordinal))
            {
                continue;
            }
            var positions = pose.GetWorldPositions(i).Span;
            foreach (var index in mesh.Primitives[instance.PrimitiveIndex].Indices)
            {
                if (positions[index].Y > crown.Y)
                {
                    crown = positions[index];
                }
            }
        }
        Assert.InRange(Project(frame, crown).Y, .01f, .2f);
    }

    private static Vector2 Project(CameraFrame frame, Vector3 position)
    {
        var clip = Vector4.Transform(new Vector4(position, 1), frame.ViewProjection);
        return new Vector2(1 + clip.X / clip.W, 1 - clip.Y / clip.W) * .5f;
    }

    private static ScenePoseWorkspace CreatePose(float neckWeight, bool headWeighted)
    {
        var token = TestContext.Current.CancellationToken;
        Vector3[] positions = [new(-.4f, 6, 0), new(.4f, 6, 0), new(0, 7, 0), new(100, 200, 300),
            new(-30, -10, 0), new(30, -10, 0), new(0, 0, 0)];
        var joints = new List<int>();
        var weights = new List<float>();
        for (var i = 0; i < positions.Length; i++)
        {
            joints.AddRange([headWeighted && i < 4 ? 28 : 27, 4]);
            var weight = headWeighted && i < 4 ? 1f : neckWeight;
            weights.AddRange([weight, 1 - weight]);
        }
        var body = new ScenePrimitive("body", positions.Select(point =>
            new SceneVertex(point, Vector3.UnitZ, Vector4.One, Vector2.Zero)), [0, 1, 2, 4, 5, 6],
            skinInfluences: new SceneSkinInfluences(2, joints, weights));
        var board = new ScenePrimitive("board", new[] { new Vector3(-50, 100, 0), new(50, 100, 0), new(0, 150, 0) }
            .Select(point => new SceneVertex(point, Vector3.UnitZ, Vector4.One, Vector2.Zero)), [0, 1, 2],
            skinInfluences: new SceneSkinInfluences(1, [28, 28, 28], [1, 1, 1]));
        var nodes = new List<SceneNode>();
        for (var i = 0; i < 50; i++)
        {
            var matrix = Matrix4x4.Identity;
            int[] children = [];
            if (i == 0)
            {
                children = Enumerable.Range(1, 49).Where(index => index != 28).ToArray();
            }
            else if (i == 27)
            {
                matrix = Matrix4x4.CreateTranslation(0, 5, 0);
                children = [28];
            }
            else if (i == 28)
            {
                matrix = Matrix4x4.CreateTranslation(0, 1, 0);
            }
            nodes.Add(new SceneNode($"joint_{i}", matrix, children));
        }
        nodes.Add(new SceneNode("body", Matrix4x4.Identity, meshIndex: 0, skinIndex: 0));
        nodes.Add(new SceneNode("board", Matrix4x4.Identity, meshIndex: 1, skinIndex: 0));
        var inverse = Enumerable.Repeat(Matrix4x4.Identity, 50).ToArray();
        inverse[27] = Matrix4x4.CreateTranslation(0, -5, 0);
        inverse[28] = Matrix4x4.CreateTranslation(0, -6, 0);
        var turnNeck = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, 5, 0);
        var turnHead = Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(0, 1, 0);
        var clip = new SceneAnimation("turn", [], matrixTracks:
            [new SceneMatrixTrack(27, [0f], [turnNeck], SceneMatrixInterpolation.PreviousKey),
             new SceneMatrixTrack(28, [0f], [turnHead], SceneMatrixInterpolation.PreviousKey)], durationSeconds: 1);
        var scene = new SharedDocument(XbxShopSkaterSceneAdapter.Thug2Format, "unnamed source", [new SceneDefinition("actor", [0, 50, 51])],
            nodes, [new SceneMesh("body__original", [body]), new SceneMesh("board__original", [board])],
            skins: [new SceneSkin("original rig", Enumerable.Range(0, 50), inverse, 0)], animations: [clip]);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0, token);
        return pose;
    }
}
