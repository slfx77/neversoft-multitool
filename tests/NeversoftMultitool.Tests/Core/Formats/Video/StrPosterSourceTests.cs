using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks the shared poster recipe against actual sector timing and strict selected-frame decoding.</summary>
public sealed class StrPosterSourceTests
{
    /// <summary>Ten-percent positioning uses complete-frame ordinals and never decodes an earlier corrupt frame.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedDefaultSelectsTimedFrameAndOwnsFittedPixels(bool riff)
    {
        using var input = new Vid1PosterTestStream(StrPosterFixture.Video(corruptOrdinal: 0, riff: riff)) { MaximumRead = 7 };
        var source = new StrPosterSource(input, TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromTicks(13_333_333), source.Duration);
        var poster = await VideoPoster.ReadDefaultAsync(source, 7, 7, TestContext.Current.CancellationToken);
        await source.DisposeAsync();
        Assert.False(input.WasDisposed);
        Assert.NotNull(poster);
        Assert.Equal(7, poster.Width);
        Assert.Equal(7, poster.Height);
        AssertColor(poster, 160);
    }

    /// <summary>Long videos use the shared one-second cap and skip preceding compressed payload decoding.</summary>
    [Fact]
    public async Task SharedDefaultUsesOneSecondCap()
    {
        using var input = new MemoryStream(StrPosterFixture.Video(160, brightOrdinal: 15, corruptOrdinal: 0));
        await using var source = new StrPosterSource(input);
        var poster = await VideoPoster.ReadDefaultAsync(source, 16, 16, TestContext.Current.CancellationToken);
        Assert.NotNull(poster);
        AssertColor(poster, 160);
    }

    /// <summary>Exact floored timestamps, prior ticks, backward seeks and positive end share one timeline.</summary>
    [Fact]
    public async Task SeekAndReadUseIdenticalTickBoundaries()
    {
        using var input = new MemoryStream(StrPosterFixture.Video());
        await using var source = new StrPosterSource(input);
        await source.SeekAsync(TimeSpan.FromTicks(1_333_333));
        var selected = await source.ReadAsync();
        Assert.NotNull(selected);
        Assert.Equal(TimeSpan.FromTicks(1_333_333), selected.Timestamp);
        AssertColor(selected.Image, 160);
        await source.SeekAsync(TimeSpan.FromTicks(1_333_332));
        var previous = await source.ReadAsync();
        Assert.NotNull(previous);
        Assert.Equal(TimeSpan.FromTicks(666_666), previous.Timestamp);
        AssertColor(previous.Image, 128);
        await source.SeekAsync(source.Duration!.Value);
        Assert.Null(await source.ReadAsync());
        await source.SeekAsync(TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, (await source.ReadAsync())!.Timestamp);
    }

    /// <summary>Source cancellation during an actual short read requires reset, then permits a successful retry.</summary>
    [Fact]
    public async Task InterruptedReadRequiresResetAndLeavesInputBorrowed()
    {
        using var input = new Vid1PosterTestStream(StrPosterFixture.Video()) { MaximumRead = 7 };
        await using var source = new StrPosterSource(input);
        using var canceled = new CancellationTokenSource();
        input.BeforeRead = canceled.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync(canceled.Token).AsTask());
        input.BeforeRead = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ReadAsync().AsTask());
        await source.SeekAsync(TimeSpan.Zero);
        AssertColor((await source.ReadAsync())!.Image, 128);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Pre-canceled seeks and invalid positions leave an already selected frame unchanged.</summary>
    [Fact]
    public async Task InvalidOrPreCanceledSeekPreservesPosition()
    {
        using var input = new MemoryStream(StrPosterFixture.Video());
        await using var source = new StrPosterSource(input);
        await source.SeekAsync(TimeSpan.FromTicks(1_333_333));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.SeekAsync(TimeSpan.Zero, canceled.Token).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.SeekAsync(TimeSpan.FromTicks(-1)).AsTask());
        AssertColor((await source.ReadAsync())!.Image, 160);
    }

    /// <summary>Unsupported MDEC data propagates instead of producing a successful opaque-black poster.</summary>
    [Fact]
    public async Task CorruptSelectedFrameDoesNotBecomeBlackSuccess()
    {
        using var input = new MemoryStream(StrPosterFixture.Video(corruptOrdinal: 2));
        await using var source = new StrPosterSource(input);
        await Assert.ThrowsAsync<InvalidDataException>(() => VideoPoster.ReadDefaultAsync(source, 16, 16).AsTask());
    }

    /// <summary>Checks every output pixel against the fixture's analytically encoded DC-only color.</summary>
    /// <param name="image">Owned straight RGBA output.</param><param name="level">The expected value of each color channel.</param>
    private static void AssertColor(DecodedImage image, byte level)
    {
        var bytes = image.Pixels.Span;
        for (var index = 0; index < bytes.Length; index += 4)
        {
            Assert.Equal(level, bytes[index]);
            Assert.Equal(level, bytes[index + 1]);
            Assert.Equal(level, bytes[index + 2]);
            Assert.Equal((byte)255, bytes[index + 3]);
        }
    }
}
