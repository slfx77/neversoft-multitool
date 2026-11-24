using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DffPs2SkaterPortraitTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaceAndShouldersFollowTheRetailHead(bool useIdle)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The original THPS3 PS2 build is unavailable.");
        var directory = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)"), "SKATE3", "pre");
        var skin = Path.Combine(directory, "cas_male/models/skater_m/skater_m.skn");
        var clip = Path.Combine(directory, "anims/anims/skater_m/skater_m_Idle.ska");
        Assert.SkipWhen(!File.Exists(skin) || !File.Exists(Path.ChangeExtension(skin, ".tex")) ||
            (useIdle && !File.Exists(clip)), "The original skater, texture or idle is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skin),
            FileName = Path.GetFileName(skin),
            OutputStem = "skater_m",
            SourceKind = ModelSourceKind.RenderWareDff,
            SkaAnimations = useIdle ? [(Thps3SkaterIdleSource.ClipName, SkaFile.Parse(File.ReadAllBytes(clip)))] : null,
            CancellationToken = token
        });
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, skin, out var scene, out var reason, token), reason);
        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        if (useIdle)
        {
            evaluator.EvaluateClip(sample, 0, (float)DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds, token);
        }
        else
        {
            evaluator.EvaluateRest(sample, token);
        }
        var pose = sample.Pose;
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(DffPs2SkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));

        var forward = Vector3.TransformNormal(-Vector3.UnitY, pose.GetSkinMatrices(0).Span[9]);
        forward = Vector3.Normalize(new Vector3(forward.X, 0, forward.Z));
        foreach (var view in MeshGuiRenderPolicy.ResolvePngViews(true, 0, 0, pose).Where(v => v.Name != "top"))
        {
            var azimuth = view.Azimuth * (MathF.PI / 180);
            var towardCamera = new Vector3(MathF.Cos(azimuth), 0, -MathF.Sin(azimuth));
            var dot = Vector3.Dot(forward, towardCamera);
            Assert.True(view.Name.StartsWith("front", StringComparison.Ordinal) ? dot > .7f : dot < -.7f);
        }

        // Inspect the original head surface and its mirrored eye landmarks independently of
        // the gallery's joint-weight selection. Coordinates are relative to the output tile.
        var crown = float.PositiveInfinity;
        var chin = float.NegativeInfinity;
        var leftEye = float.PositiveInfinity;
        var rightEye = float.NegativeInfinity;
        for (var i = 0; i < pose.Instances.Count; i++)
        {
            var instance = pose.Instances[i];
            var primitive = scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            if (primitive.MaterialIndex is not { } m || scene.Materials[m].Name != "CS_NH_hawk_face.png")
            {
                continue;
            }
            var positions = pose.GetWorldPositions(i).Span;
            foreach (var index in primitive.Indices)
            {
                var projected = Project(frame, positions[index]);
                crown = MathF.Min(crown, projected.Y);
                chin = MathF.Max(chin, projected.Y);
                var uv = primitive.Vertices[index].TexCoord;
                if (MathF.Abs(uv.X - 1.781f) < .002f && MathF.Abs(uv.Y - .45688f) < .002f)
                {
                    Assert.InRange(projected.Y, .28f, .57f);
                    leftEye = MathF.Min(leftEye, projected.X);
                    rightEye = MathF.Max(rightEye, projected.X);
                }
            }
        }

        Assert.InRange(crown, .05f, .09f);
        Assert.InRange(chin - crown, .65f, .73f);
        Assert.InRange(leftEye, .30f, .58f);
        Assert.InRange(rightEye, .48f, .8f);
        Assert.True(rightEye - leftEye > .12f);
    }

    private static Vector2 Project(CameraFrame frame, Vector3 position)
    {
        var clip = Vector4.Transform(new Vector4(position, 1), frame.ViewProjection);
        return new Vector2((1 + clip.X / clip.W) * .5f, (1 - clip.Y / clip.W) * .5f);
    }
}
