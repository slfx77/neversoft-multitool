// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Models;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises original-channel admission and real native deformation rather than an animation metadata marker.</summary>
public sealed class DffSkaNativePreviewTests
{
    [Fact]
    public void NativeClipPreservesKeysDurationMaterialsWeightsAndActualDeformation()
    {
        var token = TestContext.Current.CancellationToken;
        var document = Prepare();
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, "original.skn", out var scene, out var reason, token), reason);
        Shared.SceneValidation.ValidateStructure(scene, token);
        for (var bone = 0; bone < document.Skeletons[0].Bones.Count; bone++)
        {
            var node = scene.Nodes[2 + bone];
            Assert.NotNull(node.LocalLinearTrs);
            Assert.Equal(document.Skeletons[0].Bones[bone].LocalTransform, node.LocalTransform);
            Assert.Equal(Vector3.One, node.LocalLinearTrs.Value.Scale);
        }
        var clip = Assert.Single(scene.Animations);
        Assert.Equal(2f, clip.DurationSeconds); // Last source key is 1s; authored duration is independently 2s.
        Assert.Equal(document.Materials.Count, scene.Materials.Count);
        Assert.Equal(document.Textures.Count, scene.Images.Count);
        var original = Assert.Single(document.Animations);
        Assert.Equal(original.Channels.Count, clip.TransformTracks.Count);
        for (var index = 0; index < original.Channels.Count; index++)
        {
            Assert.Equal(original.Channels[index].Times, clip.TransformTracks[index].Times);
            Assert.Equal(original.Channels[index].Values, clip.TransformTracks[index].Values);
            Assert.Equal(2 + original.Channels[index].BoneIndex, clip.TransformTracks[index].NodeIndex);
        }
        var raw = Assert.IsType<RenderWareDffNativeSource>(document.NativeSource);
        var sourceSkin = raw.Clump.Atomics[0].SkinData!;
        var influences = scene.Meshes[0].Primitives[0].SkinInfluences!;
        Assert.Equal(sourceSkin.BoneWeights, influences.Weights);
        Assert.Equal(sourceSkin.BoneIndices.Select(static index => (int)index), influences.JointIndices);

        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(sample, 0, 0, token);
        var first = sample.Pose.GetWorldPositions(0).ToArray();
        evaluator.EvaluateClip(sample, 0, 1, token);
        var last = sample.Pose.GetWorldPositions(0).ToArray();
        Assert.True(first.Zip(last).Any(static pair => Vector3.Distance(pair.First, pair.Second) > .1f));

        var tracks = raw.SkaAnimations[0].Animation.BoneTracks;
        var globals = new Matrix4x4[2];
        for (var bone = 0; bone < 2; bone++)
        {
            // Independently compose exact endpoint Q/T, HAnim parents, IBM and the separate coordinate root.
            var local = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(tracks[bone].RotationKeys[1].Rotation)) *
                Matrix4x4.CreateTranslation(tracks[bone].TranslationKeys[1].Translation);
            globals[bone] = bone == 0 ? local : local * globals[0];
        }
        for (var vertex = 0; vertex < last.Length; vertex++)
        {
            var position = document.Meshes[0].Primitives[0].Vertices[vertex].Position;
            var expected = Vector3.Zero;
            for (var slot = 0; slot < 4; slot++)
            {
                var offset = vertex * 4 + slot;
                var bone = sourceSkin.BoneIndices[offset];
                var matrix = document.Skeletons[0].Bones[bone].InverseBindMatrix * globals[bone] *
                    document.Skeletons[0].RootTransform;
                expected += Vector3.Transform(position, matrix) * sourceSkin.BoneWeights[offset];
            }
            Assert.True(Vector3.Distance(expected, last[vertex]) < .00001f);
        }
        original.Channels[0].Values[4] = 99;
        tracks[0].TranslationKeys[1] = new SkaTranslationKey(1, new Vector3(99));
        evaluator.EvaluateClip(sample, 0, 1, token);
        Assert.Equal(last, sample.Pose.GetWorldPositions(0).ToArray());
    }

    [Theory]
    [InlineData("missing-channel")]
    [InlineData("extra-channel")]
    [InlineData("changed-key")]
    [InlineData("changed-time")]
    [InlineData("wrong-bone")]
    [InlineData("foreign-format")]
    [InlineData("platform-format")]
    [InlineData("custom-event")]
    [InlineData("nonfinite")]
    [InlineData("step-interpolation")]
    [InlineData("incomplete-payload")]
    [InlineData("duration")]
    public void IncompleteOrChangedSourceKeepsCompatibility(string variant)
    {
        var document = Prepare(variant);
        switch (variant)
        {
            case "missing-channel": document.Animations[0].Channels.RemoveAt(0); break;
            case "extra-channel": document.Animations[0].Channels.Add(document.Animations[0].Channels[0]); break;
            case "changed-key": document.Animations[0].Channels[0].Values[0] += .01f; break;
            case "nonfinite": document.Animations[0].Channels[0].Values[0] = float.NaN; break;
            case "changed-time": document.Animations[0].Channels[0].Times[1] = .5f; break;
            case "step-interpolation":
                var channel = document.Animations[0].Channels[0];
                document.Animations[0].Channels[0] = new ModelAnimationChannel
                {
                    SkeletonIndex = channel.SkeletonIndex, BoneIndex = channel.BoneIndex,
                    Property = channel.Property, Times = channel.Times, Values = channel.Values,
                    Interpolation = ModelAnimationInterpolation.Step
                };
                break;
        }
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, "original.skn", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void AuthoredConstantIdentityAndZeroChannelsAreNotSuppressed()
    {
        var document = Prepare("constant");
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, "original.skn", out var scene, out _,
            TestContext.Current.CancellationToken));
        Assert.Equal(4, Assert.Single(scene.Animations).TransformTracks.Count);
        Assert.All(scene.Animations[0].TransformTracks, static track => Assert.Single(track.Times));
        Assert.Throws<OperationCanceledException>(() =>
            DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, "original.skn", out _, out _, new CancellationToken(true)));
    }

    [Fact]
    public void ImplicitRootRotationRequiresTheExactIdentityLinearSlot()
    {
        var document = Prepare("implicit-root");
        var source = (RenderWareDffNativeSource)document.NativeSource!;
        var originalRoot = document.Skeletons[0].Bones[0];
        var transforms = new[]
        {
            Matrix4x4.CreateTranslation(2, -3, 4),
            Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(2, -3, 4),
            new Matrix4x4(1, .25f, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 2, -3, 4, 1)
        };
        for (var index = 0; index < transforms.Length; index++)
        {
            // Exercise animation admission independently; the full adapter additionally requires unchanged DFF binds.
            document.Skeletons[0].Bones[0] = new ModelBone
            {
                Name = originalRoot.Name, ParentIndex = originalRoot.ParentIndex, NativeChecksum = originalRoot.NativeChecksum,
                LocalTransform = transforms[index], InverseBindMatrix = originalRoot.InverseBindMatrix
            };
            var reason = DffSkaAnimationAdmission.Check(document, source, TestContext.Current.CancellationToken);
            Assert.Equal(index == 0, reason is null);
        }
    }

    [Fact]
    public void CaptureRequiresExactOriginalClipAndAnInRangeUnlayeredTime()
    {
        var document = Prepare();
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, "original.skn", out var scene, out _,
            TestContext.Current.CancellationToken));
        Assert.True(DffSkaAnimationAdmission.CanCapture(document, scene, State(.5f)));
        Assert.False(DffSkaAnimationAdmission.CanCapture(null, scene, State(.5f)));
        Assert.False(DffSkaAnimationAdmission.CanCapture(document, scene, State(2.1f)));
        Assert.False(DffSkaAnimationAdmission.CanCapture(document, scene, State(.5f, clip: 1)));
        Assert.False(DffSkaAnimationAdmission.CanCapture(document, scene, State(.5f, layered: true)));
        document.Animations[0].Channels[0].Values[0] += .01f;
        Assert.False(DffSkaAnimationAdmission.CanCapture(document, scene, State(.5f)));
    }

    private static SceneCaptureState State(float time, int clip = 0, bool layered = false) => new(0, 128, 128,
        CameraPose.LookAt(new Vector3(0, 0, -5), Vector3.Zero, Vector3.UnitY),
        CameraLens.Perspective(MathF.PI / 3, .01f, 100), Vector3.Zero, Vector3.UnitY, Vector3.One, 1, false,
        layered ? null : clip, layered ? 0 : time, 0,
        animationLayers: layered ? [new Shared.SceneAnimationLayer(clip, time)] : null);

    private static ModelDocument Prepare(string? variant = null)
    {
        var fixture = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        var native = (RenderWareDffNativeSource)fixture.NativeSource!;
        var tracks = Enumerable.Range(0, 2).Select(bone => new SkaBoneTrack
        {
            BoneIndex = variant == "wrong-bone" ? 7 : bone,
            RotationKeys = variant == "implicit-root" && bone == 0 ? [] :
                variant == "constant" ? [new(0, Quaternion.Identity)] :
                [new(0, Quaternion.Identity), new(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .25f * (bone + 1)))],
            TranslationKeys = variant == "constant" ? [new(0, Vector3.Zero)] :
                [new(0, bone == 0 ? new Vector3(2, -3, 4) : new Vector3(3, 2, -1)),
                new(1, bone == 0 ? new Vector3(5, -3, 4) : new Vector3(3, 3, -1))]
        }).ToArray();
        var animation = new SkaAnimation
        {
            Version = 957, Flags = variant == "foreign-format" ? 0u :
                variant == "platform-format" ? (1u << 31) | (1u << 28) : 1u << 31,
            Duration = variant == "duration" ? .5f : 2, BoneTracks = tracks,
            HasCompleteThps3Payload = variant != "incomplete-payload",
            CustomKeys = variant == "custom-event"
                ? [new SkaCustomKey { Timestamp = 0, Type = 4, Size = 12, Payload = [] }] : []
        };
        var originals = new[] { (Name: "idle", Animation: animation) };
        var document = ModelDocument.CreateNative("skin", ModelSourceKind.RenderWareDff,
            native with { SkaAnimations = originals });
        RwGeometryWriter.PopulateRwDff(document, native.Clump, native.TextureProvider);
        SkaAnimationWriter.PopulateSkaAnimations(document, 0, originals, SkaCompositionMode.Thps3Runtime,
            preserveConstantChannels: true);
        return document;
    }
}
