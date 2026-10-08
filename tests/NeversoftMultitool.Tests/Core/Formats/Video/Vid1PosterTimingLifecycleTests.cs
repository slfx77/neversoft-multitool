using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks interruption recovery, preflight state retention and borrowed input ownership.</summary>
public sealed class Vid1PosterTimingLifecycleTests
{
    /// <summary>Checks that a token canceled before read or seek leaves the existing next ordinal untouched.</summary>
    /// <param name="seek">Whether to exercise a pre-canceled seek instead of a read.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledOperationPreservesNextFrame(bool seek)
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(6));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        var before = input.BytesRead;
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        if (seek)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.SeekAsync(TimeSpan.Zero, canceled.Token));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.ReadAsync(canceled.Token));

        Assert.Equal(before, input.BytesRead);
        var next = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(next);
        Assert.Equal(Vid1PosterTimingFixture.Time(1), next.Timestamp);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks interruption during actual compressed reads requires reset and reset reproduces the initial frame.</summary>
    /// <param name="seek">Whether to interrupt a reset-and-forward seek instead of a frame read.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveCancellationRequiresAndAllowsReset(bool seek)
    {
        var data = Vid1PosterTimingFixture.Create(8);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 1 };
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        using var canceled = new CancellationTokenSource();
        var reads = 0;
        input.BeforeRead = () => { if (++reads == 3) canceled.Cancel(); };

        if (seek)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await source.SeekAsync(Vid1PosterTimingFixture.Time(4), canceled.Token));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await source.ReadAsync(canceled.Token));

        Assert.Equal(3, reads);
        input.BeforeRead = null;
        var beforeFaultCheck = input.BytesRead;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(beforeFaultCheck, input.BytesRead);
        await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        var reset = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(reset);
        Assert.Equal(TimeSpan.Zero, reset.Timestamp);
        Vid1PosterTimingFixture.EqualPixels(Vid1PosterTimingFixture.LegacyFrame(data, 0), reset.Image);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks a read failure is not mistaken for EOF and does not make the source permanently unusable.</summary>
    [Fact]
    public async Task InputFailureRequiresResetAndDoesNotDisposeInput()
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(5));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        input.BeforeRead = () => throw new IOException("Synthetic input failure.");

        await Assert.ThrowsAsync<IOException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        input.BeforeRead = null;
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        await source.SeekAsync(Vid1PosterTimingFixture.Time(2), TestContext.Current.CancellationToken);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(Vid1PosterTimingFixture.Time(2), frame.Timestamp);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks invalid seek requests fail before changing the established source position or touching input.</summary>
    /// <param name="beforeStart">Whether the rejected time is before zero or after the declared end.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidSeekPreservesExistingPosition(bool beforeStart)
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(5));
        await using var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        var before = input.BytesRead;
        var position = beforeStart ? TimeSpan.FromTicks(-1) : source.Duration!.Value + TimeSpan.FromTicks(1);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await source.SeekAsync(position, TestContext.Current.CancellationToken));

        Assert.Equal(before, input.BytesRead);
        var frame = await source.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(frame);
        Assert.Equal(Vid1PosterTimingFixture.Time(1), frame.Timestamp);
    }

    /// <summary>Checks repeated source disposal is terminal while ownership of the input remains with the caller.</summary>
    [Fact]
    public async Task DisposalIsIdempotentAndKeepsBorrowedStreamOpen()
    {
        using var input = new Vid1PosterTestStream(Vid1PosterTimingFixture.Create(3));
        var source = new Vid1PosterStreamSource(input, "atvi.vid", TestContext.Current.CancellationToken);
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
        await source.DisposeAsync();
        await source.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.ReadAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken));

        Assert.False(input.WasDisposed);
        Assert.True(input.CanRead);
    }
}
