// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete DSP source metadata, bounded reads and source ownership without creating decoded PCM.</summary>
public sealed class WiiDspSourceProbeTests
{
    /// <summary>Literal loop, rate and sample metadata survives short reads and a positioned or forward-only source.</summary>
    /// <param name="shape">Zero selects forward-only; one selects seekable; two starts within a seekable carrier.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MetadataMatchesLiteralAndByteProbeAcrossCursorShapes(int shape)
    {
        var bytes = WiiDspStreamingFixture.BuildTransitions(out _);
        var unchanged = bytes.ToArray();
        var initialPosition = shape == 2 ? 17 : 0;
        var carrier = new byte[initialPosition + bytes.Length];
        bytes.CopyTo(carrier, initialPosition);
        using var cursor = new BinkProbeTestStream(carrier, carrier.Length, maximumRead: 7, seekable: shape != 0);
        if (initialPosition != 0)
        {
            cursor.Position = initialPosition;
        }
        using var source = new WavePassThroughTestSource("original", () => cursor);
        var expected = new WiiDspAudioProbeResult(31, 32000, true, 31d / 32000);

        var actual = WiiDspAudio.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        Assert.Equal(expected, WiiDspAudio.Probe(bytes, TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 4096);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(unchanged, bytes);
    }

    /// <summary>Complete-source admission rejects malformed headers, final frames and exact-EOF violations just like the byte API.</summary>
    /// <param name="fault">The independently corrupted part of the literal DSP fixture.</param>
    /// <param name="seekable">Whether the original extent is available before payload reads.</param>
    [Theory]
    [InlineData("short-header", false)]
    [InlineData("short-header", true)]
    [InlineData("truncated-payload", false)]
    [InlineData("truncated-payload", true)]
    [InlineData("trailing-byte", false)]
    [InlineData("trailing-byte", true)]
    [InlineData("last-predictor", false)]
    [InlineData("last-predictor", true)]
    [InlineData("initial-predictor", false)]
    [InlineData("initial-predictor", true)]
    [InlineData("nibble-count", false)]
    [InlineData("nibble-count", true)]
    public void MalformedContentRetainsByteProbeRejection(string fault, bool seekable)
    {
        var bytes = WiiDspStreamingFixture.BuildTransitions(out _);
        switch (fault)
        {
            case "short-header":
                bytes = bytes[..95];
                break;
            case "truncated-payload":
                bytes = bytes[..^1];
                break;
            case "trailing-byte":
                Array.Resize(ref bytes, bytes.Length + 1);
                break;
            case "last-predictor":
                bytes[^8] = 0x80;
                break;
            case "initial-predictor":
                bytes[0x3f] ^= 1;
                break;
            default:
                bytes[7] ^= 1;
                break;
        }
        Assert.Null(WiiDspAudio.Probe(bytes, TestContext.Current.CancellationToken));
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("malformed", () => cursor);

        Assert.Null(WiiDspAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequested, 1, 4096);
    }

    /// <summary>The forward-only exact-EOF read preserves original access failures even when their types normally mean malformed content.</summary>
    /// <param name="kind">The original source exception type raised after all declared bytes have been read.</param>
    [Theory]
    [InlineData("io")]
    [InlineData("invalid-data")]
    [InlineData("end-of-stream")]
    public void OriginalEofReadFailureRetainsExactIdentity(string kind)
    {
        var bytes = WiiDspStreamingFixture.BuildTransitions(out _);
        Exception expected = kind switch
        {
            "invalid-data" => new InvalidDataException("Original DSP EOF read failed."),
            "end-of-stream" => new EndOfStreamException("Original DSP EOF read failed."),
            _ => new IOException("Original DSP EOF read failed.")
        };
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 5, seekable: false)
        {
            ReadFailure = expected,
            FailAfterBytes = bytes.Length
        };
        using var source = new WavePassThroughTestSource("read-failure", () => cursor);

        var actual = Assert.Throws(expected.GetType(), () =>
            WiiDspAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.True(cursor.ReadFailureRaised);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation before opening or during a bounded read keeps the original token and cursor ownership.</summary>
    /// <param name="beforeOpen">Whether admission starts with an already canceled request.</param>
    /// <param name="seekable">Whether the original cursor exposes length and positioning.</param>
    /// <returns>Completion after the asynchronous cancellation callback has settled.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CancellationPreservesTokenAndBorrowedSource(bool beforeOpen, bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task cancellationTask = Task.CompletedTask;
        var bytes = WiiDspStreamingFixture.BuildTransitions(out _);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 7, seekable: seekable)
        {
            AfterRead = _ => cancellationTask = cancellation.CancelAsync()
        };
        using var source = new WavePassThroughTestSource("canceled", () => cursor);
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        var actual = Assert.Throws<OperationCanceledException>(() =>
            WiiDspAudio.ProbeSource(source, cancellation.Token));
        await cancellationTask;

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.Equal(beforeOpen ? 0 : 1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Completed or rejected metadata cannot hide a failed cursor close, whose cached owner can be retried once.</summary>
    /// <param name="valid">Whether complete DSP metadata exists before retirement fails.</param>
    /// <returns>Completion after explicit retirement retry without closing the borrowed asset.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetirementFailureRetainsVerdictAndRetryableOwner(bool valid)
    {
        var bytes = WiiDspStreamingFixture.BuildTransitions(out _);
        if (!valid)
        {
            bytes[0x3f] ^= 1;
        }
        var expected = new IOException("Original DSP cursor cannot close yet.");
        using var cursor = new LatePlatformAudioTestStream(bytes, seekable: false)
        {
            CloseFailure = expected,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("retirement", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            WiiDspAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        if (valid)
        {
            Assert.Equal(new WiiDspAudioProbeResult(31, 32000, true, 31d / 32000),
                Assert.IsType<WiiDspAudioProbeResult>(actual.Data["AudioSourceInput.OperationResult"]));
        }
        else
        {
            Assert.False(actual.Data.Contains("AudioSourceInput.OperationResult"));
        }
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await retirement.DisposeAsync();
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An original malformed-type read failure remains primary over an independently failed close.</summary>
    /// <returns>Completion after retrying the retained original cursor.</returns>
    [Fact]
    public async Task SourceFailureKeepsIndependentRetirementFailureVisible()
    {
        var expected = new InvalidDataException("Original source is unreadable.");
        var cleanup = new IOException("Original cursor is still held.");
        using var cursor = new AudioRetirementTestStream([0])
        {
            ReadFailure = expected,
            CloseFailure = cleanup,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("read-and-close", () => cursor);

        var actual = Assert.Throws<InvalidDataException>(() =>
            WiiDspAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A one-MiB sparse DSP payload is completely validated without an encoded or decoded-size heap allocation.</summary>
    [Fact]
    public void WarmedSourceProbeKeepsWorkingAllocationBounded()
    {
        var token = TestContext.Current.CancellationToken;
        using (var warmCursor = new BinkProbeTestStream(WiiDspStreamingFixture.Header(14), 104, maximumRead: 4096,
                   seekable: false))
        using (var warmSource = new WavePassThroughTestSource("warm", () => warmCursor))
        {
            Assert.NotNull(WiiDspAudio.ProbeSource(warmSource, token));
        }
        const int sampleCount = 131072 * 14;
        const int encodedLength = 96 + 1024 * 1024;
        var header = WiiDspStreamingFixture.Header(sampleCount);
        using var cursor = new BinkProbeTestStream(header, encodedLength, maximumRead: 4096, seekable: false);
        using var source = new WavePassThroughTestSource("bounded", () => cursor);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var actual = WiiDspAudio.ProbeSource(source, token);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(new WiiDspAudioProbeResult(sampleCount, 32000, false, sampleCount / 32000d), actual);
        Assert.InRange(allocated, 0, 128 * 1024);
        Assert.Equal(encodedLength, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 4096);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(96, header.Length);
        Assert.Equal((uint)sampleCount, BinaryPrimitives.ReadUInt32BigEndian(header));
    }

    /// <summary>A missing source is rejected by the existing owner before any decoder work.</summary>
    [Fact]
    public void NullSourceIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => WiiDspAudio.ProbeSource(null!, TestContext.Current.CancellationToken));
    }
}
