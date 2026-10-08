using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks first-presentation parity and the explicit one-frame source lifecycle.</summary>
public sealed class Vid1PosterSourceTests
{
    /// <summary>Checks RGBA pixels against the complete existing BGRA presentation provider after the input is closed.</summary>
    /// <param name="sourceName">The filename-driven variant to preserve through both paths.</param>
    [Theory]
    [InlineData("atvi.vid")]
    [InlineData("intro.vid")]
    public async Task FirstRgbaFrameMatchesLegacyPresentationAndThenEnds(string sourceName)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16, frames:
        [new Vid1SyntheticVideoFrameSpec(0x2107), new Vid1SyntheticVideoFrameSpec(0x4014, 1)]);
        Assert.True(Vid1VideoFile.TryParse(data, sourceName, out var legacy, out var error), error);
        var expected = new Vid1BgraPresentationFrameProvider(legacy!).DecodeNextFrame();
        Assert.NotNull(expected);
        Vid1VideoFile poster;
        using (var input = new Vid1PosterTestStream(data))
            poster = Vid1PosterReader.Read(input, sourceName, TestContext.Current.CancellationToken);
        await using var source = new Vid1PosterSource(poster);

        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);

        Assert.False(source.CanSeek);
        Assert.Null(source.Duration);
        Assert.NotNull(frame);
        Assert.Equal(expected.Width, frame.Image.Width);
        Assert.Equal(expected.Height, frame.Image.Height);
        Assert.Equal(TimeSpan.Zero, frame.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(1001d / 30000), frame.Duration);
        var actual = frame.Image.Pixels.ToArray();
        Assert.Equal(expected.Bgra8.Length, actual.Length);
        for (var offset = 0; offset < actual.Length; offset += 4)
        {
            Assert.Equal(expected.Bgra8[offset + 2], actual[offset]);
            Assert.Equal(expected.Bgra8[offset + 1], actual[offset + 1]);
            Assert.Equal(expected.Bgra8[offset], actual[offset + 2]);
            Assert.Equal(expected.Bgra8[offset + 3], actual[offset + 3]);
        }
        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Checks cancellation before allocation, unsupported seek and terminal repeated disposal.</summary>
    [Fact]
    public async Task CancellationAndDisposalRespectOneFrameOwnership()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16);
        using var input = new Vid1PosterTestStream(data);
        var poster = Vid1PosterReader.Read(input, null, TestContext.Current.CancellationToken);
        await using var source = new Vid1PosterSource(poster);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.ReadAsync(cancellation.Token));
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken));
        await source.DisposeAsync();
        await source.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken));
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks source admission independently of the bounded stream reader.</summary>
    /// <param name="width">The coded width accepted by the complete parser.</param><param name="height">The coded height.</param>
    [Theory]
    [InlineData(2049, 16)]
    [InlineData(16, 2049)]
    [InlineData(1025, 1024)]
    public void SourceRejectsExcessiveDimensionsBeforeDecoding(int width, int height)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: width, height: height);
        Assert.True(Vid1VideoFile.TryParse(data, null, out var file, out var error), error);
        Assert.Throws<NotSupportedException>(() => new Vid1PosterSource(file!));
    }

    /// <summary>Checks that a complete multi-frame document cannot masquerade as the one-frame poster adapter.</summary>
    [Fact]
    public void SourceRejectsMultiFrameDocuments()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16, frames:
        [new Vid1SyntheticVideoFrameSpec(0x2107), new Vid1SyntheticVideoFrameSpec(0x4016)]);
        Assert.True(Vid1VideoFile.TryParse(data, null, out var file, out var error), error);
        Assert.Throws<ArgumentException>(() => new Vid1PosterSource(file!));
        Assert.Throws<ArgumentNullException>(() => new Vid1PosterSource(null!));
    }
}
