// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks direct PSX v6 copying against authored corner, palette and seconds-based pose expectations.</summary>
public sealed class PsxV6SceneAdapterTests
{
    private static readonly int[] FirstJointSlots = [1, 0, 1, 0];
    private static readonly float[] FirstWeightSlots = [0.75f, 0.25f, 0, 0];
    private static readonly float[] TrackSeconds = [0, 2];

    /// <summary>Retains split corners, triangle winding and rigid placement without borrowing mutable source arrays.</summary>
    [Fact]
    public void EmittedCornersAndIndicesRemainOrderedAndIndependentlyOwned()
    {
        var source = Fixture();
        var primitive = source.Meshes[0].Primitives[0];
        var vertices = primitive.Vertices.ToArray();
        var indices = primitive.Indices.ToArray();
        var nodeTransform = Matrix4x4.CreateTranslation(7, -3, 5);
        source.Nodes[0] = new ModelNode { Name = "placed", MeshIndex = 0, Transform = nodeTransform };

        var scene = Adapt(source);
        var copied = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal("PSX", scene.SourceFormat);
        Assert.Equal("occurrence:17/control.PSX", scene.SourceIdentity);
        Assert.Equal(indices, copied.Indices);
        Assert.Equal(6, copied.Vertices.Count);
        for (var corner = 0; corner < vertices.Length; corner++)
        {
            Assert.Equal(vertices[corner].Position, copied.Vertices[corner].Position);
            Assert.Equal(vertices[corner].Normal, copied.Vertices[corner].Normal);
            Assert.Equal(vertices[corner].Color, copied.Vertices[corner].Color);
            Assert.Equal(vertices[corner].TexCoord, copied.Vertices[corner].TexCoord);
        }
        Assert.Equal(nodeTransform, scene.Nodes[0].LocalTransform);
        Assert.Equal(vertices, primitive.Vertices);
        Assert.Equal(indices, primitive.Indices);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1), scene.Materials[0].BaseColor);

        var evaluator = new ScenePoseEvaluator(scene, TestContext.Current.CancellationToken);
        var pose = evaluator.CreateWorkspace(0, 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(pose, TestContext.Current.CancellationToken);
        AssertNear(new Vector3(8, -1, 8), pose.GetWorldPositions(0).Span[0]);

        primitive.Vertices[0] = vertices[0] with { Position = new Vector3(99) };
        primitive.Indices[0] = 5;
        source.Materials[0].BaseColor = Vector4.Zero;
        source.Nodes.Clear();
        Assert.Equal(vertices[0].Position, copied.Vertices[0].Position);
        Assert.Equal(indices, copied.Indices);
        Assert.Equal(nodeTransform, scene.Nodes[0].LocalTransform);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 1), scene.Materials[0].BaseColor);
    }

    /// <summary>Keeps duplicate-named skeletons distinct, preserving exact roots, inverse binds and ordered influence slots.</summary>
    [Fact]
    public void DistinctPalettesRetainRootPlacementAndAllInfluenceSlots()
    {
        var source = SkinnedFixture(twoSkeletons: true);
        var originalInfluences = source.Meshes[0].Primitives[0].Skin!.Influences.ToArray();
        var animation = new ModelAnimation { Name = "second duplicate palette" };
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 1, BoneIndex = 0, Property = ModelAnimationProperty.Translation,
            Times = [0, 2], Values = [2, 0, 0, -2, 0, 0]
        });
        source.Animations.Add(animation);
        var scene = Adapt(source);
        Assert.Equal(2, scene.Skins.Count);
        Assert.Equal(2, scene.Scenes.Count);
        Assert.Equal(0, scene.Nodes[0].SkinIndex);
        Assert.Equal(1, scene.Nodes[1].SkinIndex);
        Assert.Empty(scene.Skins[0].JointNodeIndices.Intersect(scene.Skins[1].JointNodeIndices));

        for (var skeletonIndex = 0; skeletonIndex < source.Skeletons.Count; skeletonIndex++)
        {
            var expected = source.Skeletons[skeletonIndex];
            var actual = scene.Skins[skeletonIndex];
            var root = Assert.IsType<int>(actual.SkeletonRootNodeIndex);
            Assert.Equal(expected.RootTransform, scene.Nodes[root].LocalTransform);
            Assert.Contains(root, scene.Scenes[skeletonIndex].RootNodeIndices);
            Assert.Equal(expected.Bones.Select(bone => bone.InverseBindMatrix), actual.InverseBindMatrices);
            Assert.Equal(expected.Bones.Select(bone => bone.Name),
                actual.JointNodeIndices.Select(index => scene.Nodes[index].Name));
            Assert.Contains(actual.JointNodeIndices[1], scene.Nodes[actual.JointNodeIndices[0]].Children);
            var influences = Assert.IsType<SceneSkinInfluences>(scene.Meshes[skeletonIndex].Primitives[0].SkinInfluences);
            Assert.Equal(4, influences.InfluencesPerVertex);
            Assert.Equal(FirstJointSlots, influences.JointIndices.Take(4));
            Assert.Equal(FirstWeightSlots, influences.Weights.Take(4));
        }

        var evaluator = new ScenePoseEvaluator(scene, TestContext.Current.CancellationToken);
        var first = evaluator.CreateWorkspace(0, 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(first, TestContext.Current.CancellationToken);
        AssertNear(new Vector3(11, 0, 8), first.GetWorldPositions(0).Span[0]);
        AssertNear(new Vector3(10, -2, 5), first.GetSkinMatrices(0).Span[0].Translation);
        AssertNear(new Vector3(10, -2, 5), first.GetSkinMatrices(0).Span[1].Translation);
        var second = evaluator.CreateWorkspace(1, 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateRest(second, TestContext.Current.CancellationToken);
        AssertNear(new Vector3(-6, 8, 6), second.GetWorldPositions(0).Span[0]);
        Assert.Equal(scene.Skins[1].JointNodeIndices[0], Assert.Single(Assert.Single(scene.Animations).TransformTracks).NodeIndex);
        evaluator.EvaluateClip(first, 0, 1, TestContext.Current.CancellationToken);
        evaluator.EvaluateClip(second, 0, 1, TestContext.Current.CancellationToken);
        AssertNear(new Vector3(11, 0, 8), first.GetWorldPositions(0).Span[0]);
        AssertNear(new Vector3(-6, 6, 6), second.GetWorldPositions(0).Span[0]);

        Assert.Equal(originalInfluences, source.Meshes[0].Primitives[0].Skin!.Influences);
        source.Meshes[0].Primitives[0].Skin!.Influences[0] = ModelBoneInfluences.Single(0);
        source.Skeletons[0].Bones.Clear();
        Assert.Equal(FirstJointSlots, scene.Meshes[0].Primitives[0].SkinInfluences!.JointIndices.Take(4));
        Assert.Equal(2, scene.Skins[0].JointNodeIndices.Count);
    }

    /// <summary>Copies existing track seconds and interpolation unchanged and samples a discriminating midpoint pose.</summary>
    /// <param name="interpolation">The already selected component interpolation to retain.</param>
    /// <param name="expectedX">The independently derived weighted position at one second.</param>
    [Theory]
    [InlineData(ModelAnimationInterpolation.Linear, 14.5f)]
    [InlineData(ModelAnimationInterpolation.Step, 11f)]
    public void ExistingSecondsTracksKeepInterpolationAndTargetTheExactBone(
        ModelAnimationInterpolation interpolation, float expectedX)
    {
        var source = SkinnedFixture(twoSkeletons: false);
        AddAnimation(source, interpolation);
        var scene = Adapt(source);
        var animation = Assert.Single(scene.Animations);
        Assert.Null(animation.Clock);
        Assert.Null(animation.Timing);
        Assert.Equal(2f, animation.DurationSeconds);
        Assert.Equal(2, animation.TransformTracks.Count);
        var palette = Assert.Single(scene.Skins).JointNodeIndices;
        var original = source.Animations[0].Channels;
        for (var channel = 0; channel < original.Count; channel++)
        {
            var track = animation.TransformTracks[channel];
            Assert.Equal(palette[original[channel].BoneIndex], track.NodeIndex);
            Assert.Equal(original[channel].Times, track.Times);
            Assert.Equal(original[channel].Values, track.Values);
            Assert.Equal(interpolation == ModelAnimationInterpolation.Step ? SceneInterpolation.Step : SceneInterpolation.Linear,
                track.Interpolation);
        }
        Assert.Equal(SceneTransformProperty.Translation, animation.TransformTracks[0].Property);
        Assert.Equal(SceneTransformProperty.Rotation, animation.TransformTracks[1].Property);

        var evaluator = new ScenePoseEvaluator(scene, TestContext.Current.CancellationToken);
        var pose = evaluator.CreateWorkspace(0, 1024 * 1024, TestContext.Current.CancellationToken);
        evaluator.EvaluateClip(pose, 0, 1, TestContext.Current.CancellationToken);
        AssertNear(new Vector3(expectedX, 0, 8), pose.GetWorldPositions(0).Span[0]);
        Assert.Equal(1f, pose.SampleTimeSeconds);
        original[0].Times[1] = 99;
        original[0].Values[0] = 99;
        Assert.Equal(TrackSeconds, animation.TransformTracks[0].Times);
        Assert.NotEqual(99, animation.TransformTracks[0].Values[0]);
    }

    /// <summary>Refuses unsupported domains instead of quietly dropping source interpretation or mesh-wide skin choices.</summary>
    /// <param name="capability">The one unsupported declaration introduced into an otherwise admitted source.</param>
    [Theory]
    [InlineData("v4")]
    [InlineData("generic")]
    [InlineData("visibility")]
    [InlineData("morph")]
    [InlineData("vertex-effects")]
    [InlineData("metadata")]
    [InlineData("mixed-skin")]
    [InlineData("cubic")]
    public void UnsupportedDomainsReturnAnExplicitReasonWithoutAScene(string capability)
    {
        ModelDocument source;
        if (capability == "cubic")
        {
            source = SkinnedFixture(twoSkeletons: false);
        }
        else
        {
            var version = capability == "v4" ? (ushort)4 : (ushort)6;
            var kind = capability == "generic" ? ModelSourceKind.Generic : ModelSourceKind.Psx;
            source = Fixture(version, kind);
        }
        var primitive = source.Meshes[0].Primitives[0];
        switch (capability)
        {
            case "visibility":
                source.VisibilityGroups.Add(new ModelVisibilityGroup
                {
                    Id = "variant", Label = "variant", DefaultEnabled = true, IsEnabled = true,
                    Source = ModelVisibilityGroupSource.AlternateGeometry, SourceReference = "object:3"
                });
                break;
            case "morph":
                source.Meshes[0].Primitives[0] = new ModelPrimitive
                {
                    Name = primitive.Name, MaterialIndex = 0, Vertices = primitive.Vertices, Indices = primitive.Indices,
                    MorphTargets = [new ModelMorphTarget { Name = "shape", PositionDeltas = new Vector3[6] }]
                };
                break;
            case "vertex-effects":
                primitive.Vertices[0] = primitive.Vertices[0] with { ColourPulseChannel = 1 };
                break;
            case "metadata":
                source.NativeMetadata.Add(new PsxColourPulseTableMetadata([]));
                break;
            case "mixed-skin":
                source.Skeletons.Add(Skeleton(Matrix4x4.Identity));
                source.Meshes[0].Primitives.Add(Primitive(0));
                break;
            case "cubic":
                AddAnimation(source, ModelAnimationInterpolation.CubicSpline);
                break;
        }
        var before = primitive.Vertices.ToArray();
        Assert.False(PsxV6SceneAdapter.TryAdapt(source, "occurrence:17/control.PSX", out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(before, primitive.Vertices);
    }

    /// <summary>Rejects malformed reference and clock domains instead of repairing, renumbering or publishing partial content.</summary>
    /// <param name="defect">The invalid original reference or key ordering.</param>
    [Theory]
    [InlineData("triangle-index")]
    [InlineData("joint-index")]
    [InlineData("parent-cycle")]
    [InlineData("key-order")]
    public void MalformedDomainsFailValidation(string defect)
    {
        var source = SkinnedFixture(twoSkeletons: false);
        switch (defect)
        {
            case "triangle-index": source.Meshes[0].Primitives[0].Indices[0] = 6; break;
            case "joint-index": source.Meshes[0].Primitives[0].Skin!.Influences[0] = ModelBoneInfluences.Single(2); break;
            case "parent-cycle":
                source.Skeletons[0].Bones[0] = new ModelBone { Name = "joint", ParentIndex = 1 };
                break;
            case "key-order":
                AddAnimation(source, ModelAnimationInterpolation.Linear);
                source.Animations[0].Channels[0].Times[1] = -1;
                break;
        }
        Assert.Throws<InvalidDataException>(() => PsxV6SceneAdapter.TryAdapt(source, null, out _, out _,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Honors the caller's token before either valid copying or unsupported-source fallback can publish a result.</summary>
    [Fact]
    public void CancellationPreservesTheCallerTokenAndSourceBuffers()
    {
        var source = SkinnedFixture(twoSkeletons: false);
        var vertices = source.Meshes[0].Primitives[0].Vertices.ToArray();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            PsxV6SceneAdapter.TryAdapt(source, null, out _, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(vertices, source.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Requires complete admission without invoking the texture resolver or passing through a GLB intermediate.</summary>
    /// <param name="source">The already emitted source document.</param>
    /// <returns>The independently owned admitted Shared document.</returns>
    private static SharedModelDocument Adapt(ModelDocument source)
    {
        Assert.True(PsxV6SceneAdapter.TryAdapt(source, "occurrence:17/control.PSX", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Null(reason);
        return scene;
    }

    /// <summary>Authors split-corner triangles with distinct colors, normals and UV seams in emitted coordinate space.</summary>
    /// <param name="skeletonIndex">The source palette, or null for rigid geometry.</param>
    /// <returns>A two-triangle primitive with intentionally nonsequential indices.</returns>
    private static ModelPrimitive Primitive(int? skeletonIndex = null) => new()
    {
        Name = "corners", MaterialIndex = 0,
        Vertices =
        [
            new(new Vector3(1, 2, 3), Vector3.UnitZ, Vector4.One, new Vector2(0, 0)),
            new(new Vector3(4, 2, 3), Vector3.UnitZ, new Vector4(1, 0, 0, 1), new Vector2(1, 0)),
            new(new Vector3(1, 6, 3), Vector3.UnitZ, new Vector4(0, 1, 0, 1), new Vector2(0, 1)),
            new(new Vector3(1, 2, 3), Vector3.UnitX, new Vector4(0, 0, 1, 1), new Vector2(1, 1)),
            new(new Vector3(1, 6, 3), Vector3.UnitX, Vector4.One, new Vector2(0.25f, 0.75f)),
            new(new Vector3(1, 2, 8), Vector3.UnitX, new Vector4(0.5f, 0.25f, 0.75f, 1), new Vector2(0.5f, 1))
        ],
        Indices = [2, 0, 1, 5, 3, 4],
        Skin = skeletonIndex is { } index ? new ModelSkinBinding
        {
            SkeletonIndex = index,
            Influences =
            [
                new(1, 0, 1, 0, 0.75f, 0.25f, 0, 0),
                ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(1),
                ModelBoneInfluences.Single(1), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(1)
            ]
        } : null
    };

    /// <summary>Provides only the source identity declaration; adapting emitted data must not revisit raw geometry or textures.</summary>
    /// <param name="version">The original PSX format version.</param>
    /// <param name="kind">The independently declared source family.</param>
    /// <returns>A complete rigid emitted document without external fixture dependencies.</returns>
    private static ModelDocument Fixture(ushort version = 6, ModelSourceKind kind = ModelSourceKind.Psx)
    {
        var source = new ModelDocument
        {
            Name = "direct-v6", SourceKind = kind, PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(new PsxMeshFile
            {
                Version = version, Objects = [], Meshes = [], MeshNameHashes = [], TextureHashes = []
            }, _ => throw new InvalidOperationException("Emitted adaptation must not resolve textures again."), null)
        };
        source.Materials.Add(new RenderMaterial { Name = "surface", BaseColor = new Vector4(0.25f, 0.5f, 0.75f, 1) });
        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(Primitive());
        source.Meshes.Add(mesh);
        source.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 0 });
        var scene = new ModelScene { Name = "scene" };
        scene.RootNodeIndices.Add(0);
        source.Scenes.Add(scene);
        return source;
    }

    /// <summary>Authors duplicate-named palettes whose inverse binds cancel local rest transforms before separate placement.</summary>
    /// <param name="rootTransform">The explicit placement shared by all joints of this skeleton.</param>
    /// <returns>A root and translated child with independently specified inverse-bind matrices.</returns>
    private static ModelSkeleton Skeleton(Matrix4x4 rootTransform)
    {
        var skeleton = new ModelSkeleton { Name = "duplicate", RootTransform = rootTransform };
        skeleton.Bones.Add(new ModelBone
        {
            Name = "joint", LocalTransform = Matrix4x4.CreateTranslation(2, 0, 0),
            InverseBindMatrix = Matrix4x4.CreateTranslation(-2, 0, 0), NativeChecksum = 0x1234
        });
        skeleton.Bones.Add(new ModelBone
        {
            Name = "joint", ParentIndex = 0, LocalTransform = Matrix4x4.CreateTranslation(0, 3, 0),
            InverseBindMatrix = Matrix4x4.CreateTranslation(-2, -3, 0), NativeChecksum = 0x5678
        });
        return skeleton;
    }

    /// <summary>Places one or two independent mesh/palette instances in separate original scenes.</summary>
    /// <param name="twoSkeletons">Adds a second duplicate-named palette rotated ninety degrees about Z.</param>
    /// <returns>The original source with standard skin binds and identity mesh placement.</returns>
    private static ModelDocument SkinnedFixture(bool twoSkeletons)
    {
        var source = Fixture();
        source.Meshes[0].Primitives[0] = Primitive(0);
        source.Skeletons.Add(Skeleton(Matrix4x4.CreateTranslation(10, -2, 5)));
        if (twoSkeletons)
        {
            source.Skeletons.Add(Skeleton(Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(-4, 7, 3)));
            var mesh = new ModelMesh { Name = "mesh" };
            mesh.Primitives.Add(Primitive(1));
            source.Meshes.Add(mesh);
            source.Nodes.Add(new ModelNode { Name = "mesh", MeshIndex = 1 });
            var scene = new ModelScene { Name = "scene" };
            scene.RootNodeIndices.Add(1);
            source.Scenes.Add(scene);
        }
        return source;
    }

    /// <summary>Authors a two-second translation and half-turn rotation without deriving keys from adapter output.</summary>
    /// <param name="source">The first palette receives the component tracks.</param>
    /// <param name="interpolation">The original key layout and interpolation policy.</param>
    private static void AddAnimation(ModelDocument source, ModelAnimationInterpolation interpolation)
    {
        var animation = new ModelAnimation { Name = "two seconds" };
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 0, BoneIndex = 0, Property = ModelAnimationProperty.Translation,
            Interpolation = interpolation, Times = [0, 2],
            Values = [2, 0, 0, 6, 0, 0]
        });
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = 0, BoneIndex = 1, Property = ModelAnimationProperty.Rotation,
            Interpolation = interpolation, Times = [0, 2],
            Values = [0, 0, 0, 1, 0, 0, 1, 0]
        });
        source.Animations.Add(animation);
    }

    /// <summary>Compares independently authored pose coordinates while allowing ordinary floating-point quaternion arithmetic.</summary>
    /// <param name="expected">The analytically derived coordinate.</param>
    /// <param name="actual">The sampled Shared position or palette translation.</param>
    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0, 0.00001f);
}
