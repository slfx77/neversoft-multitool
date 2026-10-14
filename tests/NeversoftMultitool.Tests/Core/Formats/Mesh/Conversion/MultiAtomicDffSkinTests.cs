using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks all original atomic occurrences against one preserved palette and native rest sampling.</summary>
public sealed class MultiAtomicDffSkinTests
{
    /// <summary>Separate geometry and repeated placements preserve primitive/material occurrences and all skin slots.</summary>
    /// <param name="sameGeometry">Whether the second atomic addresses the original geometry occurrence.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedPalettePreservesEveryAtomic(bool sameGeometry)
    {
        var token = TestContext.Current.CancellationToken;
        var clump = CreateClump(sameGeometry);
        var source = SkinnedDffFixture.Prepare(clump, preserveNormals: true);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, "two.skn#1", out var scene, out var reason, token), reason);
        Assert.NotNull(scene);
        Assert.Single(scene.Skins);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(2, primitives.Count);
        Assert.Equal(0, primitives[0].MaterialIndex);
        Assert.Equal(sameGeometry ? 0 : 1, primitives[1].MaterialIndex);
        var evaluator = SceneSampleEvaluator.CreateRetainingSourceMaterials(scene, cancellationToken: token);
        var sample = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(sample, token);
        for (var atomic = 0; atomic < 2; atomic++)
        {
            var expectedGeometry = clump.Geometries[clump.Atomics[atomic].GeometryIndex];
            var expectedSkin = clump.Atomics[atomic].SkinData!;
            var influences = primitives[atomic].SkinInfluences!;
            Assert.Equal(expectedSkin.BoneIndices.Select(static value => (int)value), influences.JointIndices);
            Assert.Equal(expectedSkin.BoneWeights, influences.Weights);
            var actual = sample.Pose.GetWorldPositions(atomic).ToArray();
            for (var corner = 0; corner < 3; corner++)
            {
                // The inverse-bind/rest palette cancels: only the separate Z-up to Y-up root remains.
                var original = expectedGeometry.Vertices[corner];
                var expected = new Vector3(original.X, original.Z, -original.Y);
                Assert.True(Vector3.Distance(expected, actual[corner]) < .00001f);
            }
        }
    }

    /// <summary>A second source cannot borrow the first palette when its identity, binds, slots or geometry disagree.</summary>
    /// <param name="change">The independently changed original or normalized domain.</param>
    [Theory]
    [InlineData("inverse-bind")]
    [InlineData("bone-id")]
    [InlineData("hierarchy")]
    [InlineData("unskinned")]
    [InlineData("short-weights")]
    [InlineData("prepared-material")]
    [InlineData("prepared-corner")]
    [InlineData("extra-primitive")]
    public void ChangedSecondAtomicIsNotSilentlyRepaired(string change)
    {
        var clump = CreateClump(false, change);
        var source = SkinnedDffFixture.Prepare(clump);
        if (change == "prepared-material")
        {
            var old = source.Meshes[0].Primitives[1];
            source.Meshes[0].Primitives[1] = new ModelPrimitive
            {
                Name = old.Name, MaterialIndex = 0, Vertices = old.Vertices, Indices = old.Indices, Skin = old.Skin
            };
        }
        if (change == "prepared-corner")
        {
            source.Meshes[0].Primitives[1].Skin!.Influences[0] = ModelBoneInfluences.Single(1);
        }
        if (change == "extra-primitive")
        {
            source.Meshes[0].Primitives.Add(source.Meshes[0].Primitives[0]);
        }
        if (change == "short-weights")
        {
            // Keep normalization successful, then expose a short original array at the admission boundary.
            var old = clump.Atomics[1];
            var skin = old.SkinData!;
            clump.Atomics[1] = new RwAtomic
            {
                FrameIndex = old.FrameIndex, GeometryIndex = old.GeometryIndex, Flags = old.Flags,
                SkinData = new RwSkinData
                {
                    NumBones = skin.NumBones, NumVertices = skin.NumVertices, Bones = skin.Bones,
                    BoneIndices = skin.BoneIndices, BoneWeights = skin.BoneWeights[..4]
                }
            };
        }
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, "two.skn#1", out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Skin-aware normal votes must agree across repeated same-material primitives, not only inside each primitive.</summary>
    [Fact]
    public void RepeatedGeometryWithDifferentInfluencesRetainsCompatibility()
    {
        var clump = CreateClump(true);
        clump.Atomics[1].SkinData!.BoneWeights[0] = .25f;
        clump.Atomics[1].SkinData!.BoneWeights[1] = .75f;
        var source = SkinnedDffFixture.Prepare(clump);
        Assert.False(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, "two.skn#1", out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("normal voting", reason!, StringComparison.Ordinal);
    }

    /// <summary>Composes two independently decoded skin declarations and two source geometry occurrences.</summary>
    /// <param name="sameGeometry">Reuses source geometry zero when true.</param>
    /// <param name="change">An optional change to the second original palette.</param>
    /// <returns>The original clump observed by the actual geometry writer and native admission.</returns>
    private static RwDffClump CreateClump(bool sameGeometry, string? change = null)
    {
        var first = RwDffFile.Parse(SkinnedDffFixture.Build());
        var second = RwDffFile.Parse(SkinnedDffFixture.Build());
        var skin = second.Atomics[0].SkinData!;
        var bone = skin.Bones[1];
        skin.Bones[1] = change switch
        {
            "inverse-bind" => new RwSkinBone(bone.Id, bone.Index, bone.Flags, bone.InverseBindMatrix * Matrix4x4.CreateTranslation(1, 0, 0)),
            "bone-id" => new RwSkinBone(bone.Id + 1, bone.Index, bone.Flags, bone.InverseBindMatrix),
            _ => bone
        };
        if (change == "hierarchy")
        {
            var root = skin.Bones[0];
            skin.Bones[0] = new RwSkinBone(root.Id, root.Index, 1, root.InverseBindMatrix);
        }
        for (var index = 0; index < second.Geometries[0].Vertices.Length; index++)
        {
            second.Geometries[0].Vertices[index] += new Vector3(4, 2, 3);
        }
        return new RwDffClump
        {
            NativePreviewUnsupportedReason = first.NativePreviewUnsupportedReason,
            Frames = first.Frames,
            Geometries = sameGeometry ? first.Geometries : [first.Geometries[0], second.Geometries[0]],
            Atomics = [first.Atomics[0], new RwAtomic
            {
                FrameIndex = 0, GeometryIndex = sameGeometry ? 0 : 1, Flags = first.Atomics[0].Flags,
                SkinData = change == "unskinned" ? null : skin
            }]
        };
    }
}
