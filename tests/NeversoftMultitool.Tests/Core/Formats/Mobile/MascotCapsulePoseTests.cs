using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class MascotCapsulePoseTests
{
    [Fact]
    public void FractionalTranslationComposesBeforeStoredBoneAndParentAndPatternsUseSourceFrames()
    {
        var source = MascotModelFixture.Build(conditionalQuad: true);
        var actionSource = MascotPoseFixture.Build();
        var model = MascotCapsuleModel.Parse(source, TestContext.Current.CancellationToken);
        var actions = MascotCapsuleActionTable.Parse(actionSource, TestContext.Current.CancellationToken);
        var posed = model.BuildPosedBoneTransforms(actions.Evaluate(0, 5));
        Assert.Equal(new Vector3(10, 22, 0), Vector3.Transform(Vector3.Zero, posed[1]));
        var before = MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, 4.999, "before", token: TestContext.Current.CancellationToken);
        Assert.Single(before.Meshes);
        var after = MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, 5, "after", token: TestContext.Current.CancellationToken);
        Assert.Equal(2, after.Meshes.Count);
        Assert.Equal(3, after.TriangleCount);
        var quad = after.Meshes.Single(mesh => mesh.Name.StartsWith("pattern_01", StringComparison.Ordinal)).Primitives.Single();
        Assert.Equal(new Vector3(8, 24, 0), quad.Vertices[3].Position);
        var fractional = MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, 5.5, "fractional", token: TestContext.Current.CancellationToken);
        var last = fractional.Meshes.Single(mesh => mesh.Name.StartsWith("pattern_01", StringComparison.Ordinal)).Primitives.Single().Vertices[3];
        Assert.InRange(Vector3.Distance(new Vector3(8, 24.2f, 0), last.Position), 0, 1e-5f);
        Assert.True(after.PreserveVertexNormals);
        Assert.Equal(source, MascotModelFixture.Build(conditionalQuad: true));
        Assert.Equal(actionSource, MascotPoseFixture.Build());
    }

    [Fact]
    public void BoneMismatchFrameDomainAndCancellationRejectBeforeExport()
    {
        var model = MascotCapsuleModel.Parse(MascotModelFixture.Build(), TestContext.Current.CancellationToken);
        var actions = MascotCapsuleActionTable.Parse(MascotPoseFixture.Build(), TestContext.Current.CancellationToken);
        Assert.Throws<ArgumentException>(() => model.BuildPosedBoneTransforms([Matrix4x4.Identity]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 1, 0, "bad", token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, 10.01, "bad", token: TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, double.NaN, "bad", token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, 0, "bad",
                token: new CancellationToken(true)));
    }
}