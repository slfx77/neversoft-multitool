using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks cancellation entry semantics and exact pixels through the retained MDEC API.</summary>
public sealed class MdecCancellationTests
{
    /// <summary>A canceled call does not parse corrupt data or allocate its requested pixel planes.</summary>
    [Fact]
    public void CancellationPrecedesPayloadParsingAndAllocation()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            MdecDecoder.DecodeFrame([], 2048, 2048, canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
    }

    /// <summary>Explicit tokens and the existing method-group signature emit exact constant pixels, including clipped edges.</summary>
    [Theory]
    [InlineData(16, 16, 0, 128)]
    [InlineData(13, 17, 128, 160)]
    public void OriginalSignatureAndCancelableOverloadPreservePixels(int width, int height, int dc, byte expected)
    {
        Func<byte[], int, int, byte[]> original = MdecDecoder.DecodeFrame;
        var data = StrPosterFixture.Frame(dc, width, height);
        var pixels = MdecDecoder.DecodeFrame(data, width, height, TestContext.Current.CancellationToken);
        Assert.Equal(width * height * 3, pixels.Length);
        Assert.All(pixels, value => Assert.Equal(expected, value));
        Assert.Equal(original(data, width, height), pixels);
    }

    /// <summary>An uncanceled overload retains the exact existing corruption diagnostic.</summary>
    [Fact]
    public void CorruptionDiagnosticIsUnchanged()
    {
        var original = Assert.Throws<InvalidDataException>(() => MdecDecoder.DecodeFrame(new byte[8], 16, 16));
        var current = Assert.Throws<InvalidDataException>(() =>
            MdecDecoder.DecodeFrame(new byte[8], 16, 16, TestContext.Current.CancellationToken));
        Assert.Equal(original.Message, current.Message);
    }
}
