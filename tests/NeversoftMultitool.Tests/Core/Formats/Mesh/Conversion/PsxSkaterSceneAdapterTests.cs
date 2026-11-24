// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;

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
        var selected = PsxSkaterSelectPose.TryRead(source, token);
        Assert.NotNull(selected);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = new PsxAnimationOptions(), PsxDecodedAnimations = [(PsxSkaterSelectPose.ClipName, selected)],
            CancellationToken = token
        });
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(document, path, out var scene, out var reason, token), reason);

        var skin = Assert.Single(scene.Skins);
        var skeleton = Assert.Single(document.Skeletons);
        Assert.Equal(19, skin.JointNodeIndices.Count);
        Assert.Equal(skeleton.Bones.Select(b => b.Name), skin.JointNodeIndices.Select(j => scene.Nodes[j].Name));
        Assert.Equal(skeleton.Bones.Select(b => b.InverseBindMatrix), skin.InverseBindMatrices);
        var original = Assert.Single(document.Animations);
        var actual = Assert.Single(scene.Animations);
        Assert.Equal(original.Name, actual.Name);
        Assert.Equal(original.Channels.Count, actual.TransformTracks.Count);
        foreach (var (a, b) in original.Channels.Zip(actual.TransformTracks))
        {
            Assert.Equal(skin.JointNodeIndices[a.BoneIndex], b.NodeIndex);
            Assert.Equal(a.Times, b.Times);
            Assert.Equal(a.Values, b.Values);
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
}
