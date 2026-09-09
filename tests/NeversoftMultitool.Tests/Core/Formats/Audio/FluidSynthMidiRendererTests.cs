using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class FluidSynthMidiRendererTests
{
    [Theory]
    [InlineData("00F00201F700FF2F00")]
    [InlineData("00F7010100FF2F00")]
    [InlineData("00FF21010100FF2F00")]
    [InlineData("00FF210000FF2F00")]
    public void UnimplementedRoutingAndSysExFailBeforeLoadingLibraryOrWritingPcm(string hex)
    {
        var file = StandardMidiFile.Parse(StandardMidiFileTests.File(0, 480, Convert.FromHexString(hex)), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        Assert.Throws<NotSupportedException>(() =>
            FluidSynthMidiRenderer.Render(file, output, "unused-library", "unused-font", token: TestContext.Current.CancellationToken));
        Assert.Empty(output.ToArray());
    }

    [Fact]
    public void IndependentPatternsRequireAnExplicitSelection()
    {
        var file = StandardMidiFile.Parse(StandardMidiFileTests.File(2, 480,
            Convert.FromHexString("00FF2F00"), Convert.FromHexString("8360FF2F00")), TestContext.Current.CancellationToken);
        Assert.Throws<NotSupportedException>(() => FluidSynthMidiRenderer.Validate(file, null));
        Assert.Equal(1, FluidSynthMidiRenderer.Validate(file, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FluidSynthMidiRenderer.Validate(file, 2));
    }

    [Fact]
    public void AmbiguousConductorPolicyAndLongAuditionsAreRejected()
    {
        var file = StandardMidiFile.Parse(StandardMidiFileTests.File(1, 480,
            Convert.FromHexString("00FF2F00"), Convert.FromHexString("00FF510307A12000FF2F00")), TestContext.Current.CancellationToken);
        Assert.Throws<NotSupportedException>(() => FluidSynthMidiRenderer.Validate(file, null));
        file = StandardMidiFile.Parse(StandardMidiFileTests.File(0, 1, Convert.FromHexString("8932FF2F00")), TestContext.Current.CancellationToken);
        Assert.Throws<NotSupportedException>(() => FluidSynthMidiRenderer.Validate(file, null));
    }

    [Fact]
    public void CancellationAndMissingDependenciesLeaveTheDestinationUntouched()
    {
        var file = StandardMidiFile.Parse(StandardMidiFileTests.File(0, 480, Convert.FromHexString("00FF2F00")), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        Assert.Throws<OperationCanceledException>(() =>
            FluidSynthMidiRenderer.Render(file, output, "unused", "unused", token: new CancellationToken(true)));
        Assert.Throws<FileNotFoundException>(() => FluidSynthMidiRenderer.Render(file, output, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing-library"), "missing-font", token: TestContext.Current.CancellationToken));
        Assert.Empty(output.ToArray());
    }
}