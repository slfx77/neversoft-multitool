using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks compatibility fallback cancellation and actual converter adoption without child processes.</summary>
public sealed class VideoSourceStreamTests
{
    /// <summary>The base source fallback checks the original token before and after its legacy byte read.</summary>
    /// <param name="beforeRead">Whether cancellation precedes opening or occurs inside the legacy reader.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FallbackPreservesCancellationAtBothReadBoundaries(bool beforeRead)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        if (beforeRead)
        {
            await cancellation.CancelAsync();
        }
        var source = new VideoStreamingTestSource([1, 2, 3], beforeRead ? null : cancellation.Cancel);
        var error = Assert.ThrowsAny<OperationCanceledException>(() => source.OpenRead(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(beforeRead ? 0 : 1, source.Reads);
    }

    /// <summary>A real VID1 parse failure is reached through streamed staging without ReadBytes, FFmpeg discovery or output creation.</summary>
    [Fact]
    public async Task ActualConversionRouteUsesStreamAndPreservesNativeParseFailure()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        byte[] malformed = [0x01, 0x02, 0x03, 0x04];
        var referencePath = Path.Combine(directory.Path, "reference.vid");
        await File.WriteAllBytesAsync(referencePath, malformed, token);
        Assert.False(Vid1VideoConverter.TryProbe(referencePath, out _, out var expectedError));
        Assert.NotNull(expectedError);
        using var input = new MemoryStream(malformed, writable: false);
        var opens = 0;
        var source = new VideoStreamingTestSource(malformed, open: actualToken =>
        {
            Assert.Equal(token, actualToken);
            opens++;
            return input;
        });
        var destination = Path.Combine(directory.Path, "not-created-output");
        var request = new VideoConversionRequest(source, "intro.vid", "video/intro.vid", destination);
        var result = await new VideoConversionOperation().ExecuteAsync(request, token);
        Assert.False(result.Success);
        Assert.Equal(expectedError, result.ErrorMessage);
        Assert.Equal(1, opens);
        Assert.Equal(0, source.Reads);
        Assert.False(input.CanRead);
        Assert.False(Directory.Exists(destination));
    }
}
