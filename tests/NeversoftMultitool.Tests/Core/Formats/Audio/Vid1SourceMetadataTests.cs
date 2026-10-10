using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks source-based VID metadata and duration without decoding or materializing compressed audio packets.</summary>
public sealed class Vid1SourceMetadataTests
{
    private static readonly Vid1AudioExtractor.Vid1AudioProbeResult[] ExpectedTracks =
    [
        new("VID1 Vorbis", 32_000, 1, 32_000, 0, 3),
        new("VID1 Vorbis", 33_000, 2, 99_000, 1, 3),
        new("VID1 Vorbis", 34_000, 3, 0, 2, 3)
    ];

    /// <summary>A positioned seekable asset preserves every language while rejecting any compressed audio-payload read.</summary>
    [Fact]
    public void PositionedSourceSkipsCompressedPayloads()
    {
        var data = Fixture();
        const int prefix = 37;
        var carrier = new byte[prefix + data.Length];
        carrier.AsSpan(0, prefix).Fill(0xCC);
        data.CopyTo(carrier, prefix);
        using var cursor = new Vid1AudioStreamingInput(carrier, PayloadOffsets(carrier), maximumRead: 1)
        {
            Position = prefix,
            RejectPayloads = true
        };
        using var source = new WavePassThroughTestSource("positioned.vid", () => cursor);

        var probes = Vid1AudioExtractor.ProbeTracks(source, TestContext.Current.CancellationToken);

        Assert.Equal(ExpectedTracks, probes);
        Assert.Empty(cursor.TouchedPayloads);
        Assert.InRange(cursor.MaximumRequested, 1, 4096);
        Assert.True(cursor.IsDisposed);
        AssertSourceRetained(source);
        Assert.Equal(Fixture(), carrier.AsSpan(prefix).ToArray());
    }

    /// <summary>A fragmented forward-only source is copied once using bounded requests before the same metadata scan.</summary>
    [Fact]
    public void ForwardSourceUsesBoundedSnapshotAndOneCursor()
    {
        var data = Fixture();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("archived.vid", () => cursor);

        var probes = Vid1AudioExtractor.ProbeTracks(source, TestContext.Current.CancellationToken);

        Assert.Equal(ExpectedTracks, probes);
        Assert.Equal(data.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        AssertSourceRetained(source);
    }

    /// <summary>Parent duration retains the longest positive language timeline and leaves wholly unknown duration null.</summary>
    /// <param name="unknown">Whether every authored language has zero declared total samples.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DurationPreservesLongestPositiveAndUnknownParity(bool unknown)
    {
        var data = unknown ? Vid1TestBuilder.CreateMultiTrackVid1(3, totalSamplesForTrack: _ => 0) : Fixture();
        using var cursor = new Vid1AudioStreamingInput(data, PayloadOffsets(data)) { RejectPayloads = true };
        using var source = new WavePassThroughTestSource("duration.vid", () => cursor);

        var duration = AudioDurationProbe.ProbeVid(source, TestContext.Current.CancellationToken);

        Assert.Equal(unknown ? null : (double?)3, duration);
        Assert.Equal(AudioDurationProbe.Probe("VID", data), duration);
        Assert.Empty(cursor.TouchedPayloads);
        Assert.True(cursor.IsDisposed);
        AssertSourceRetained(source);
    }

    /// <summary>Malformed packet framing and unsigned metadata overflow retain byte-route empty and unknown results.</summary>
    /// <param name="overflow">Whether a declared sample count exceeds the original signed metadata representation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedMetadataRetainsEmptyAndNullParity(bool overflow)
    {
        var data = Fixture();
        if (overflow)
        {
            var metadata = data.AsSpan().IndexOf("VAUD"u8);
            Assert.True(metadata >= 0);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(metadata + 0x20), uint.MaxValue);
        }
        else
        {
            var lastPacket = data.AsSpan().LastIndexOf("AUDD"u8);
            Assert.True(lastPacket >= 0);
            data[lastPacket + 0x14] = 0xFF;
        }
        Assert.Empty(Vid1AudioExtractor.ProbeTracks(data));
        Assert.Null(AudioDurationProbe.Probe("VID", data));
        using var probeCursor = new MemoryStream(data, writable: false);
        using var probeSource = new WavePassThroughTestSource("malformed.vid", () => probeCursor);
        using var durationCursor = new MemoryStream(data, writable: false);
        using var durationSource = new WavePassThroughTestSource("malformed.vid", () => durationCursor);

        Assert.Empty(Vid1AudioExtractor.ProbeTracks(probeSource, TestContext.Current.CancellationToken));
        Assert.Null(AudioDurationProbe.ProbeVid(durationSource, TestContext.Current.CancellationToken));

        Assert.False(probeCursor.CanRead);
        Assert.False(durationCursor.CanRead);
        AssertSourceRetained(probeSource);
        AssertSourceRetained(durationSource);
    }

