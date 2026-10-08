using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks timed poster composition, exact frame boundaries and reset-and-forward presentation.</summary>
public sealed class Vid1PosterTimingTests
{
    /// <summary>Checks the actual default recipe below and above its one-second cap against complete decoding.</summary>
    /// <param name="count">The source frame count at 30 fps.</param><param name="expectedOrdinal">The independently expected target ordinal.</param>
    [Theory]
    [InlineData(60, 6)]
    [InlineData(600, 30)]
    public async Task DefaultPosterUsesTenPercentCappedAtOneSecond(int count, int expectedOrdinal)
    {
        var data = Vid1PosterTimingFixture.Create(count);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 7 };

        var image = await Vid1Poster.ReadAsync(input, "atvi.vid", 32, 16, TestContext.Current.CancellationToken);

        Assert.NotNull(image);
        Vid1PosterTimingFixture.EqualPixels(Vid1PosterTimingFixture.LegacyFrame(data, expectedOrdinal), image);
        Assert.False(input.WasDisposed);
        using var targetInput = new Vid1PosterTestStream(data) { MaximumRead = 7 };
        await using var source = new Vid1PosterStreamSource(targetInput, "atvi.vid", TestContext.Current.CancellationToken);
        await source.SeekAsync(TimeSpan.FromSeconds(count == 60 ? 0.2 : 1), TestContext.Current.CancellationToken);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(Vid1PosterTimingFixture.Time(expectedOrdinal), frame.Timestamp);
        Vid1PosterTimingFixture.EqualPixels(Vid1PosterTimingFixture.LegacyFrame(data, expectedOrdinal), frame.Image);
        Assert.Equal(targetInput.BytesRead, input.BytesRead);
        using var firstInput = new Vid1PosterTestStream(data) { MaximumRead = 7 };
        await using var firstSource = new Vid1PosterStreamSource(firstInput, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await firstSource.ReadAsync(TestContext.Current.CancellationToken));
        Assert.True(input.BytesRead > firstInput.BytesRead);
    }

    /// <summary>Checks both sides of the floored NTSC boundaries where reciprocal floating-point conversion loses a frame.</summary>
    /// <param name="ticks">The seek time in 100-nanosecond ticks.</param><param name="expectedTicks">The containing frame's expected start.</param>
    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(333665L, 0L)]
    [InlineData(333666L, 333666L)]
    [InlineData(333667L, 333666L)]
    [InlineData(667332L, 333666L)]
    [InlineData(667333L, 667333L)]
    [InlineData(1000999L, 667333L)]
    [InlineData(1001000L, 1001000L)]
    public async Task SeekSelectsContainingFrameAtNtscTickBoundaries(long ticks, long expectedTicks)
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(12, 30000, 1001));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);

        await source.SeekAsync(TimeSpan.FromTicks(ticks), TestContext.Current.CancellationToken);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(frame);
        Assert.Equal(TimeSpan.FromTicks(expectedTicks), frame.Timestamp);
        Assert.True(frame.Timestamp <= TimeSpan.FromTicks(ticks));
        Assert.True(frame.Timestamp + frame.Duration > TimeSpan.FromTicks(ticks));
    }

    /// <summary>Checks representative emitted NTSC timestamps round-trip, including backward seeks after EOF.</summary>
    [Fact]
    public async Task EmittedTimestampsRoundTripThroughBackwardAndForwardSeeks()
    {
        var data = Vid1PosterTimingFixture.Create(9, 30000, 1001);
        using var input = new Vid1PosterTestStream(data);
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.True(source.CanSeek);
        Assert.Equal(Vid1PosterTimingFixture.Time(9, 30000, 1001), source.Duration);
        foreach (var ordinal in new[] { 0, 5, 2, 8, 0, 7, 1 })
        {
            var timestamp = Vid1PosterTimingFixture.Time(ordinal, 30000, 1001);
            await source.SeekAsync(timestamp, TestContext.Current.CancellationToken);
            var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(frame);
            Assert.Equal(timestamp, frame.Timestamp);
            Assert.Equal(Vid1PosterTimingFixture.Time(ordinal + 1, 30000, 1001) - timestamp, frame.Duration);
            Vid1PosterTimingFixture.EqualPixels(Vid1PosterTimingFixture.LegacyFrame(data, ordinal), frame.Image);
        }
        await source.SeekAsync(source.Duration!.Value, TestContext.Current.CancellationToken);
        var beforeEof = input.BytesRead;
        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(beforeEof, input.BytesRead);
        await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        var first = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
        Vid1PosterTimingFixture.EqualPixels(Vid1PosterTimingFixture.LegacyFrame(data, 0), first.Image);
    }

    /// <summary>Checks sequential compressed input retains B/reference order and flushes the final held reference.</summary>
    [Fact]
    public async Task StreamedProviderPreservesBFrameOrderAndFinalReference()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16, frames:
        [new(0x2107), new(0x4016, 1), new(0x8026, 2), new(0x4016, 1), new(0x8026, 2), new(0x4016, 1)]);
        Assert.True(Vid1VideoFile.TryParse(data, "atvi.vid", out var complete, out var error), error);
        Assert.Equal(new[] { 0, 1, 2, 1, 2, 1 }, complete!.Frames.Select(frame => frame.PreambleClass));
        using var providerInput = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        var scan = Vid1PosterReader.Scan(providerInput, "atvi.vid", TestContext.Current.CancellationToken);
        var cursor = new Vid1PosterFrames(providerInput, scan);
        var streamed = new Vid1BgraPresentationFrameProvider(scan.Header, cursor.Read);
        var retained = new Vid1BgraPresentationFrameProvider(complete);
        using var sourceInput = new Vid1PosterTestStream(data);
        await using var source = new Vid1PosterStreamSource(sourceInput, "atvi.vid", TestContext.Current.CancellationToken);
        var pixels = new byte[32 * 16 * 4];
        var expectedIndices = new[] { 0, 2, 1, 4, 3, 5 };
        for (var ordinal = 0; ordinal < expectedIndices.Length; ordinal++)
        {
            Assert.True(streamed.TryDecodeNextFrame(pixels, out var index, TestContext.Current.CancellationToken));
            var legacy = retained.DecodeNextFrame();
            Assert.NotNull(legacy);
            Assert.Equal(expectedIndices[ordinal], index);
            Assert.Equal(index, legacy.FrameIndex);
            Assert.Equal(legacy.Bgra8, pixels);
            var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(frame);
            Assert.Equal(Vid1PosterTimingFixture.Time(ordinal, 30000, 1001), frame.Timestamp);
            Vid1PosterTimingFixture.EqualPixels(legacy, frame.Image);
        }
        Assert.False(streamed.TryDecodeNextFrame(pixels, out _, TestContext.Current.CancellationToken));
        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
    }
}
