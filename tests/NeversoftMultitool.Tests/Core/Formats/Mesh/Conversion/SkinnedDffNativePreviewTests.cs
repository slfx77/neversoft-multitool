using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Media.Models;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks source-complete rest skins against original bind data and independently written GLB poses.</summary>
public sealed class SkinnedDffNativePreviewTests(TestPaths paths)
{
    private static readonly int[] ExpectedJoints = [2, 3];
    private const string Identity = "archive.pre::characters/skater.skn#2";
    private const string BuildName = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    /// <summary>Mutating one prepared texture cannot corrupt another document or the fixture's later PNG preparations.</summary>
    [Fact]
    public void PreparedTexturesDoNotShareMutableBytes()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var first = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        var second = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        var firstPng = Assert.IsType<byte[]>(Assert.Single(first.Textures).PngBytes);
        var secondPng = Assert.IsType<byte[]>(Assert.Single(second.Textures).PngBytes);
        var original = secondPng.ToArray();
        Assert.NotSame(firstPng, secondPng);

        firstPng[0] = 0;

        Assert.NotEqual(original[0], firstPng[0]);
        Assert.Equal(original, secondPng);
        var later = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        var laterPng = Assert.IsType<byte[]>(Assert.Single(later.Textures).PngBytes);
        Assert.NotSame(firstPng, laterPng);
        Assert.NotSame(secondPng, laterPng);
        Assert.Equal(original, laterPng);
    }

    /// <summary>Exercises the actual portable native sampling path, exact weights, bind/root hierarchy, normals and bounds.</summary>
    /// <param name="preserveNormals">Selects either existing source-normal policy.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestSkinMatchesOriginalAndGenericGlb(bool preserveNormals)
    {
        var token = TestContext.Current.CancellationToken;
        var source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build(), preserveNormals);
        source.Materials[0].Unlit = false;
        var raw = Assert.IsType<RenderWareDffNativeSource>(source.NativeSource).Clump;
        Assert.Null(raw.NativePreviewUnsupportedReason);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, Identity, out _, out _, token));
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, Identity, out var scene, out var reason, token), reason);
        Assert.NotNull(scene);
        Assert.Equal(Identity, scene.SourceIdentity);
        Assert.Empty(scene.Animations);
        var skin = Assert.Single(scene.Skins);
        Assert.Equal(source.Skeletons[0].Bones.Select(static bone => bone.InverseBindMatrix), skin.InverseBindMatrices);
        Assert.Equal(source.Skeletons[0].RootTransform, scene.Nodes[skin.SkeletonRootNodeIndex!.Value].LocalTransform);
        Assert.Equal(ExpectedJoints, skin.JointNodeIndices);
        var influences = Assert.Single(Assert.Single(scene.Meshes).Primitives).SkinInfluences!;
        Assert.Equal(raw.Atomics[0].SkinData!.BoneIndices.Select(static value => (int)value), influences.JointIndices);
        Assert.Equal(raw.Atomics[0].SkinData!.BoneWeights, influences.Weights);

        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(sample, token);
        var actual = sample.Pose.GetWorldPositions(0).ToArray();
        var normals = sample.Normals.GetWorldNormals(0).ToArray();
        var bounds = Shared.ScenePresentationWorkspace.CreateForPose(sample.Pose, token).MeasurePreviewBounds(sample.Pose, token);
        Assert.NotNull(bounds);
        var glb = GenericGlb(source);
        AssertGlbParity(glb, sample, actual, token);
        for (var index = 0; index < actual.Length; index++)
        {
            var original = source.Meshes[0].Primitives[0].Vertices[index];
            var expected = Vector3.Transform(original.Position, source.Skeletons[0].RootTransform);
            AssertNear(expected, actual[index]);
            AssertNear(Vector3.TransformNormal(original.Normal, source.Skeletons[0].RootTransform), normals[index]);
        }
        AssertNear(new Vector3(0, 0, -1), bounds.Minimum);
        AssertNear(new Vector3(1, 0, 0), bounds.Maximum);

        // Caller-owned mutable originals cannot alter an already admitted native scene.
        raw.Atomics[0].SkinData!.BoneWeights[0] = 0;
        source.Skeletons[0].Bones.Clear();
        evaluator.EvaluateRest(sample, token);
        Assert.Equal(actual, sample.Pose.GetWorldPositions(0).ToArray());
    }

    /// <summary>Unknown plugins before or after a parsed skin and duplicate/incomplete declarations never disappear.</summary>
    /// <param name="variant">The independently authored source plugin domain.</param>
    [Theory]
    [InlineData("unknown-before")]
    [InlineData("unknown-after")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    [InlineData("extended")]
    public void OriginalPluginRefusalsSurviveRecognizedSkin(string variant)
    {
        var source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build(variant));
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<RenderWareDffNativeSource>(source.NativeSource).Clump.NativePreviewUnsupportedReason));
        AssertRejected(source);
    }

    /// <summary>Rejects source data needing singular-bind repair, palette remapping or altered influence interpretation.</summary>
    /// <param name="variant">The original or prepared domain that cannot be represented unchanged.</param>
    [Theory]
    [InlineData("singular")]
    [InlineData("joint")]
    [InlineData("negative")]
    [InlineData("sum")]
    [InlineData("nonfinite")]
    [InlineData("palette")]
    [InlineData("changed-corner")]
    public void UnsupportedSkinDomainsKeepCompatibility(string variant)
    {
        var source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build(variant));
        var skin = Assert.IsType<RenderWareDffNativeSource>(source.NativeSource).Clump.Atomics[0].SkinData!;
        switch (variant)
        {
            case "joint": skin.BoneIndices[0] = 250; break;
            case "negative": skin.BoneWeights[0] = -.75f; break;
            case "sum": skin.BoneWeights[0] = .25f; break;
            case "nonfinite": skin.BoneWeights[0] = float.NaN; break;
            case "palette": skin.Bones[1] = new RwSkinBone(200, 0, 1, skin.Bones[1].InverseBindMatrix); break;
            case "changed-corner": source.Meshes[0].Primitives[0].Skin!.Influences[0] = ModelBoneInfluences.Single(0); break;
        }
        AssertRejected(source);
    }

    /// <summary>A source with short joint rows cannot qualify through the writer's Single(0) compatibility repair.</summary>
    [Fact]
    public void ShortOriginalRowsRemainCompatibilityAfterWriterRepair()
    {
        var original = RwDffFile.Parse(SkinnedDffFixture.Build());
        var skin = original.Atomics[0].SkinData!;
        var shortSkin = new RwSkinData
        {
            NumBones = skin.NumBones, NumVertices = skin.NumVertices, Bones = skin.Bones,
            BoneIndices = skin.BoneIndices[..4], BoneWeights = skin.BoneWeights
        };
        var clump = new RwDffClump
        {
            NativePreviewUnsupportedReason = original.NativePreviewUnsupportedReason,
            Frames = original.Frames, Geometries = original.Geometries,
            Atomics = [new RwAtomic { FrameIndex = 0, GeometryIndex = 0, Flags = original.Atomics[0].Flags, SkinData = shortSkin }]
        };
        var prepared = SkinnedDffFixture.Prepare(clump);
        Assert.Equal(ModelBoneInfluences.Single(0), prepared.Meshes[0].Primitives[0].Skin!.Influences[1]);
        AssertRejected(prepared);
    }

    /// <summary>Cancellation is reported with its original token and never publishes a native scene.</summary>
    [Fact]
    public void CanceledPreparationPreservesSource()
    {
        var source = SkinnedDffFixture.Prepare(SkinnedDffFixture.Build());
        var before = source.Meshes[0].Primitives[0].Skin!.Influences.ToArray();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() =>
            DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, Identity, out _, out _, canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(before, source.Meshes[0].Primitives[0].Skin!.Influences);
    }

    /// <summary>Two bounded hash-pinned real SKNs retain their original unsupported topology and atomic plugins.</summary>
    /// <param name="bird">Chooses the single-atomic bird or two-atomic skater fixture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealSourceWithUnrepresentedPluginsRemainsCompatibility(bool bird)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The one retained THPS3 fixture is unavailable.");
        var relative = bird ? "SKATE3/pre/SI/Models/bird_b/bird_b.skn" : "SKATE3/pre/cas_male/models/skater_m/skater_m.skn";
        var path = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(BuildName), relative);
        Assert.SkipWhen(!File.Exists(path), "The one retained THPS3 fixture is unavailable.");
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var hash = bird ? "525BF6F0C6F216B4D483509FB2B9E3DC4836CAE30E1492C5A231471DBE6DA0BE"
            : "DB56BFBC17E0772E7B3C1DD03D9C0CE5863A2723C714525B325F6533779F99B6";
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(bytes)));
        var clump = RwDffFile.Parse(bytes);
        Assert.Equal(bird ? 1 : 2, clump.Atomics.Length);
        Assert.Contains("plugin", clump.NativePreviewUnsupportedReason!, StringComparison.OrdinalIgnoreCase);
        var source = ModelDocument.CreateNative("real retained skater", ModelSourceKind.RenderWareDff,
            new RenderWareDffNativeSource(clump, null));
        RwGeometryWriter.PopulateRwDff(source, clump, null);
        AssertRejected(source);
    }

    /// <summary>Forces the unchanged compatibility graph so native skin parity remains independent of Shared DFF export.</summary>
    /// <param name="source">The original prepared DFF, borrowed without changing its source kind or collections.</param>
    /// <returns>A parsed GLB built by the compatibility branch from identical geometry, materials, rigs and clips.</returns>
    private static ModelRoot GenericGlb(ModelDocument source)
    {
        var generic = new ModelDocument
        {
            Name = source.Name, SourceKind = ModelSourceKind.Generic, PreserveVertexNormals = source.PreserveVertexNormals
        };
        generic.Scenes.AddRange(source.Scenes);
        generic.Nodes.AddRange(source.Nodes);
        generic.Meshes.AddRange(source.Meshes);
        generic.Skeletons.AddRange(source.Skeletons);
        generic.Animations.AddRange(source.Animations);
        generic.Materials.AddRange(source.Materials);
        generic.Textures.AddRange(source.Textures);
        return ModelRoot.ParseGLB(Assert.IsType<byte[]>(new GltfModelExporter().BuildGlbBytes(generic).GlbBytes));
    }

    /// <summary>Compares the existing writer's independent joint matrices and indexed posed corners with native sampling.</summary>
    private static void AssertGlbParity(ModelRoot glb, SceneSampleWorkspace sample, Vector3[] actual, CancellationToken token)
    {
        var skin = Assert.Single(glb.LogicalSkins);
        var palette = sample.Pose.GetSkinMatrices(0).ToArray();
        var expectedPalette = new Matrix4x4[skin.JointsCount];
        for (var index = 0; index < expectedPalette.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var (joint, inverse) = skin.GetJoint(index);
            expectedPalette[index] = inverse * joint.WorldMatrix;
            AssertNear(Vector3.Transform(Vector3.One, expectedPalette[index]), Vector3.Transform(Vector3.One, palette[index]));
        }
        var primitive = Assert.Single(Assert.Single(glb.LogicalMeshes).Primitives);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
        var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
        var corner = 0;
        foreach (var index in primitive.GetIndices())
        {
            var v = (int)index;
            var expected = Vector3.Transform(positions[v], expectedPalette[(int)joints[v].X]) * weights[v].X +
                Vector3.Transform(positions[v], expectedPalette[(int)joints[v].Y]) * weights[v].Y +
                Vector3.Transform(positions[v], expectedPalette[(int)joints[v].Z]) * weights[v].Z +
                Vector3.Transform(positions[v], expectedPalette[(int)joints[v].W]) * weights[v].W;
            AssertNear(expected, actual[corner++]);
        }
        Assert.Equal(actual.Length, corner);
    }

    /// <summary>Requires a reasoned complete refusal without a partially published scene.</summary>
    private static void AssertRejected(ModelDocument source)
    {
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, Identity,
            out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Allows ordinary Float32 writer/evaluator arithmetic while detecting incorrect root, palette or corner mappings.</summary>
    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.InRange(Vector3.Distance(expected, actual), 0, 0.00001f);
}
