using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks caller-specific encoded limits before borrowing or snapshotting an owned audio cursor.</summary>
public sealed class AudioSourceInputBoundedAdmissionTests
{
    /// <summary>Exact and empty extents remain readable under either owning preparation path.</summary>
    /// <param name="seekable">Whether the original cursor exposes its extent.</param>
    /// <param name="length">The original byte count and exact admitted ceiling.</param>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 16)]
    [InlineData(false, 16)]
    public void ExactRemainingExtentIsAdmittedAndRetired(bool seekable, int length)
    {
        using var cursor = new VagConversionTestStream("raw", length, seekable, maximumReadBytes: 3);
        using var source = new WavePassThroughTestSource("input", () => cursor);
        var firstByte = AudioSourceInput.Execute(source, input =>
        {
            Assert.Equal(length, input.Length);
            Assert.Equal(0, input.Position);
            return input.ReadByte();
        }, cancellationToken: TestContext.Current.CancellationToken, maximumInputBytes: length);

        Assert.Equal(length == 0 ? -1 : 0x0C, firstByte);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Known oversized extents reject before body reads; forward captures stop after their one-byte overflow probe.</summary>
    /// <param name="seekable">Selects the known-extent guard or Shared's bounded snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverflowCannotReachTheOperation(bool seekable)
    {
        using var cursor = new VagConversionTestStream("raw", 16, seekable, maximumReadBytes: 3);
        using var source = new WavePassThroughTestSource("input", () => cursor);
        var operationReached = false;
        var error = Record.Exception(() => AudioSourceInput.Execute(source, input =>
        {
            operationReached = true;
            return input.Length;
        }, cancellationToken: TestContext.Current.CancellationToken, maximumInputBytes: 8));

        if (seekable)
        {
            var failure = Assert.IsType<IOException>(error);
            Assert.Equal("The audio source exceeds its 8-byte input limit.", failure.Message);
            Assert.Equal(0, cursor.BytesRead);
        }
        else
        {
            var failure = Assert.IsType<NotSupportedException>(error);
            Assert.Equal("The snapshot input exceeds the allowed byte count.", failure.Message);
            Assert.Equal(9, cursor.BytesRead);
            Assert.InRange(cursor.MaximumRequestedBytes, 1, 9);
        }
        Assert.False(operationReached);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>The requested limit applies to the remaining range rather than bytes before an already-positioned cursor.</summary>
    [Fact]
    public void PositionedCursorRetainsItsRemainingRange()
    {
        using var cursor = new VagConversionTestStream("raw", 16) { Position = 8 };
        using var source = new WavePassThroughTestSource("positioned", () => cursor);
        var firstByte = AudioSourceInput.Execute(source, input =>
        {
            Assert.Equal(8, input.Length);
            Assert.Equal(0, input.Position);
            return input.ReadByte();
        }, cancellationToken: TestContext.Current.CancellationToken, maximumInputBytes: 8);

        Assert.Equal(0x21, firstByte);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>An invalid caller limit cannot open or materialize the source.</summary>
    [Fact]
    public void NegativeLimitIsRejectedBeforeOpening()
    {
        using var source = new WavePassThroughTestSource("unopened", () =>
            throw new InvalidOperationException("The invalid request must not open this source."));

        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioSourceInput.Execute(source, _ => 0, cancellationToken: TestContext.Current.CancellationToken, maximumInputBytes: -1));

        Assert.Equal("maximumInputBytes", error.ParamName);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }
}
