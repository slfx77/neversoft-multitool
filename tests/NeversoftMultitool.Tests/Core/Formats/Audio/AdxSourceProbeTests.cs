// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks source-based ADX metadata against independent headers, legacy byte admission and actual cursor retirement.</summary>
public sealed class AdxSourceProbeTests
{
    private static readonly string[] InvalidFields = ["magic", "encoding", "bits", "block", "channels", "rate-zero",
        "rate-negative", "samples-zero", "samples-negative", "offset-inside", "offset-beyond"];

    /// <summary>Seekable metadata reads exactly one header; forward input retains the existing complete bounded snapshot before returning the same duration.</summary>
    /// <param name="seekable">Whether the original cursor exposes its captured remaining extent directly.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FragmentedSourceKeepsKnownTimelineWithoutReadBytes(bool seekable)
    {
        var data = CreateAdx(samples: 33, channels: 2, dataOffset: 36, tail: 65_579);
        using var cursor = new BinkProbeTestStream(data, data.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("timeline.adx", () => cursor);

        var result = AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(AdxDecoder.Probe(data), result);
        Assert.Equal(44_100, result.SampleRate);
        Assert.Equal(2, result.Channels);
        Assert.Equal(33, result.TotalSamples);
        Assert.Equal(33d / 44_100, result.DurationSeconds);
        Assert.Equal(seekable ? 18 : data.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, seekable ? 18 : 64 * 1024);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Every physically short header or declared mono frame keeps the existing null timeline result.</summary>
    [Fact]
    public void AllTruncatedHeaderAndFrameExtentsRetainLegacyDecline()
    {
        var complete = CreateAdx();
        for (var length = 0; length < complete.Length; length++)
        {
            var bytes = complete[..length];
            using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2);
            using var source = new WavePassThroughTestSource("truncated.adx", () => cursor);

            Assert.Null(AdxDecoder.Probe(bytes));
            Assert.Null(AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
            Assert.Equal(length < 18 ? 0 : 18, cursor.BytesRead);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
    }

    /// <summary>All original header rejection fields remain ordinary codec declines, including signed rate and sample-count casts.</summary>
    [Fact]
    public void MalformedHeaderFieldsKeepByteProbeAdmission()
    {
        foreach (var field in InvalidFields)
        {
            var bytes = CreateAdx();
            switch (field)
            {
                case "magic": bytes[0] = 0; break;
                case "encoding": bytes[4] = 2; break;
                case "bits": bytes[6] = 8; break;
                case "block": bytes[5] = 2; break;
                case "channels": bytes[7] = 0; break;
                case "rate-zero": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 0); break;
                case "rate-negative": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 0x80000000); break;
                case "samples-zero": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 0); break;
                case "samples-negative": BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 0x80000000); break;
                case "offset-inside": BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 0); break;
                case "offset-beyond": BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 40); break;
                default: throw new InvalidOperationException("Unexpected authored ADX field.");
            }
            using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3);
            using var source = new WavePassThroughTestSource("malformed.adx", () => cursor);

            Assert.Null(AdxDecoder.Probe(bytes));
            Assert.Null(AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
            Assert.Equal(18, cursor.BytesRead);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.False(source.Disposed);
        }
    }

    /// <summary>The opened seekable cursor's incoming position is the metadata origin, without reading its prefix or payload tail.</summary>
    [Fact]
    public void PositionedSourceUsesItsCapturedRemainingRange()
    {
        var data = CreateAdx();
        var positioned = new byte[data.Length + 7];
        data.CopyTo(positioned, 7);
        using var cursor = new BinkProbeTestStream(positioned, positioned.Length, maximumRead: 2) { Position = 7 };
        using var source = new WavePassThroughTestSource("positioned.adx", () => cursor);

        Assert.Equal(AdxDecoder.Probe(data), AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Equal(18, cursor.BytesRead);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The source API retains the former maximum array-representable extent without allocating a sparse payload.</summary>
    /// <param name="oversized">Whether the captured extent exceeds the runtime byte-array envelope by one byte.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SparseExtentKeepsArrayAdmissionAndBoundedHeaderReads(bool oversized)
    {
        var bytes = CreateAdx();
        var length = (long)Array.MaxLength + (oversized ? 1 : 0);
        using var cursor = new BinkProbeTestStream(bytes, length, maximumRead: 2);
        using var source = new WavePassThroughTestSource("sparse.adx", () => cursor);
        if (oversized)
        {
            Assert.Throws<IOException>(() => AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Equal(AdxDecoder.Probe(bytes), AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        }

        Assert.Equal(oversized ? 0 : 18, cursor.BytesRead);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A reported readable extent cannot hide actual EOF during the required header read as an ordinary format decline.</summary>
    [Fact]
    public void ActualHeaderEofRemainsInputFailure()
    {
        var bytes = CreateAdx();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, actualLength: 11, maximumRead: 3);
        using var source = new WavePassThroughTestSource("short-cursor.adx", () => cursor);

        Assert.Throws<EndOfStreamException>(() => AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Equal(11, cursor.BytesRead);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>Original source errors remain exact; an independent failed close remains a retained prerequisite for explicit retry.</summary>
    /// <param name="failClose">Whether the original cursor also refuses its first retirement attempt.</param>
    /// <returns>Completion after the same failed input is explicitly retired when necessary.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalReadFailureAndIndependentCleanupRemainObservable(bool failClose)
    {
        var expected = new IOException("Original ADX header read failed.");
        var cleanup = new IOException("Original ADX cursor close failed.");
        using var cursor = new AudioRetirementTestStream(CreateAdx())
        {
            ReadFailure = expected,
            CloseFailure = cleanup,
            CloseFailuresRemaining = failClose ? 1 : 0
        };
        using var source = new WavePassThroughTestSource("read-failure.adx", () => cursor);

        var actual = Assert.Throws<IOException>(() => AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        Assert.Same(expected, actual);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(!failClose, cursor.Closed);
        Assert.False(source.Disposed);
        if (failClose)
        {
            Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
            var retirement = AudioSourceInput.GetRetirement(actual);
            Assert.NotNull(retirement);
            Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
            await RetireAsync(retirement);
            Assert.Equal(2, cursor.DisposeAttempts);
            Assert.True(cursor.Closed);
        }
        else
        {
            Assert.Null(AudioSourceInput.GetRetirement(actual));
        }
    }

    /// <summary>A close failure after successful metadata retains the completed nullable result and prevents ordinary return until explicit cleanup.</summary>
    /// <returns>Completion after the exact close failure and one explicit retained-input retry.</returns>
    [Fact]
    public async Task SuccessfulMetadataCannotHideFailedCursorRetirement()
    {
        var bytes = CreateAdx();
        var cleanup = new IOException("ADX metadata cursor refused retirement.");
        using var cursor = new AudioRetirementTestStream(bytes) { CloseFailure = cleanup, CloseFailuresRemaining = 1 };
        using var source = new WavePassThroughTestSource("close-failure.adx", () => cursor);

        var actual = Assert.Throws<IOException>(() => AdxDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(cleanup, actual);
        Assert.Equal(AdxDecoder.Probe(bytes), Assert.IsType<AdxDecoder.AdxProbeResult>(actual.Data["AudioSourceInput.OperationResult"]));
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await RetireAsync(retirement);
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation at the first fragmented read preserves the caller's token for direct headers and necessary forward capture.</summary>
    /// <param name="seekable">Whether cancellation interrupts direct metadata or the existing seekable snapshot.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadCancellationKeepsOriginalTokenAndClosesCursor(bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = CreateAdx(tail: 65_579);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        cursor.AfterRead = _ => cancellation.Cancel();
        using var source = new WavePassThroughTestSource("canceled.adx", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => AdxDecoder.ProbeSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(3, cursor.BytesRead);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>A pre-canceled request never opens or materializes the original source.</summary>
    /// <returns>Completion after cancellation is established without synchronous cancellation dispatch from an async method.</returns>
    [Fact]
    public async Task PreCanceledRequestDoesNotOpenSource()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        using var source = new WavePassThroughTestSource("never-opened.adx", () =>
            throw new InvalidOperationException("Canceled ADX metadata must not open a cursor."));

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => AdxDecoder.ProbeSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Writes independent big-endian ADX header fields, complete declared blocks and optional ignored padding/tail.</summary>
    /// <param name="samples">Positive declared mono timeline count, including partial final blocks.</param>
    /// <param name="channels">The authored number of interleaved channels.</param>
    /// <param name="dataOffset">The first block coordinate, at or after the 18-byte header.</param>
    /// <param name="tail">Ignored bytes after the last declared complete block.</param>
    /// <returns>A small complete encoded fixture without invoking the production parser or decoder.</returns>
    private static byte[] CreateAdx(int samples = 32, byte channels = 1, int dataOffset = 18, int tail = 0)
    {
        var blocks = (samples + 31) / 32;
        var bytes = new byte[dataOffset + blocks * channels * 18 + tail];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), checked((ushort)(dataOffset - 4)));
        bytes[4] = 3;
        bytes[5] = 18;
        bytes[6] = 4;
        bytes[7] = channels;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 44_100);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), checked((uint)samples));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), ushort.MaxValue);
        return bytes;
    }

    /// <summary>Consumes one fresh disposal attempt from an already projected original-input retry owner.</summary>
    /// <param name="owner">The existing owner captured from a completed probe failure.</param>
    /// <returns>The exact retirement attempt, with no source reopening or probe repetition.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