    /// <summary>Original source failures are never reclassified as malformed metadata or replaced during cursor cleanup.</summary>
    /// <param name="boundary">The independently failing source boundary: open, read, position or close.</param>
    [Theory]
    [InlineData("open")]
    [InlineData("read")]
    [InlineData("position")]
    [InlineData("close")]
    public void OriginalSourceFailureRetainsIdentity(string boundary)
    {
        var expected = new IOException("Original VID metadata " + boundary + " failure.");
        using var cursor = new FaultCursor(Fixture())
        {
            ReadFailure = boundary == "read" ? expected : null,
            PositionFailure = boundary == "position" ? expected : null,
            CloseFailure = boundary == "close" ? expected : null
        };
        using var source = new WavePassThroughTestSource("fault.vid",
            () => boundary == "open" ? throw expected : cursor);

        var actual = Assert.Throws<IOException>(() =>
            Vid1AudioExtractor.ProbeTracks(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(boundary == "open" ? 0 : 1, cursor.DisposeCalls);
        if (boundary is "read" or "position")
        {
            Assert.False(cursor.CanRead);
        }
        AssertSourceRetained(source);
    }

    /// <summary>Duration reporting retains an original read failure and a separate retirement diagnostic.</summary>
    [Fact]
    public void DurationReadFailureRetainsIndependentCleanup()
    {
        var expected = new IOException("Original duration read failure.");
        var cleanup = new IOException("Independent duration cursor close failure.");
        using var cursor = new FaultCursor(Fixture()) { ReadFailure = expected, CloseFailure = cleanup };
        using var source = new WavePassThroughTestSource("duration-fault.vid", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            AudioDurationProbe.ProbeVid(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Equal(1, cursor.DisposeCalls);
        AssertSourceRetained(source);
    }

    /// <summary>Pre-canceled metadata cannot open or materialize a source.</summary>
    [Fact]
    public void PrecancelledMetadataDoesNotOpenSource()
    {
        var token = new CancellationToken(true);
        using var source = new WavePassThroughTestSource("cancel.vid", () => throw new IOException("Unexpected open."));

        var actual = Assert.Throws<OperationCanceledException>(() => AudioDurationProbe.ProbeVid(source, token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during forward snapshot preparation stops consumption and retires only the original cursor.</summary>
    [Fact]
    public void ForwardMetadataCancellationStopsAndClosesCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var data = Fixture();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 3, exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 9)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("forward-cancel.vid", () => cursor);

        var actual = Assert.Throws<OperationCanceledException>(() =>
            Vid1AudioExtractor.ProbeTracks(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.InRange(cursor.BytesRead, 9, data.Length - 1);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        AssertSourceRetained(source);
    }

    /// <summary>Authors three distinct language timelines, including an unknown duration.</summary>
    /// <returns>A small complete VID container made by the existing independent test builder.</returns>
    private static byte[] Fixture() => Vid1TestBuilder.CreateMultiTrackVid1(3,
        track => 32_000 + track * 1000, track => track + 1,
        track => track switch { 0 => 32_000, 1 => 99_000, _ => 0 });

    /// <summary>Finds literal fixture packet payloads without consulting the production parser.</summary>
    /// <param name="data">The independently authored container, optionally inside a prefixed carrier.</param>
    /// <returns>The four-byte compressed packet starts to forbid during seekable metadata reads.</returns>
    private static int[] PayloadOffsets(byte[] data)
    {
        var offsets = new List<int>();
        for (var offset = 0; offset <= data.Length - 4; offset++)
        {
            if (data.AsSpan(offset, 4).SequenceEqual("AUDD"u8))
            {
                offsets.Add(offset + 0x15);
            }
        }
        return offsets.ToArray();
    }

    /// <summary>Checks one admitted cursor without treating the caller's source owner as disposable metadata state.</summary>
    /// <param name="source">The caller-owned source whose byte-array route must remain unused.</param>
    private static void AssertSourceRetained(WavePassThroughTestSource source)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Injects one exact source-boundary failure while retaining a responsible handle for a failed first close.</summary>
    /// <param name="data">The small independently authored VID input.</param>
    private sealed class FaultCursor(byte[] data) : MemoryStream(data, writable: false)
    {
        /// <summary>Gets an optional exact read exception.</summary>
        internal Exception? ReadFailure { get; init; }
        /// <summary>Gets an optional exact position-setting exception.</summary>
        internal Exception? PositionFailure { get; init; }
        /// <summary>Gets an optional first-close exception, followed by normal fixture retirement.</summary>
        internal Exception? CloseFailure { get; init; }
        /// <summary>Gets the number of attempts made while the cursor remained open.</summary>
        internal int DisposeCalls { get; private set; }
        /// <inheritdoc />
        public override long Position
        {
            get => base.Position;
            set
            {
                if (PositionFailure is { } failure)
                {
                    throw failure;
                }
                base.Position = value;
            }
        }
        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            return base.Read(buffer, offset, count);
        }
        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            return base.Read(buffer);
        }
        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing && CanRead)
            {
                DisposeCalls++;
                if (DisposeCalls == 1 && CloseFailure is { } failure)
                {
                    throw failure;
                }
            }
            base.Dispose(disposing);
        }
    }
}
