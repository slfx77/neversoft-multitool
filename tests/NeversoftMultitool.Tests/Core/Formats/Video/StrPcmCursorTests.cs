using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>
///     Checks bounded XA playback of the lowest channel against the existing channel decoder, and explicit cursor
///     lifetimes.
/// </summary>
public sealed class StrPcmCursorTests
{
    private const int SectorBytes = 2336;
    private const int SamplesPerSector = 4032;

    /// <summary>Admission reads only duplicated XA subheaders, including every later audio sector.</summary>
    [Fact]
    public void AdmissionReadsEightByteHeadersWithoutAudioPayloads()
    {
        var data = HistoryVideo();
        using var input = new StrObservedStream(data) { HeadersOnly = true, MaximumRead = 3 };
        input.AfterRead = () => Assert.InRange(input.Position % SectorBytes, 1, 8);

        var cursor = new StrPcmCursor(input, TestContext.Current.CancellationToken);

        Assert.Equal(37800, cursor.SampleRate);
        Assert.Equal(2, cursor.Channels);
        // One stereo sector, then two mono sectors each spread to both sides.
        Assert.Equal(SamplesPerSector / 2 + 2L * SamplesPerSector, cursor.FrameCount);
        Assert.Equal(0L, cursor.FramePosition);
        Assert.Equal(data.Length / SectorBytes * 8L, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 8);
        Assert.False(input.WasDisposed);
    }

    /// <summary>One requested frame decodes only its containing sector and retains that sector for the next read.</summary>
    [Fact]
    public void TinyReadsNeverTouchTheFollowingSector()
    {
        var token = TestContext.Current.CancellationToken;
        var data = HistoryVideo();
        var expected = Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var cursor = new StrPcmCursor(input, token);
        input.AfterRead = () => Assert.InRange(input.Position, 0, 2L * SectorBytes);
        var before = input.BytesRead;
        var samples = new float[cursor.Channels];

        var first = cursor.Read(samples, token);

        Assert.Equal(0L, first.StartFrame);
        Assert.Equal(1, first.FrameCount);
        AssertSamples(expected.Samples, samples, 0, cursor.Channels);
        Assert.InRange(input.BytesRead - before, SectorBytes, SectorBytes + 16L);
        var afterFirst = input.BytesRead;
        var second = cursor.Read(samples, token);
        Assert.Equal(1L, second.StartFrame);
        AssertSamples(expected.Samples, samples, 1, cursor.Channels);
        Assert.Equal(afterFirst, input.BytesRead);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Partial and cross-sector reads follow each sector's mono or stereo coding and keep the played channel's
    /// continuous history, passing over a higher channel's sector at another rate.</summary>
    /// <param name="riff">Whether sectors use the RIFF/CDXA container.</param>
    /// <param name="coding">The first audio sector's coding; later sectors switch between mono and stereo.</param>
    [Theory]
    [InlineData(false, 0x01)]
    [InlineData(true, 0x01)]
    [InlineData(false, 0x04)]
    [InlineData(true, 0x04)]
    public void PartialReadsMatchLegacyPcmAcrossChannelAndCodingChanges(bool riff, int coding)
    {
        var token = TestContext.Current.CancellationToken;
        var normalized = HistoryVideo((byte)coding);
        var expected = Reference(normalized);
        var resetSecond = Reference(Audio(2, (byte)coding, 0));
        Assert.NotEqual((short)0, expected.Samples[SamplesPerSector]);
        Assert.Equal((short)0, resetSecond.Samples[0]);
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var cursor = new StrPcmCursor(input, token);
        Assert.Equal(expected.SampleRate, cursor.SampleRate);
        Assert.Equal(expected.Channels, cursor.Channels);
        Assert.Equal(expected.Samples.LongLength / cursor.Channels, cursor.FrameCount);
        int[] requests = [3, 2011, 5, 1999, 4096];
        var requestIndex = 0;

        while (cursor.FramePosition < cursor.FrameCount)
        {
            var start = cursor.FramePosition;
            var requested = requests[requestIndex++ % requests.Length];
            var samples = new float[requested * cursor.Channels];
            Array.Fill(samples, float.NaN);
            var read = cursor.Read(samples, token);
            var frames = (int)Math.Min(requested, cursor.FrameCount - start);
            Assert.Equal(start, read.StartFrame);
            Assert.Equal(frames, read.FrameCount);
            Assert.Equal(TimeSpan.FromSeconds((double)start / cursor.SampleRate), read.Timestamp);
            Assert.Equal(start + frames, cursor.FramePosition);
            AssertSamples(expected.Samples, samples.AsSpan(0, frames * cursor.Channels), start, cursor.Channels);
            Assert.All(samples.Skip(frames * cursor.Channels), sample => Assert.True(float.IsNaN(sample)));
        }

        var end = cursor.Read(new float[cursor.Channels], token);
        Assert.Equal(cursor.FrameCount, end.StartFrame);
        Assert.Equal(0, end.FrameCount);
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Forward, backward and end seeks replay predictive history and position the exact requested PCM frame.</summary>
    [Fact]
    public void SeeksMatchLegacyPcmAtExactFramesAndEof()
    {
        var token = TestContext.Current.CancellationToken;
        var data = HistoryVideo();
        var expected = Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var cursor = new StrPcmCursor(input, token);
        long[] positions = [2051, 7, 4031, 2015, cursor.FrameCount, 0];

        foreach (var position in positions)
        {
            cursor.Seek(position, token);
            Assert.Equal(position, cursor.FramePosition);
            var samples = new float[14];
            var read = cursor.Read(samples, token);
            var frames = (int)Math.Min(7, cursor.FrameCount - position);
            Assert.Equal(position, read.StartFrame);
            Assert.Equal(frames, read.FrameCount);
            AssertSamples(expected.Samples, samples.AsSpan(0, frames * cursor.Channels), position, cursor.Channels);
        }

        Assert.False(input.WasDisposed);
    }

    /// <summary>A malformed later audio subheader is rejected during admission without touching its payload.</summary>
    [Fact]
    public void AdmissionRejectsMalformedLaterDuplicatedSubheader()
    {
        var data = HistoryVideo();
        data[3 * SectorBytes + 4] ^= 1;
        using var input = new StrObservedStream(data) { HeadersOnly = true, MaximumRead = 3 };

        Assert.Throws<InvalidDataException>(() => new StrPcmCursor(input, TestContext.Current.CancellationToken));

        Assert.InRange(input.MaximumRequest, 1, 8);
        Assert.False(input.WasDisposed);
    }

    /// <summary>A soundtrack whose sectors change rate is refused during admission, reading only headers.</summary>
    [Fact]
    public void AdmissionRefusesChangedSampleRate()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), Audio(7, 0x01, 0x21),
            StrStreamTestFixture.Video(1), Audio(7, 0x05, 0));
        using var input = new StrObservedStream(data) { HeadersOnly = true, MaximumRead = 3 };

