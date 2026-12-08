// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps2PsxSkaterSceneTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    [Theory]
    [InlineData("hawk2.psx", 15, 49, -27.02009f, 4.55556f, 5.72638f)]
    [InlineData("cab.psx", 12, 49, -27.02009f, 4.55556f, 5.72638f)]
    [InlineData("muska2.psx", 15, 49, -27.02009f, 4.55556f, 5.72638f)]
    [InlineData("steam2.psx", 15, 46, -27.01258f, 4.54873f, 5.68343f)]
    [InlineData("secret3.psx", 15, 50, 11.46237f, -7.03025f, -.17640f)]
    public void SelectedMenuSlotKeepsIndependentBoardAndFramesTheOriginalHead(string file, int headIndex,
        int frames, float boardX, float boardY, float boardZ)
    {
        var token = TestContext.Current.CancellationToken;
        var exe = paths.FindSampleFile(Retail, ThpsPsxRoster.Thps2ExecutableName);
        Assert.SkipWhen(exe is null, "The original US THPS2 PlayStation disc is unavailable.");
        var row = Assert.Single(ThpsPsxRoster.Read(File.ReadAllBytes(exe)), r => r.GameplayFile == file);
        var source = new FileSystemAssetSource(Path.Combine(Path.GetDirectoryName(exe)!, "CD", file));
        var model = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(model);
        var clip = ThpsPsxSkaterPose.TryRead(source, model, row, token);
        Assert.NotNull(clip);
        Assert.Equal(frames, clip.Animation.FrameCount);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = file, SourceKind = ModelSourceKind.Psx, OutputStem = row.Name,
            PsxAnimationOptions = new PsxAnimationOptions(), PsxAnimationClips = [clip], CancellationToken = token
        });
        Assert.True(PsxSkaterSceneAdapter.TryAdapt(document, file, out var scene, out var reason, token), reason);
        var skin = Assert.Single(scene.Skins);
        var bones = Assert.Single(document.Skeletons).Bones;
        Assert.EndsWith("_head", bones[headIndex].Name, StringComparison.OrdinalIgnoreCase);
        var board = bones.FindIndex(b => b.Name.EndsWith("_board", StringComparison.OrdinalIgnoreCase));
        Assert.True(board >= 0);
        Assert.Equal(-1, bones[board].ParentIndex);
        Assert.NotNull(clip.TranslationParentIndices);
        Assert.EndsWith("_pelvis", bones[clip.TranslationParentIndices[board]].Name, StringComparison.OrdinalIgnoreCase);
        // Every whole frame, the last included, is held for one 30 Hz tick.
        Assert.Equal(frames / 30f, Assert.Single(scene.Animations).DurationSeconds);
        Assert.All(Assert.Single(scene.Animations).TransformTracks,
            static track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));
        Assert.Equal(document.TriangleCount, scene.Meshes.SelectMany(m => m.Primitives).Sum(p => p.Indices.Count / 3));
        Assert.NotEmpty(scene.Images);
        Assert.All(scene.Samplers, sampler => Assert.Equal(SceneTextureFilter.Nearest, sampler.MagFilter));
        var originalParts = Assert.Single(document.Meshes).Primitives;
        var nativeParts = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(originalParts.Count, nativeParts.Count);
        var hasOverbright = false;
        for (var i = 0; i < originalParts.Count; i++)
        {
            var original = originalParts[i];
            var native = nativeParts[i];
            Assert.Equal(original.MaterialIndex, native.MaterialIndex);
            var material = document.Materials[original.MaterialIndex];
            var nativeMaterial = scene.Materials[original.MaterialIndex];
            Assert.Equal(material.TextureIndex, nativeMaterial.Texture?.ImageIndex);
            Assert.Equal(original.Vertices.Length, native.Vertices.Count);
            for (var corner = 0; corner < original.Vertices.Length; corner++)
            {
                var color = original.Vertices[corner].Color;
                hasOverbright |= color.X > 1 || color.Y > 1 || color.Z > 1;
                var lowered = native.Vertices[corner].Color;
                Assert.Equal(lowered, Vector4.Clamp(lowered, Vector4.Zero, Vector4.One));
                Assert.Equal(color.W, lowered.W);
                // The stock shader multiplies these in linear light before texture sampling/lighting.
                Assert.Equal(Rgb(color * material.BaseColor), Rgb(lowered * nativeMaterial.BaseColor));
            }
        }
        Assert.Equal(file == "secret3.psx", hasOverbright);

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0, token);
        // Decoded independently from the selected bank's six first-frame s16s
        // for pelvis and board: apply the pelvis YXZ to board T, add pelvis T,
        // divide by the super vertex divisor and convert PSX Y/Z to scene axes.
        var worldBoard = pose.WorldMatrices.Span[skin.JointNodeIndices[board]].Translation;
        Assert.True(Vector3.Distance(worldBoard, new Vector3(boardX, boardY, boardZ)) < .001f);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(PsxSkaterPortrait.TryFrame(pose, bounds, 1, out var portrait, token));
        var forward = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, pose.GetSkinMatrices(0).Span[headIndex]));
        Assert.True(Vector3.Dot(-portrait.Pose.Forward, forward) > .9f);
        var opening = MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token);
        Assert.NotNull(opening);
        var horizontal = Vector3.Normalize(new Vector3(forward.X, 0, forward.Z));
        Assert.True(Vector3.Dot(-opening.Forward, horizontal) > .95f);
    }

    private static Vector3 Rgb(Vector4 color) => new(color.X, color.Y, color.Z);
}
