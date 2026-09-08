namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsSingularAnimationTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("perfectbalance")]
    [InlineData("mult")]
    [InlineData("boostbank")]
    [InlineData("boostfull")]
    [InlineData("instantboost")]
    [InlineData("cs03")]
    [InlineData("cs02")]
    public void SingularCorpus_RealGlbPreservesEverySourceFrameAndMaterial(string name)
    {
        Assert.SkipUnless(paths.SampleBuildsDir != null, "Sample corpus absent");
        var spec = NdsSingularAnimationVerification.Cases.Single(c => c.Name == name);
        var result = NdsSingularAnimationVerification.Verify(paths.SampleBuildsDir!, spec);
        Assert.Equal(spec.Frames, result.Frames);
        Assert.Equal(0, result.NewlyDrawableBindRejectedTriangles);
        Assert.True(result.ComparedCorners >= (long)spec.Frames * spec.Triangles * 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RawLocalSkin_FiltersInPosedSpaceAndSurvivesActualGlb(int variant)
    {
        NdsSingularAnimationVerification.VerifySynthetic(variant);
    }
}