using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsSingularTopologyTests(TestPaths paths)
{
    [Fact]
    public void TriangleCollapsedAtBindButVisibleLaterSurvivesActualGlbExport()
    {
        var data = Geometry();
        Assert.True(NdsGeometryFile.TryParseValidated(data, out var file));
        Assert.True(NdsAnimationFile.TryParse(Clip(), out var clip));
        var bind = NdsGxInterpreter.RunInterpreter(data, file);
        var staticDocument = new ModelDocument { Name = "static" };
        NdsGeometryWriter.PopulateNdsGeometry(staticDocument, file, bind.Groups);
        Assert.Equal(0, staticDocument.TriangleCount);

        var document = new ModelDocument { Name = "appearing" };
        Assert.Equal(1, NdsAnimatedModelWriter.TryPopulate(document, data, file, [("expand", clip)], null));
        Assert.Equal(1, document.TriangleCount);
        var bone = Assert.Single(Assert.Single(document.Skeletons).Bones);
        Assert.Equal(Matrix4x4.Identity, bone.InverseBindMatrix);
        Assert.False(Matrix4x4.Invert(bone.LocalTransform, out _));
        var (bytes, count) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(1, count);
        Assert.NotNull(bytes);
        Assert.NotNull(paths.TestOutputDir);
        var output = Path.Combine(paths.TestOutputDir, "nds-appearing-topology-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "appearing.glb"), bytes);
        using var stream = new MemoryStream(bytes, false);
        var model = ModelRoot.ReadGLB(stream);
        Assert.Equal(1, Assert.Single(Assert.Single(model.LogicalMeshes).Primitives).GetTriangleIndices().Count());
        var (joint, _) = Assert.Single(model.LogicalSkins).GetJoint(0);
        Assert.Equal(0f, joint.LocalTransform.Scale.X);
        var frameOne = joint.GetCurveSamplers(Assert.Single(model.LogicalAnimations))
            .GetLocalTransform(1f / 30f).Matrix;
        Assert.True(ModelTransformDecomposition.TryDecomposeFiniteAffine(frameOne, out var scale, out _, out _));
        Assert.Equal(Vector3.One, scale);
    }

    [Fact]
    public void IncompatibleClipLeavesAnExistingDocumentUntouched()
    {
        var data = Geometry();
        // Remove the scale channel flag: this clip is not applicable to the joint.
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(90), 0);
        Assert.True(NdsGeometryFile.TryParseValidated(data, out var file));
        Assert.True(NdsAnimationFile.TryParse(Clip(), out var clip));
        var document = new ModelDocument { Name = "existing" };
        var skeleton = new ModelSkeleton { Name = "existing" };
        document.Skeletons.Add(skeleton);
        Assert.Equal(0, NdsAnimatedModelWriter.TryPopulate(document, data, file, [("wrong", clip)], null));
        Assert.Same(skeleton, Assert.Single(document.Skeletons));
        Assert.Empty(document.Meshes);
        Assert.Empty(document.Animations);
        Assert.Empty(document.Materials);
        Assert.Empty(document.Nodes);
    }

    [Fact]
    public void FloatRoundedSingularCompositionCannotPublishAnUnstableInverse()
    {
        var first = Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromYawPitchRoll(0.17f, 0.23f, 0.31f));
        var second = Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromYawPitchRoll(0.11f, 0.19f, 0.29f));
        var bind = first * Matrix4x4.CreateScale(1f, 0f, 1f) * second;
        Assert.True(Matrix4x4.Invert(bind, out var unstable));
        Assert.True(MathF.Abs((bind * unstable).M12) > 0.1f);
        Assert.False(NdsAnimatedModelWriter.TryInvertBind(bind, out _));
        Assert.True(NdsAnimatedModelWriter.TryInvertBind(Matrix4x4.CreateTranslation(1, 2, 3), out var valid));
        Assert.Equal(Matrix4x4.CreateTranslation(-1, -2, -3), valid);
    }

    private static byte[] Geometry()
    {
        var data = new byte[148];
        Put(data, 0, 4);
        Put(data, 56, 1); // one scale-only joint
        Put(data, 60, 84);
        Put(data, 72, data.Length);
        Put(data, 76, 20); // display list at 96
        Put(data, 80, 52);
        Put(data, 84, 88);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(88), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(90), 4);
        Put(data, 92, 104 - 88); // scale operands, record-relative
        Put(data, 96, NdsGxCommand.MatrixMode | (NdsGxCommand.MatrixScale << 8)
                                              | (NdsGxCommand.BeginVertices << 16) | (NdsGxCommand.Vertex16 << 24));
        Put(data, 100, 1);
        Put(data, 104, 0);
        Put(data, 108, 4096);
        Put(data, 112, 4096);
        Put(data, 128, NdsGxCommand.Vertex16 | (NdsGxCommand.Vertex16 << 8)
                                             | (NdsGxCommand.EndVertices << 16));
        Put(data, 132, 4096);
        Put(data, 140, 4096 << 16);
        return data;
    }

    private static byte[] Clip()
    {
        var data = new byte[72];
        Put(data, 0, 2);
        Put(data, 12, 1); // scale channel only
        Put(data, 16, 24);
        Put(data, 20, 24);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 2);
        data[30] = 16;
        Put(data, 32, 16);
        Put(data, 36, 16);
        Put(data, 48, 4096);
        Put(data, 52, 4096);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56), 1);
        Put(data, 60, 4096);
        Put(data, 64, 4096);
        Put(data, 68, 4096);
        return data;
    }

    private static void Put(byte[] bytes, int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}