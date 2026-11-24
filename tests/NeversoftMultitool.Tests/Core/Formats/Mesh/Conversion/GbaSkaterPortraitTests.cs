using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaSkaterPortraitTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FramesOriginalFacePointsInTheSelectedRosterPose(bool animated)
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(path is null, "The retail THPS2 GBA cartridge is unavailable.");
        var rom = File.ReadAllBytes(path);
        var model = GbaSkaterModel.TryLocate(rom);
        Assert.NotNull(model);
        Assert.Equal(15, model.CharacterCount);
        var token = TestContext.Current.CancellationToken;
        const int clip = 20;
        const int tick = 3;
        var frameNumber = animated ? GbaSkaterModel.ClipFrames(rom, model, GbaSkaterModel.ReadClips(rom, model)[clip])[tick] : 0;
        var body = GbaSkaterModel.ReadFrameVertices(rom, model, frameNumber)[4];

        // All masks in the standing gallery, plus a turning, tilted pose with Mindy's ponytail.
        var roster = animated ? [14] : Enumerable.Range(0, model.CharacterCount).ToArray();
        foreach (var index in roster)
        {
            var record = rom.AsSpan(model.CharacterTableOffset + index * GbaSkaterModel.CharacterRecordSize,
                GbaSkaterModel.CharacterRecordSize).ToArray();
            var name = GbaSkaterModel.TryGetCharacterName(rom, model, index)!;
            var source = new GbaModelNativeSource(record, rom, index, name, 0);
            var document = ModelDocument.CreateNative(name, ModelSourceKind.GbaModel, source);
            Assert.False(MeshGuiRenderPolicy.IsSkaterPngCandidate(document, name, false));
            Slfx77.Multitool.Core.Models.ModelDocument? scene;
            if (animated)
            {
                Assert.True(GbaAnimatedModelWriter.TryPopulate(document, source, clip));
                Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, name, clip, out scene, out var reason, token), reason);
            }
            else
            {
                GbaModelGeometryWriter.Populate(document, source);
                Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, name, out scene, out var reason, token), reason);
            }

            var evaluator = new ScenePoseEvaluator(scene, token);
            var pose = evaluator.CreateWorkspace(0, token);
            if (animated)
            {
                evaluator.EvaluateClip(pose, 0, tick / GbaAnimatedModelWriter.TicksPerSecond, token);
            }
            else
            {
                evaluator.EvaluateRest(pose, token);
            }

            var bounds = ScenePoseBounds.Measure(pose, token);
            Assert.NotNull(bounds);
            Assert.NotNull(source.Portrait);
            Assert.True(MeshGuiRenderPolicy.IsSkaterPngCandidate(document, name, false));
            Assert.True(source.Portrait.TryFrame(pose, bounds, 1f, out var frame, token));
            var fullBody = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, null, 10, pose, source.Portrait));
            var explicitlyRotated = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, 80, 12, pose, source.Portrait));
            Assert.Equal(80f, explicitlyRotated.Azimuth);
            Assert.Equal(12f, explicitlyRotated.Elevation);
            var angle = fullBody.Azimuth * MathF.PI / 180;
            var sourceFacing = GbaModelGeometryWriter.ToGlb(body[58]) - GbaModelGeometryWriter.ToGlb(body[54]);
            var horizontal = Vector3.Normalize(new Vector3(sourceFacing.X, 0, sourceFacing.Z));
            Assert.True(Vector3.Dot(horizontal, new Vector3(MathF.Cos(angle), 0, -MathF.Sin(angle))) > .999f);
            if (!animated)
            {
                var opening = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token, source.Portrait);
                Assert.NotNull(opening);
                Assert.True(Vector3.Dot(-opening.Forward, horizontal) > .95f);
            }

            // Read the original frame independently of the emitted material and corner indexing.
            var crown = Project(frame, body[60]);
            var chin = Project(frame, body[57]);
            var nose = Project(frame, body[58]);
            var leftEye = Project(frame, body[88]);
            var rightEye = Project(frame, body[87]);
            Assert.InRange(crown.Y, .05f, .09f);
            Assert.InRange(chin.Y - crown.Y, .64f, .72f);
            Assert.InRange(leftEye.X, .32f, .52f);
            Assert.InRange(rightEye.X, .65f, .82f);
            Assert.InRange(nose.X, leftEye.X, rightEye.X);
            Assert.True(nose.X > crown.X);
            Assert.InRange(Project(frame, body[14]).Y, .78f, 1f); // left shoulder
            Assert.InRange(Project(frame, body[45]).Y, .78f, 1f); // right shoulder
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", 1, 6, 8)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 0, 7, 10)]
    [InlineData("Tony Hawk's American Sk8land (2005-10, GBA - Final)", 1, 6, 8)]
    public void RosterPortraitAndFullBodyCameraFaceTheTexturedHead(string build, int head, int back, int nose)
    {
        var path = paths.FindSampleFiles(build, "*.gba").SingleOrDefault();
        Assert.SkipWhen(path is null, $"{build} cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var pro = GbaS3DProRoster.Read(rom)[1];
        var header = rom.AsSpan(pro.ModelOffset, GbaS3DModel.HeaderSize).ToArray();
        var source = new GbaS3DNativeSource(header, rom) { Pro = pro };
        var document = ModelDocument.CreateNative(pro.Name, ModelSourceKind.GbaModel, source);
        GbaS3DGeometryWriter.Populate(document, source);
        var token = TestContext.Current.CancellationToken;
        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, pro.Name, out var scene, out var reason, token), reason);
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(pose, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.NotNull(source.Portrait);
        Assert.True(source.Portrait.TryFrame(pose, bounds, 1, out var frame, token));

        var model = GbaS3DGeometryWriter.Locate(source);
        var poseVertices = GbaS3DGeometryWriter.PoseOf(model, 0);
        var start = model.Parts.Take(head).Sum(part => part.VertexCount);
        var forward = poseVertices[start + nose] - poseVertices[start + back];
        var opening = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token, source.Portrait);
        Assert.NotNull(opening);
        Assert.True(Vector3.Dot(-opening.Forward, Vector3.Normalize(new Vector3(forward.X, 0, forward.Z))) > .95f);
        var projected = GbaS3DModel.ReadFaces(model).Where(face => face.Part == head && pro.DrawsFace(face))
            .SelectMany(face => new[] { face.V0, face.V1, face.V2 }).Distinct()
            .Select(index => Vector4.Transform(new Vector4(poseVertices[start + index], 1), frame.ViewProjection))
            .Select(clip => (1f - clip.Y / clip.W) * .5f).ToArray();
        Assert.InRange(projected.Min(), .05f, .09f);
        Assert.InRange(projected.Max(), .69f, .79f);
        Assert.Single(scene.Images);
        var sampler = Assert.Single(scene.Samplers);
        Assert.Equal(SceneTextureFilter.Nearest, sampler.MinFilter);
        Assert.Equal(SceneTextureFilter.Nearest, sampler.MagFilter);
        Assert.All(scene.Materials, material => Assert.Equal(SceneAlphaMode.Mask, material.AlphaMode));
    }

    [CorpusFact]
    public void DownhillJamProPortraitsFaceTheChinAndCropTheHeadInTheDisplayedPose()
    {
        var path = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)",
            "Tony Hawk's Downhill Jam (USA).gba");
        Assert.SkipWhen(path is null, "Downhill Jam GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var poses = GbaDhjRiderCatalog.ReadPoses(rom);
        Assert.NotNull(poses);
        const int clip = GbaDhjRiderCatalog.PreviewClip;
        var token = TestContext.Current.CancellationToken;
        var pros = GbaDhjRiderCatalog.List(rom, token).Where(rider => rider.Index < 10).ToArray();
        Assert.Equal(10, pros.Length);

        // Independent original vertex ordinals. The rear centre and chin have different seam
        // copies and numbering across the authored bodies, even within the same rigid group.
        int[] back = [3, 3, 17, 17, 3, 3, 17, 3, 17, 2];
        int[] chin = [5, 5, 19, 19, 5, 5, 19, 5, 19, 3];
        foreach (var rider in pros)
        {
            var model = rider.Model;
            var skin = GbaDhjSkin.TryRead(rom, model);
            Assert.NotNull(skin);
            var source = new GbaDhjRiderNativeSource(rider, skin, clip);
            var tick = rider.Index == 9 ? 4 : 0;
            var original = GbaDhjModel.ReadPoseFrame(rom, poses, clip, tick);
            Slfx77.Multitool.Core.Models.ModelDocument? scene;
            if (tick == 0)
            {
                var document = GbaDhjModelGeometryWriter.Build(rom, model, original, rider.DisplayName, native: source);
                Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, rider.EntryName, out scene, out var reason, token), reason);
            }
            else
            {
                var document = GbaDhjAnimatedModelWriter.TryBuild(rom, model, poses, clip, rider.DisplayName, source, token);
                Assert.NotNull(document);
                Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, rider.EntryName, clip, out scene, out var reason, token), reason);
            }
            var evaluator = new ScenePoseEvaluator(scene, token);
            var pose = evaluator.CreateWorkspace(0, token);
            if (tick == 0) evaluator.EvaluateRest(pose, token);
            else evaluator.EvaluateClip(pose, 0, tick / GbaDhjAnimatedModelWriter.PoseRecordsPerSecond, token);

            var bounds = ScenePoseBounds.Measure(pose, token);
            Assert.NotNull(bounds);
            var portrait = GbaSkaterPortrait.FromSource(source);
            Assert.NotNull(portrait);
            Assert.True(portrait.TryFrame(pose, bounds, 1, out var frame, token));
            var vertices = GbaDhjModel.ReadVertices(rom, model);
            var points = GbaDhjModelGeometryWriter.ApplyPose(vertices, model.VertexCounts, original)
                .Select(GbaDhjModelGeometryWriter.ToGlb).ToArray();
            var first = points.Length - model.VertexCounts[^1];
            var chinIndex = first + chin[rider.Index];
            var expected = points[chinIndex] - points[first + back[rider.Index]];
            var view = Assert.Single(MeshGuiRenderPolicy.ResolvePngViews(false, null, 0, pose, portrait));
            var azimuth = view.Azimuth * MathF.PI / 180;
            Assert.True(Vector3.Dot(Vector3.Normalize(new Vector3(expected.X, 0, expected.Z)),
                new Vector3(MathF.Cos(azimuth), 0, -MathF.Sin(azimuth))) > .999f);
            var headRows = Enumerable.Range(first, model.VertexCounts[^1])
                .Where(index => vertices[index].Z >= vertices[chinIndex].Z)
                .Select(index => Vector4.Transform(new Vector4(points[index], 1), frame.ViewProjection))
                .Select(point => (1f - point.Y / point.W) * .5f).ToArray();
            Assert.InRange(headRows.Min(), .06f, .08f);
            Assert.InRange(headRows.Max(), .68f, .77f);
        }
    }

    private static Vector2 Project(CameraFrame camera, sbyte[] vertex)
    {
        var point = GbaModelGeometryWriter.ToGlb(vertex);
        var clip = Vector4.Transform(new Vector4(point, 1), camera.ViewProjection);
        return new Vector2((1 + clip.X / clip.W) * .5f, (1 - clip.Y / clip.W) * .5f);
    }
}
