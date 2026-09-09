using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GltfSingularBindTests
{
    private static readonly Quaternion Rotation = Quaternion.CreateFromYawPitchRoll(0.23f, -0.31f, 0.17f);
    private static readonly Vector3 Translation = new(7f, -11f, 13f);

    private static readonly Matrix4x4 AuthoredInverseBind =
        Matrix4x4.CreateScale(0.5f, 2f, 1f) * Matrix4x4.CreateTranslation(-4f, 5f, 6f);

    [Theory]
    [InlineData(0f, 2f, 3f)]
    [InlineData(2f, 0f, 3f)]
    [InlineData(2f, 3f, 0f)]
    [InlineData(0f, 0f, 3f)]
    [InlineData(0f, 3f, 0f)]
    [InlineData(3f, 0f, 0f)]
    [InlineData(0f, 0f, 0f)]
    [InlineData(0f, -2f, 3f)]
    public void BuildGlbBytes_ZeroScaleBindPreservesMatrixAndAuthoredInverseBind(float x, float y, float z)
    {
        var transform = Compose(new Vector3(x, y, z));
        Assert.False(Matrix4x4.Invert(transform, out _));
        var document = CreateDocument(transform, AuthoredInverseBind);

        var model = Export(document);

        var skin = Assert.Single(model.LogicalSkins);
        var (joint, inverseBind) = skin.GetJoint(0);
        AssertMatrixClose(transform, joint.LocalMatrix);
        Assert.Equal(AuthoredInverseBind, inverseBind);
        var scale = joint.LocalTransform.Scale;
        Assert.Equal(x.Equals(0f), scale.X.Equals(0f));
        Assert.Equal(y.Equals(0f), scale.Y.Equals(0f));
        Assert.Equal(z.Equals(0f), scale.Z.Equals(0f));
        Assert.Equal(transform, document.Skeletons[0].Bones[0].LocalTransform);
        Assert.Equal(AuthoredInverseBind, document.Skeletons[0].Bones[0].InverseBindMatrix);
    }

    [Fact]
    public void BuildGlbBytes_ZeroScaleSkeletonRootPreservesRootAndBoneMatrices()
    {
        var rootTransform = Compose(new Vector3(2f, 3f, 0f));
        var boneTransform = Matrix4x4.CreateTranslation(1f, 2f, 3f);
        var model = Export(CreateDocument(boneTransform, AuthoredInverseBind, rootTransform));

        var root = Assert.Single(model.LogicalNodes, node => node.Name == "bind_root");
        AssertMatrixClose(rootTransform, root.LocalMatrix);
        var (joint, inverseBind) = Assert.Single(model.LogicalSkins).GetJoint(0);
        AssertMatrixClose(boneTransform, joint.LocalMatrix);
        Assert.Equal(AuthoredInverseBind, inverseBind);
        Assert.Equal(0f, root.LocalTransform.Scale.Z);
    }

    [Fact]
    public void BuildGlbBytes_InvertibleBindKeepsOrdinaryMatrixAndInverseBind()
    {
        var transform = Compose(new Vector3(2f, 3f, 4f));
        Assert.True(Matrix4x4.Invert(transform, out var inverseBind));
        var document = CreateDocument(transform, inverseBind);

        var model = Export(document);

        var (joint, exportedInverseBind) = Assert.Single(model.LogicalSkins).GetJoint(0);
        AssertMatrixClose(transform, joint.LocalMatrix);
        // SharpGLTF canonicalizes the affine homogeneous coefficient to 1;
        // System.Numerics.Invert can return 0.99999994 through float rounding.
        // Every other coefficient must remain exact, and source data is unchanged.
        var canonicalInverseBind = inverseBind;
        canonicalInverseBind.M44 = 1f;
        Assert.Equal(canonicalInverseBind, exportedInverseBind);
        Assert.Equal(inverseBind, document.Skeletons[0].Bones[0].InverseBindMatrix);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildGlbBytes_SingularShearRejectsWithoutChangingSource(bool shearOnRoot)
    {
        var shear = Matrix4x4.CreateScale(0f, 2f, 3f);
        shear.M23 = 0.001f;
        shear.Translation = new Vector3(1e9f, -1e9f, 1e9f);
        Assert.False(Matrix4x4.Invert(shear, out _));
        var document = shearOnRoot
            ? CreateDocument(Matrix4x4.Identity, AuthoredInverseBind, shear)
            : CreateDocument(shear, AuthoredInverseBind);

        var error = Assert.Throws<InvalidDataException>(() => new GltfModelExporter().BuildGlbBytes(document));

        Assert.Contains("singular bind transform", error.Message, StringComparison.Ordinal);
        Assert.Contains("finite affine TRS without loss", error.Message, StringComparison.Ordinal);
        Assert.Equal(shear,
            shearOnRoot ? document.Skeletons[0].RootTransform : document.Skeletons[0].Bones[0].LocalTransform);
        Assert.Equal(AuthoredInverseBind, document.Skeletons[0].Bones[0].InverseBindMatrix);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1e-5f)]
    public void Decomposition_ShearErrorIsRelativeToLinearBlockNotTranslation(float size)
    {
        var shear = Matrix4x4.CreateScale(0f, 2f * size, 3f * size);
        shear.M23 = 0.001f * size;
        shear.Translation = new Vector3(1e9f, -1e9f, 1e9f);

        Assert.False(ModelTransformDecomposition.TryDecomposeFiniteAffine(shear, out _, out _, out _));
    }

    [Fact]
    public void Decomposition_SingularDependentAxesCannotBecomeZeroScaleTrs()
    {
        var matrix = Matrix4x4.Identity;
        matrix.M21 = 1f;
        matrix.M22 = 0f;

        Assert.False(Matrix4x4.Invert(matrix, out _));
        Assert.False(ModelTransformDecomposition.TryDecomposeFiniteAffine(matrix, out _, out _, out _));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Decomposition_NonfiniteCoefficientsReject(float invalid)
    {
        var matrix = Matrix4x4.CreateScale(0f, 2f, 3f);
        matrix.M41 = invalid;

        Assert.False(ModelTransformDecomposition.TryDecomposeFiniteAffine(matrix, out _, out _, out _));
    }

    [Fact]
    public void BuildGlbBytes_SingularNonAffineBindRejects()
    {
        var matrix = Matrix4x4.CreateScale(0f, 2f, 3f);
        matrix.M14 = 0.25f;
        Assert.False(Matrix4x4.Invert(matrix, out _));

        Assert.Throws<InvalidDataException>(() =>
            new GltfModelExporter().BuildGlbBytes(CreateDocument(matrix, AuthoredInverseBind)));
    }

    private static Matrix4x4 Compose(Vector3 scale)
    {
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Rotation) *
               Matrix4x4.CreateTranslation(Translation);
    }

    private static ModelRoot Export(ModelDocument document)
    {
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(1, triangles);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes, false);
        return ModelRoot.ReadGLB(stream);
    }

    private static ModelDocument CreateDocument(Matrix4x4 bind, Matrix4x4 inverseBind, Matrix4x4? root = null)
    {
        var document = new ModelDocument { Name = "singular_bind" };
        var skeleton = new ModelSkeleton { Name = "bind", RootTransform = root ?? Matrix4x4.Identity };
        skeleton.Bones.Add(new ModelBone { Name = "joint", LocalTransform = bind, InverseBindMatrix = inverseBind });
        document.Skeletons.Add(skeleton);
        document.Materials.Add(new RenderMaterial { Name = "material" });
        var mesh = new ModelMesh { Name = "triangle" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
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
                    ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0), ModelBoneInfluences.Single(0)
                ]
            }
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, "triangle", mesh);
        return document;
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        ReadOnlySpan<float> left =
        [
            expected.M11, expected.M12, expected.M13, expected.M14,
            expected.M21, expected.M22, expected.M23, expected.M24,
            expected.M31, expected.M32, expected.M33, expected.M34,
            expected.M41, expected.M42, expected.M43, expected.M44
        ];
        ReadOnlySpan<float> right =
        [
            actual.M11, actual.M12, actual.M13, actual.M14,
            actual.M21, actual.M22, actual.M23, actual.M24,
            actual.M31, actual.M32, actual.M33, actual.M34,
            actual.M41, actual.M42, actual.M43, actual.M44
        ];
        for (var i = 0; i < left.Length; i++)
        {
            Assert.InRange(MathF.Abs(left[i] - right[i]), 0f, 2e-6f);
        }
    }
}