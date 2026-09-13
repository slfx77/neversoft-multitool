using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks compressed read bounds, later-payload admission and per-pass decode limits.</summary>
public sealed class Vid1PosterTimingBoundsTests
{
    /// <summary>Checks an early timed read scans later tags but never reads the later compressed payload.</summary>
    [Fact]
    public async Task TimedReadSkipsUnneededLaterPayload()
    {
        var frames = Enumerable.Range(0, 12).Select(_ => new Vid1SyntheticVideoFrameSpec(0x2107)).ToArray();
        frames[^1] = new Vid1SyntheticVideoFrameSpec(0x4016, CodedPayload: new byte[65536]);
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16, frameRateNumerator: 30,
            frameRateDenominator: 1, frames: frames);
        var prefixEnd = Vid1PosterTimingFixture.FrameOffset(data, 11) + 32 + 16;
        using var input = new Vid1PosterTestStream(data) { ReadLimit = prefixEnd, MaximumRead = 5 };
        await using var source = new Vid1PosterStreamSource(input, null, TestContext.Current.CancellationToken);

        await source.SeekAsync(Vid1PosterTimingFixture.Time(3), TestContext.Current.CancellationToken);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(frame);
        Assert.Equal(Vid1PosterTimingFixture.Time(3), frame.Timestamp);
        Assert.Equal(prefixEnd, input.MaximumReadEnd);
        Assert.InRange(input.BytesRead, 1, 4096);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks an oversized later VIDD is scanned by tag but rejected before its payload is read or allocated.</summary>
    [Fact]
    public async Task OversizedLaterFrameFailsBeforePayloadReadAndCanReset()
    {
        var data = Vid1PosterTimingFixture.Create(2);
        var secondFrame = Vid1PosterTimingFixture.FrameOffset(data, 1);
        var viddOffset = secondFrame + 32;
        const uint viddSize = 16 * 1024 * 1024 + 1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(viddOffset + 4, 4), viddSize);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(secondFrame + 4, 4), viddSize + 32);
        using var input = new Vid1PosterTestStream(data, viddOffset + (long)viddSize) { ReadLimit = viddOffset + 16 };
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<NotSupportedException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(viddOffset + 16, input.MaximumReadEnd);
        Assert.InRange(input.BytesRead, 1, 2048);
        await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        var first = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks an inadmissible seek does no decoder work and leaves an established position usable.</summary>
    [Fact]
    public async Task SeekBudgetFailureOccursBeforeReadsAndPreservesPosition()
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(300, 300));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        var before = input.BytesRead;

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await source.SeekAsync(Vid1PosterTimingFixture.Time(255, 300), TestContext.Current.CancellationToken));

        Assert.Equal(before, input.BytesRead);
        var next = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(next);
        Assert.Equal(Vid1PosterTimingFixture.Time(1, 300), next.Timestamp);
    }

    /// <summary>Checks the inclusive pass limit, its next-read failure, and reset recovery without retaining a frame list.</summary>
    [Fact]
    public async Task ExactDecodeBudgetAllowsTargetAndRejectsFurtherLookahead()
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(300, 300));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);

        await source.SeekAsync(Vid1PosterTimingFixture.Time(254, 300), TestContext.Current.CancellationToken);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(Vid1PosterTimingFixture.Time(254, 300), frame.Timestamp);
        var before = input.BytesRead;
        await Assert.ThrowsAsync<NotSupportedException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(before, input.BytesRead);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        var first = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        Assert.Equal(TimeSpan.Zero, first.Timestamp);
    }

    /// <summary>Checks seeking to the known end bypasses decoding even when reaching the last frame would exceed its budget.</summary>
    [Fact]
    public async Task SeekToEndDoesNotDecodeBeyondBudget()
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(300, 300));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        var before = input.BytesRead;

        await source.SeekAsync(source.Duration!.Value, TestContext.Current.CancellationToken);

        Assert.Null(await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(before, input.BytesRead);
        await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
    }
}
