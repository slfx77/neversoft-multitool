using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded standalone XA PCM reads, predictive replay and recovery against the legacy decoder.</summary>
public sealed class XaPcmCursorTests
{
    /// <summary>Partial and cross-window reads preserve complete frames, predictor history, untouched tail and exact EOF.</summary>
    /// <param name="kind">The mono, stereo or raw legacy representation.</param>
    [Theory]
    [InlineData("mono")]
    [InlineData("low-mono")]
    [InlineData("stereo")]
    [InlineData("seven")]
    [InlineData("raw")]
    public void PartialReadsMatchLegacySamplesAndCompleteFrames(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        var data = XaPlaybackTestData.Create(kind);
        var expected = XaPlaybackTestData.Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7, HeadersOnly = true };
        var cursor = new XaPcmCursor(input, token);
        Assert.Equal(expected.SampleRate, cursor.SampleRate);
        Assert.Equal(expected.Channels, cursor.Channels);
        Assert.Equal(expected.Samples.LongLength / expected.Channels, cursor.FrameCount);
        byte? channel = kind switch
        {
            "raw" => null,
            "seven" => 7,
            _ => 2
        };
        Assert.Equal(channel, cursor.ChannelNumber);
        Assert.InRange(input.MaximumRequest, 0, 8);
        input.HeadersOnly = false;
        int[] requests = [3, 2011, 5, 4096];
        var requestIndex = 0;
        while (cursor.FramePosition < cursor.FrameCount)
        {
            var start = cursor.FramePosition;
            var requested = requests[requestIndex++ % requests.Length];
            var samples = Enumerable.Repeat(float.NaN, requested * cursor.Channels).ToArray();
            var read = cursor.Read(samples, token);
            var frames = (int)Math.Min(requested, cursor.FrameCount - start);
            Assert.Equal(start, read.StartFrame);
            Assert.Equal(frames, read.FrameCount);
            Assert.Equal(TimeSpan.FromTicks(start * TimeSpan.TicksPerSecond / expected.SampleRate), read.Timestamp);
            Assert.Equal(start + frames, cursor.FramePosition);
            XaPlaybackTestData.AssertSamples(expected.Samples, samples.AsSpan(0, frames * cursor.Channels), start, cursor.Channels);
            Assert.All(samples.Skip(frames * cursor.Channels), sample => Assert.True(float.IsNaN(sample)));
        }
        var end = cursor.Read(new float[cursor.Channels], token);
        Assert.Equal(cursor.FrameCount, end.StartFrame);
        Assert.Equal(0, end.FrameCount);
        foreach (var position in new[] { cursor.FrameCount / 2 + 3, 1L })
        {
            cursor.Seek(position, token);
            var replayed = new float[5 * cursor.Channels];
            var replay = cursor.Read(replayed, token);
            Assert.Equal(position, replay.StartFrame);
            Assert.Equal(5, replay.FrameCount);
            XaPlaybackTestData.AssertSamples(expected.Samples, replayed, position, cursor.Channels);
        }
        Assert.InRange(input.MaximumRequest, 1, XaStreamConversionFixture.SectorBytes);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Interrupted reads or replay fault the cursor until successful replay restores the exact predictive state.</summary>
    /// <param name="seek">Whether the interruption happens during replay rather than an ordinary read.</param>
    /// <param name="ioFailure">Whether the source throws its exact exception instead of canceling.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InterruptedWorkRequiresReplayAndRecoversLegacyHistory(bool seek, bool ioFailure)
    {
        var token = TestContext.Current.CancellationToken;
        var data = XaPlaybackTestData.Create("stereo");
        var expected = XaPlaybackTestData.Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var cursor = new XaPcmCursor(input, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sourceFailure = new IOException("Standalone XA read failed.");
        input.AfterRead = () =>
        {
            if (input.Position <= 40)
            {
                return;
            }
            if (ioFailure)
            {
                throw sourceFailure;
            }
            cancellation.Cancel();
        };
        Action operation = seek
            ? () => cursor.Seek(2051, cancellation.Token)
            : () => cursor.Read(new float[2], cancellation.Token);
        if (ioFailure)
        {
            Assert.Same(sourceFailure, Assert.Throws<IOException>(operation));
        }
        else
        {
            var failure = Assert.Throws<OperationCanceledException>(operation);
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        input.AfterRead = null;
        var afterFailure = input.BytesRead;
        Assert.Throws<InvalidOperationException>(() => cursor.Read(new float[2], token));
        Assert.Equal(afterFailure, input.BytesRead);
        long[] positions = [2051, 7, cursor.FrameCount, 0];
        foreach (var position in positions)
        {
            cursor.Seek(position, token);
            var samples = new float[10];
            var read = cursor.Read(samples, token);
            var frames = (int)Math.Min(5, cursor.FrameCount - position);
            Assert.Equal(position, read.StartFrame);
            Assert.Equal(frames, read.FrameCount);
            XaPlaybackTestData.AssertSamples(expected.Samples, samples.AsSpan(0, frames * cursor.Channels), position, cursor.Channels);
        }
        Assert.False(input.WasDisposed);
    }

    /// <summary>Invalid frame requests and cancellation before entry do not poison already buffered samples.</summary>
    [Fact]
    public void InvalidRequestsAndPreCancellationLeaveBufferedPcmUsable()
    {
        var token = TestContext.Current.CancellationToken;
        var data = XaPlaybackTestData.Create("stereo");
        var expected = XaPlaybackTestData.Reference(data);
        using var input = new StrObservedStream(data);
        var cursor = new XaPcmCursor(input, token);
        Assert.Equal(1, cursor.Read(new float[2], token).FrameCount);
        var before = input.BytesRead;
        Assert.Throws<ArgumentException>(() => cursor.Read(new float[3], token));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Seek(-1, token));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => cursor.Read(new float[2], cancellation.Token));
        Assert.Equal(before, input.BytesRead);
        var next = new float[2];
        Assert.Equal(1, cursor.Read(next, token).StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, next, 1, cursor.Channels);
    }

    /// <summary>Unsupported later coding is detected during header admission, before any payload is interpreted as four-bit PCM.</summary>
    /// <param name="coding">Changed mono/stereo/rate coding, eight-bit coding or a reserved bit in a later header.</param>
    [Theory]
    [InlineData(0x05)]
    [InlineData(0x10)]
    [InlineData(0x80)]
    public void UnsupportedLaterCodingIsExplicitAndLeavesBorrowedInputOpen(int coding)
    {
        var data = XaPlaybackTestData.Create("mono");
        data[XaStreamConversionFixture.SectorBytes + 3] = (byte)coding;
        data[XaStreamConversionFixture.SectorBytes + 7] = (byte)coding;
        using var input = new StrObservedStream(data) { MaximumRead = 3, HeadersOnly = true };

        Assert.Throws<NotSupportedException>(() => new XaPcmCursor(input, TestContext.Current.CancellationToken));

        Assert.InRange(input.MaximumRequest, 1, 8);
        Assert.False(input.WasDisposed);
    }
}
