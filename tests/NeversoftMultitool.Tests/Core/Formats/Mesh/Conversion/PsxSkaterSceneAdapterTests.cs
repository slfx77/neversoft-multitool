// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxSkaterSceneAdapterTests(TestPaths paths)
{
    [Theory]
    [InlineData("hawk", false)]
    [InlineData("steamr", true)]
    [InlineData("rowley", false)]
    public void PreservesOriginalSelectedSkaterGeometryTextureAndPose(string stem, bool halfBlend)
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", $"{stem}.psx");
        Assert.SkipWhen(path is null, "The original THPS1 PlayStation disc files are unavailable.");
        var source = new FileSystemAssetSource(path);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            CancellationToken = token
        });
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(document, path, out var scene, out var reason, token), reason);

        var skin = Assert.Single(scene.Skins);
        var skeleton = Assert.Single(document.Skeletons);
        Assert.Equal(19, skin.JointNodeIndices.Count);
        Assert.Equal(skeleton.Bones.Select(b => b.Name), skin.JointNodeIndices.Select(j => scene.Nodes[j].Name));
        Assert.Equal(skeleton.Bones.Select(b => b.InverseBindMatrix), skin.InverseBindMatrices);
        var original = Assert.Single(document.Animations);
        Assert.Equal(PsxSkaterSelectPose.ClipName, original.Name);
        // 29 whole frames: the last key is frame 28, and the clip holds it for one tick.
        Assert.Equal(28f / 30f, original.Channels.Max(channel => channel.Times[^1]));
        Assert.Equal(29f / 30f, original.DurationSeconds);
        var actual = Assert.Single(scene.Animations);
        Assert.Equal(original.Name, actual.Name);
        Assert.Equal(29f / 30f, actual.DurationSeconds);
        Assert.Equal(original.Channels.Count, actual.TransformTracks.Count);
        foreach (var (a, b) in original.Channels.Zip(actual.TransformTracks))
        {
            Assert.Equal(skin.JointNodeIndices[a.BoneIndex], b.NodeIndex);
            Assert.Equal(a.Times, b.Times);
            Assert.Equal(a.Values, b.Values);
            Assert.Equal(ModelAnimationInterpolation.Step, a.Interpolation);
            Assert.Equal(SceneInterpolation.Step, b.Interpolation);
        }

        var copy = Assert.Single(scene.Meshes);
        foreach (var (a, b) in Assert.Single(document.Meshes).Primitives.Zip(copy.Primitives))
        {
            Assert.Equal(a.MaterialIndex, b.MaterialIndex);
            Assert.Equal(a.Indices, b.Indices);
            Assert.Equal(a.Vertices.Select(v => v.TexCoord), b.Vertices.Select(v => v.TexCoord));
            Assert.Equal(a.Vertices.Select(v => v.Position), b.Vertices.Select(v => v.Position));
            Assert.NotNull(b.SkinInfluences);
            Assert.Equal(a.Skin!.Influences.Select(v => v.Joint0),
                b.SkinInfluences.JointIndices.Where((_, i) => i % b.SkinInfluences.InfluencesPerVertex == 0));
        }
        Assert.Equal(document.Textures.Count, scene.Images.Count);
        foreach (var (texture, image) in document.Textures.Zip(scene.Images)) Assert.Equal(texture.PngBytes, image.CopyContent());
        Assert.All(scene.Samplers, s =>
        {
            Assert.Equal(SceneTextureWrap.Repeat, s.WrapU);
            Assert.Equal(SceneTextureWrap.Repeat, s.WrapV);
            Assert.Equal(SceneTextureFilter.Nearest, s.MagFilter);
        });
        Assert.Contains(scene.Materials, m => m.AlphaMode == SceneAlphaMode.Mask);
        var blends = PsxSkaterSceneAdapter.DisplayBlendMaterials(scene);
        if (halfBlend)
        {
            var material = scene.Materials[Assert.Single(blends)];
            Assert.Equal(.5f, 128f / 255f * material.BaseColor.W);
        }
        else
        {
            Assert.Empty(blends);
        }
        var evaluator = new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, PsxSkaterSelectPose.SampleTimeSeconds, token);
        Assert.NotNull(ScenePoseBounds.Measure(pose, token));
        var opening = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token);
        Assert.NotNull(opening);
        var head = skeleton.Bones.Select((bone, index) => (bone, index))
            .Single(row => row.bone.Name.EndsWith("_head", StringComparison.OrdinalIgnoreCase)).index;
        var direction = Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[head]);
        var forward = Vector3.Normalize(new Vector3(direction.X, 0, direction.Z));
        Assert.True(Vector3.Dot(-opening.Forward, forward) > .95f);
    }

    [Fact]
    public void SelectClipHoldsEachWholeFrameForOneTick()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "hawk.psx");
        Assert.SkipWhen(path is null, "The original THPS1 PlayStation disc files are unavailable.");
        var source = new FileSystemAssetSource(path);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "hawk", SourceKind = ModelSourceKind.Psx,
            CancellationToken = token
        });
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(document, path, out var scene, out var reason, token), reason);
        var frames = Assert.Single(document.Animations).WholeFrames;
        Assert.NotNull(frames);
        Assert.Equal(29, frames.FrameCount);
        Assert.Equal(frames.DurationSeconds, Assert.Single(scene.Animations).DurationSeconds);

        // CSuper::UpdateFrame keeps only the whole frame, so halfway to the next tick the game still shows frame k.
        var evaluator = new ScenePoseEvaluator(scene, token);
        var atFrame = evaluator.CreateWorkspace(0, token);
        var between = evaluator.CreateWorkspace(0, token);
        for (var frame = 0; frame < frames.FrameCount; frame++)
        {
            evaluator.EvaluateClip(atFrame, 0, frame / 30f, token);
            evaluator.EvaluateClip(between, 0, (frame + .5f) / 30f, token);
            Assert.Equal(atFrame.WorldMatrices.ToArray(), between.WorldMatrices.ToArray());
        }

        // Just before the clip ends, the last frame is still shown: it is held for a whole tick like every other.
        evaluator.EvaluateClip(atFrame, 0, (frames.FrameCount - 1) / 30f, token);
        evaluator.EvaluateClip(between, 0, frames.DurationSeconds - 1e-4f, token);
        Assert.Equal(atFrame.WorldMatrices.ToArray(), between.WorldMatrices.ToArray());
    }

    [CorpusFact]
    public void StandaloneGameplayStaysEditableAndFrontEndCarriesItsOwnAction()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "hawk.psx");
        Assert.SkipWhen(path is null, "The original THPS1 PlayStation disc files are unavailable.");
        var token = TestContext.Current.CancellationToken;
        var menu = FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(path)!, "hawk_fe.psx");
        Assert.NotNull(menu);
        var parser = new MeshModelParser();
        NmtModelDocument Parse(AssetSource source, IReadOnlyList<PsxAnimationClip>? clips = null) => parser.Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = source.EntryName, SourceKind = ModelSourceKind.Psx,
            PsxAnimationClips = clips, PsxAnimationOptions = clips is null ? null : new PsxAnimationOptions(),
            CancellationToken = token
        });

        var isolated = Parse(new IsolatedBank(path));
        Assert.Empty(isolated.Animations);
        Assert.Equal(19, Assert.Single(isolated.Skeletons).Bones.Count);
        Assert.Empty(Parse(new IsolatedBank(path, "hawk_fe.psx")).Animations);
        var action = Assert.Single(Parse(new IsolatedBank(menu)).Animations);
        Assert.Equal(PsxSkaterSelectPose.ClipName, action.Name);
        Assert.Equal(28f / 30f, action.Channels.Max(channel => channel.Times[^1]));
        // A bank with no executable in reach is not known to be a PlayStation file, so its clip stays interpolated.
        Assert.Null(action.DurationSeconds);

        var original = new FileSystemAssetSource(path);
        Assert.Empty(Parse(original, []).Animations);
        var selected = PsxSkaterSelectPose.TryRead(original, token);
        Assert.NotNull(selected);
        Assert.Equal("Explicit selection", Assert.Single(Parse(original,
            [new PsxAnimationClip("Explicit selection", selected)]).Animations).Name);
    }

    private sealed class IsolatedBank(string path, string? damagedSibling = null) : AssetSource
    {
        public override string EntryName => Path.GetFileName(path);
        public override string DisplayName => EntryName;
        public override byte[] ReadBytes() => File.ReadAllBytes(path);
        public override bool CompanionExists(string nameWithExtension) => false;
        public override byte[]? TryReadCompanion(string nameWithExtension) => null;
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => null;
        public override byte[]? TryReadRelativeCompanion(string relativePath) =>
            relativePath == damagedSibling ? throw new InvalidDataException("Damaged archive member.") : null;
    }
}