        var error = Assert.Throws<NotSupportedException>(
            () => new StrPcmCursor(input, TestContext.Current.CancellationToken));

        Assert.Equal("STR soundtrack changes sample rate between sectors.", error.Message);
        Assert.InRange(input.MaximumRequest, 1, 8);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Cancellation or I/O failure during reading or seek replay prevents use until a successful seek.</summary>
    /// <param name="seek">Whether interruption occurs during predictive seek replay.</param>
    /// <param name="ioFailure">Whether the source throws instead of canceling after a short read.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InterruptedWorkRequiresSeekAndRecoversExactHistory(bool seek, bool ioFailure)
    {
        var token = TestContext.Current.CancellationToken;
        var data = HistoryVideo();
        var expected = Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var cursor = new StrPcmCursor(input, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sourceFailure = new IOException("Synthetic XA cursor read failure.");
        long bytesAtInterruption = -1;
        input.AfterRead = () =>
        {
            // Interrupt after several short reads have entered the first audio payload.
            if (input.Position <= SectorBytes + 40 || bytesAtInterruption >= 0)
            {
                return;
            }
            bytesAtInterruption = input.BytesRead;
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
            var failure = Assert.ThrowsAny<OperationCanceledException>(operation);
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }

        Assert.True(bytesAtInterruption > 0);
        Assert.Equal(bytesAtInterruption, input.BytesRead);
        input.AfterRead = null;
        Assert.Throws<InvalidOperationException>(() => cursor.Read(new float[2], token));
        Assert.Equal(bytesAtInterruption, input.BytesRead);
        cursor.Seek(2051, token);
        var samples = new float[10];
        var read = cursor.Read(samples, token);
        Assert.Equal(2051L, read.StartFrame);
        Assert.Equal(5, read.FrameCount);
        AssertSamples(expected.Samples, samples, 2051, cursor.Channels);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Pre-canceled requests and invalid arguments neither read the source nor poison valid buffered PCM.</summary>
    [Fact]
    public void PreCancellationAndInvalidArgumentsLeaveCursorUsable()
    {
        var token = TestContext.Current.CancellationToken;
        var data = HistoryVideo();
        var expected = Reference(data);
        using var input = new StrObservedStream(data);
        var cursor = new StrPcmCursor(input, token);
        cursor.Read(new float[6], token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.Cancel();
        var before = input.BytesRead;

        var canceledRead = Assert.ThrowsAny<OperationCanceledException>(() => cursor.Read(new float[2], cancellation.Token));
        var canceledSeek = Assert.ThrowsAny<OperationCanceledException>(() => cursor.Seek(2051, cancellation.Token));
        Assert.Equal(cancellation.Token, canceledRead.CancellationToken);
        Assert.Equal(cancellation.Token, canceledSeek.CancellationToken);
        Assert.ThrowsAny<ArgumentException>(() => cursor.Read(new float[1], token));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Seek(-1, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => cursor.Seek(cursor.FrameCount + 1, token));
        Assert.Equal(before, input.BytesRead);
        Assert.Equal(3L, cursor.FramePosition);

        var samples = new float[4];
        var read = cursor.Read(samples, token);
        Assert.Equal(3L, read.StartFrame);
        AssertSamples(expected.Samples, samples, 3, cursor.Channels);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Interrupted admission stops at the canceling read and preserves the caller's stream ownership.</summary>
    [Fact]
    public void AdmissionCancellationPreservesBorrowedInput()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(HistoryVideo()) { MaximumRead = 3 };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        input.AfterRead = cancellation.Cancel;

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => new StrPcmCursor(input, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(3L, input.BytesRead);
        Assert.False(input.WasDisposed);
        input.AfterRead = null;
        var recovered = new StrPcmCursor(input, token);
        Assert.Equal(1, recovered.Read(new float[2], token).FrameCount);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Frame-based alignment supports audio extents beyond an addressable PCM array without allocating one.</summary>
    /// <param name="audioFrames">Known complete audio extent.</param>
    /// <param name="expectedAudioFrame">Requested frame after clamping to that extent.</param>
    [Theory]
    [InlineData(20_000_000_000L, 13_608_000_000L)]
    [InlineData(3_000_000_000L, 3_000_000_000L)]
    public void AlignmentUsesLongAudioFrameCounts(long audioFrames, long expectedAudioFrame)
    {
        var aligned = StrMediaSourceSeekAlignment.AlignFrames(TimeSpan.FromHours(100), 15d,
            100_000_000L, 37800, audioFrames);

        Assert.Equal(5_400_000L, aligned.FrameIndex);
        Assert.Equal(TimeSpan.FromHours(100), aligned.ActualPosition);
        Assert.Equal(expectedAudioFrame, aligned.AudioFrame);
    }

    /// <summary>Creates nonzero predictor history followed by a zero-input sector of the played channel, the later
    /// sectors switching between mono and stereo at the first sector's rate, and a last sector of a higher channel at
    /// the other rate, which is not played.</summary>
    /// <param name="coding">The first sector's coding.</param>
    /// <returns>
    ///     Three video sectors interleaved with three valid XA sectors of channel 2, then one of channel 7.
    /// </returns>
    private static byte[] HistoryVideo(byte coding = 0x01)
    {
        var laterCoding = (byte)(coding ^ 0x01);
        return StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), Audio(2, coding, 0x21),
            StrStreamTestFixture.Video(1), Audio(2, laterCoding, 0),
            StrStreamTestFixture.Video(2), Audio(2, laterCoding, 0x43), Audio(7, (byte)(coding ^ 0x04), 0x65));
    }

    /// <summary>Encodes filter-one XA sound groups so restarting prediction changes the next sector's PCM.</summary>
    /// <param name="channel">XA channel byte, independent of stereo sound units.</param>
    /// <param name="coding">Duplicated XA coding byte.</param>
    /// <param name="packedSamples">Two four-bit residual samples packed into each byte.</param>
    /// <returns>One normalized XA sector with valid duplicated subheaders.</returns>
    private static byte[] Audio(byte channel, byte coding, byte packedSamples)
    {
        var sector = new byte[SectorBytes];
        sector[0] = 1;
        sector[1] = channel;
        sector[2] = 0x64;
        sector[3] = coding;
        sector.AsSpan(0, 4).CopyTo(sector.AsSpan(4));
        for (var group = 0; group < 18; group++)
        {
            var offset = 8 + group * 128;
            sector.AsSpan(offset, 16).Fill(0x14);
            sector.AsSpan(offset + 16, 112).Fill(packedSamples);
        }
        return sector;
    }

    /// <summary>Uses the channel decoder over the lowest channel's sectors as an independent oracle.</summary>
    /// <param name="data">Complete normalized STR sectors, including video if present.</param>
    /// <returns>Its PCM16 and the soundtrack's format.</returns>
    private static (short[] Samples, int SampleRate, int Channels) Reference(byte[] data)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(data, writable: false);
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: token);
        var sectors = reader.ExtractAudioSectors(token);
        var lowest = Enumerable.Range(0, sectors.Length / SectorBytes).Min(index => sectors[index * SectorBytes + 1]);
        return XaDecoder.DecodeToSamples(sectors, lowest)
            ?? throw new InvalidOperationException("The synthetic XA compatibility fixture is invalid.");
    }

    /// <summary>Compares every interleaved float sample to the legacy PCM16 normalization.</summary>
    /// <param name="expected">Aggregate legacy PCM16.</param>
    /// <param name="actual">Bounded cursor output.</param>
    /// <param name="startFrame">First complete PCM frame represented by the output.</param>
    /// <param name="channels">Interleaved channel count.</param>
    private static void AssertSamples(short[] expected, ReadOnlySpan<float> actual, long startFrame, int channels)
    {
        var offset = checked((int)(startFrame * channels));
        for (var sample = 0; sample < actual.Length; sample++)
        {
            Assert.Equal(expected[offset + sample] / 32768f, actual[sample]);
        }
    }
}
