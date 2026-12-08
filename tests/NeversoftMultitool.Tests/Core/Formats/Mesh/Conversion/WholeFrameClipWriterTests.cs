// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using SceneInterpolation = Slfx77.Multitool.Core.Models.SceneInterpolation;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Each writer states a whole-frame clip's length from the model document in its own format: the native copy as
///     its duration, the GLB as one end key that holds the last frame, and the .blend as the manifest's tick rate. A
///     clip without <see cref="ModelAnimation.WholeFrames" /> is written as before. The clips are built by hand, so
///     these tests hold before any parser sets the record.
/// </summary>
public sealed class WholeFrameClipWriterTests
{
    private const int Frames = 4;
    private const float Rate = 30f;

    [Fact]
    public void NativeCopyLastsTheWholeFrameLength()
    {
        var document = CreateSkinnedDocument();
        document.Animations.Add(CreateClip("walk", ModelAnimationInterpolation.Step,
            new ModelAnimationWholeFrames(Frames, Rate)));

        var clip = Assert.Single(PsxV6SceneAdapter.CopyAnimations(document, [[10, 11, 12]],
            TestContext.Current.CancellationToken));

        Assert.Equal(Frames / Rate, clip.DurationSeconds);
        Assert.All(clip.TransformTracks, static track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));
    }

    [Fact]
    public void GlbHoldsTheLastWholeFrameForOneTickAndLeavesTheDocumentAlone()
    {
        var document = CreateSkinnedDocument();
        var source = CreateClip("walk", ModelAnimationInterpolation.Step, new ModelAnimationWholeFrames(Frames, Rate));
        document.Animations.Add(source);

        var animation = WriteGlbAnimation(document);

        Assert.Equal(Frames / Rate, animation.Duration, 6);
        var writtenTimes = Enumerable.Range(0, Frames + 1).Select(static frame => frame / Rate).ToArray();
        Assert.Contains(animation.Channels, static channel => channel.TargetNodePath == PropertyPath.rotation);
        Assert.Contains(animation.Channels, static channel => channel.TargetNodePath == PropertyPath.translation);
        foreach (var channel in animation.Channels)
        {
            if (channel.TargetNodePath == PropertyPath.rotation)
            {
                var sampler = channel.GetRotationSampler();
                Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
                var keys = sampler.GetLinearKeys().ToArray();
                Assert.Equal(writtenTimes, keys.Select(static key => key.Key));
                Assert.Equal(keys[^2].Value, keys[^1].Value);
            }
            else
            {
                Assert.Equal(PropertyPath.translation, channel.TargetNodePath);
                var sampler = channel.GetTranslationSampler();
                Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
                var keys = sampler.GetLinearKeys().ToArray();
                Assert.Equal(writtenTimes, keys.Select(static key => key.Key));
                Assert.Equal(keys[^2].Value, keys[^1].Value);
            }
        }

        Assert.All(source.Channels, static channel => Assert.Equal(Frames, channel.KeyCount));
    }

    [Fact]
    public void NativeAndGlbKeepKeysThatRunPastTheWholeFrameLength()
    {
        // A record whose keys outlast its stated length ends on its latest key in both writers.
        var document = CreateSkinnedDocument();
        document.Animations.Add(CreateClip("walk", ModelAnimationInterpolation.Step,
            new ModelAnimationWholeFrames(2, Rate)));

        var clip = Assert.Single(PsxV6SceneAdapter.CopyAnimations(document, [[10, 11, 12]],
            TestContext.Current.CancellationToken));
        var animation = WriteGlbAnimation(document);

        const float lastKey = (Frames - 1) / Rate;
        Assert.Equal(lastKey, clip.DurationSeconds);
        Assert.Equal(lastKey, animation.Duration, 6);
    }

    [Fact]
    public void InterpolatedClipEndsOnItsLastKeyInTheNativeCopyAndTheGlb()
    {
        var document = CreateSkinnedDocument();
        document.Animations.Add(CreateClip("walk", ModelAnimationInterpolation.Linear, null));

        var clip = Assert.Single(PsxV6SceneAdapter.CopyAnimations(document, [[10, 11, 12]],
            TestContext.Current.CancellationToken));
        var animation = WriteGlbAnimation(document);

        const float lastKey = (Frames - 1) / Rate;
        Assert.Equal(lastKey, clip.DurationSeconds);
        Assert.All(clip.TransformTracks, static track => Assert.Equal(SceneInterpolation.Linear, track.Interpolation));
        Assert.Equal(lastKey, animation.Duration, 6);
        Assert.All(animation.Channels, static channel => Assert.Equal(AnimationInterpolationMode.LINEAR,
            channel.TargetNodePath == PropertyPath.rotation
                ? channel.GetRotationSampler().InterpolationMode
                : channel.GetTranslationSampler().InterpolationMode));
    }

    [Fact]
    public void BlendManifestStatesTheTickRateOfWholeFrameClipsOnly()
    {
        var document = CreateSkinnedDocument();
        document.Animations.Add(CreateClip("walk", ModelAnimationInterpolation.Step,
            new ModelAnimationWholeFrames(Frames, Rate)));
        document.Animations.Add(CreateClip("n64_walk", ModelAnimationInterpolation.Linear, null));

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "whole_frames.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);

        var animations = manifest.RootElement.GetProperty("Animations").EnumerateArray().ToArray();
        Assert.Equal(2, animations.Length);
        Assert.Equal(Rate, animations[0].GetProperty("FramesPerSecond").GetSingle());
        Assert.All(animations[0].GetProperty("Channels").EnumerateArray(), static channel =>
        {
            Assert.Equal("Step", channel.GetProperty("Interpolation").GetString());
            Assert.Equal(Frames, channel.GetProperty("KeyCount").GetInt32());
        });
        Assert.False(animations[1].TryGetProperty("FramesPerSecond", out _));
        Assert.All(animations[1].GetProperty("Channels").EnumerateArray(),
            static channel => Assert.Equal("Linear", channel.GetProperty("Interpolation").GetString()));
    }

    // Qualified: the test project's own Core.Formats.Animation namespace would otherwise take the name.
    private static SharpGLTF.Schema2.Animation WriteGlbAnimation(ModelDocument document)
    {
        var (glbBytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glbBytes);
        using var stream = new MemoryStream(glbBytes, false);
        return Assert.Single(ModelRoot.ReadGLB(stream).LogicalAnimations);
    }

    /// <summary>The root turns about Y and the mid bone moves along X, one key per frame at <c>k / 30</c>.</summary>
    private static ModelAnimation CreateClip(string name, ModelAnimationInterpolation interpolation,
        ModelAnimationWholeFrames? wholeFrames)
    {
        var times = new float[Frames];
        var rotations = new float[Frames * 4];
        var translations = new float[Frames * 3];
        for (var frame = 0; frame < Frames; frame++)
        {
            times[frame] = frame / Rate;
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, frame * 0.25f);
            rotations[frame * 4] = turn.X;
            rotations[frame * 4 + 1] = turn.Y;
            rotations[frame * 4 + 2] = turn.Z;
            rotations[frame * 4 + 3] = turn.W;
            translations[frame * 3] = 1f + frame;
        }

        return new ModelAnimation
        {
            Name = name,
            WholeFrames = wholeFrames,
            Channels =
            {
                new ModelAnimationChannel
                {
                    SkeletonIndex = 0,
                    BoneIndex = 0,
                    Property = ModelAnimationProperty.Rotation,
                    Times = times,
                    Values = rotations,
                    Interpolation = interpolation
                },
                new ModelAnimationChannel
                {
                    SkeletonIndex = 0,
                    BoneIndex = 1,
                    Property = ModelAnimationProperty.Translation,
                    Times = times,
                    Values = translations,
                    Interpolation = interpolation
                }
            }
        };
    }

    /// <summary>A triangle skinned to the root of a three-bone chain, so every writer publishes the skeleton.</summary>
    private static ModelDocument CreateSkinnedDocument()
    {
        var document = new ModelDocument { Name = "whole_frames" };
        document.Materials.Add(new RenderMaterial { Name = "mat", BaseColor = Vector4.One });
        var skeleton = new ModelSkeleton { Name = "rig" };
        skeleton.Bones.Add(new ModelBone { Name = "root", ParentIndex = -1 });
        skeleton.Bones.Add(new ModelBone { Name = "mid", ParentIndex = 0 });
        skeleton.Bones.Add(new ModelBone { Name = "leaf", ParentIndex = 1 });
        document.Skeletons.Add(skeleton);

        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "primitive",
            MaterialIndex = 0,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences =
                [
                    ModelBoneInfluences.Single(0),
                    ModelBoneInfluences.Single(0),
                    ModelBoneInfluences.Single(0)
                ]
            }
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "node", MeshIndex = 0 });
        return document;
    }
}
