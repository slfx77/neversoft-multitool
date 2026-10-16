// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks original packet clocks and validated AU byte boundaries without inventing their presentation relationship.</summary>
public sealed class PsmfTimingTests
{
    /// <summary>Original payload lengths in the fragmented packet fixture.</summary>
    private static readonly int[] FragmentPayloadLengths = [1, 4, 24, 43];

    /// <summary>Expected packet and completed-AU callback order.</summary>
    private static readonly string[] FragmentEventOrder =
        ["packet", "packet", "packet", "unit-0", "packet", "unit-1", "unit-2"];

    /// <summary>Original unsigned 33-bit PTS values survive independently authored MPEG fields and short source reads.</summary>
    /// <param name="timestamp">The literal original source-clock value.</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(85820L)]
    [InlineData(4294967296L)]
    [InlineData(8589934591L)]
    public void PreservesUnsignedPtsAndOriginalPacketCoordinates(long timestamp)
    {
        var packet = PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(), flags: 2,
            fields: PsmfTimingTestData.Timestamp(timestamp, 2));
        using var input = new PsmfGeneratedInput(packet, 1, maximumRead: 3);
        var packets = new List<PsmfAudioPacketTiming>();
        var units = new List<PsmfAudioAccessUnit>();

        var result = PsmfAudioExtractor.ReadTiming(input, packets.Add, units.Add,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.FrameCount);
        var observed = Assert.Single(packets);
        Assert.Equal((byte)0, observed.PrivateStreamId);
        Assert.Equal(16, observed.SourcePesOffset);
        Assert.Equal(0, observed.ElementaryOffset);
        Assert.Equal(24, observed.PayloadLength);
        Assert.Equal((byte)2, observed.PtsDtsFlags);
        Assert.Equal(timestamp, observed.PresentationTimestamp90Khz);
        Assert.Null(observed.DecodeTimestamp90Khz);
        Assert.False(observed.HasMalformedTimestamp);
        Assert.Equal(new PsmfAudioAccessUnit(0, 0, 0, 24), Assert.Single(units));
        Assert.False(input.Closed);
    }

    /// <summary>PTS and DTS remain independent values, including the full unsigned clock domain.</summary>
    [Fact]
    public void PreservesIndependentPtsAndDts()
    {
        var fields = PsmfTimingTestData.Timestamp(8589934591, 3)
            .Concat(PsmfTimingTestData.Timestamp(0, 1)).ToArray();
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(),
            flags: 3, fields: fields), 1);
        var packets = new List<PsmfAudioPacketTiming>();

        PsmfAudioExtractor.ReadTiming(input, packets.Add, static _ => { }, TestContext.Current.CancellationToken);

        var observed = Assert.Single(packets);
        Assert.Equal(8589934591L, observed.PresentationTimestamp90Khz);
        Assert.Equal(0, observed.DecodeTimestamp90Khz);
        Assert.False(observed.HasMalformedTimestamp);
    }

    /// <summary>Malformed timing is reported without changing legacy framing acceptance or fabricating an invalid clock.</summary>
    /// <param name="variant">The independently damaged prefix, marker or field extent.</param>
    [Theory]
    [InlineData("prefix")]
    [InlineData("marker-0")]
    [InlineData("marker-2")]
    [InlineData("marker-4")]
    [InlineData("missing")]
    [InlineData("short")]
    [InlineData("bad-dts")]
    [InlineData("short-dts")]
    [InlineData("bad-pts-valid-dts")]
    public void InvalidClockFieldsRemainExplicitWhileLegacyProbeStillAcceptsTheFrames(string variant)
    {
        byte flags = 2;
        var fields = PsmfTimingTestData.Timestamp(90000, 2);
        long? expectedPts = null;
        long? expectedDts = null;
        switch (variant)
        {
            case "prefix": fields[0] = 0x31; break;
            case "marker-0": fields[0] &= 0xFE; break;
            case "marker-2": fields[2] &= 0xFE; break;
            case "marker-4": fields[4] &= 0xFE; break;
            case "missing": fields = []; break;
            case "short": fields = fields[..4]; break;
            case "bad-dts":
            case "short-dts":
                flags = 3;
                fields = PsmfTimingTestData.Timestamp(90000, 3)
                    .Concat(PsmfTimingTestData.Timestamp(85820, 1)).ToArray();
                if (variant == "bad-dts")
                {
                    fields[9] &= 0xFE;
                }
                else
                {
                    fields = fields[..9];
                }
                expectedPts = 90000;
                break;
            case "bad-pts-valid-dts":
                flags = 3;
                fields = PsmfTimingTestData.Timestamp(90000, 3)
                    .Concat(PsmfTimingTestData.Timestamp(85820, 1)).ToArray();
                fields[0] &= 0xFE;
                expectedDts = 85820;
                break;
            default: throw new ArgumentException("Unknown fixture variant.", nameof(variant));
        }
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(),
            flags: flags, fields: fields), 1);
        var packets = new List<PsmfAudioPacketTiming>();
        var legacy = PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken);

        var actual = PsmfAudioExtractor.ReadTiming(input, packets.Add, static _ => { },
            TestContext.Current.CancellationToken);

        Assert.Equal(legacy, actual);
        var observed = Assert.Single(packets);
        Assert.True(observed.HasMalformedTimestamp);
        Assert.Equal(expectedPts, observed.PresentationTimestamp90Khz);
        Assert.Equal(expectedDts, observed.DecodeTimestamp90Khz);
        Assert.Equal(flags, observed.PtsDtsFlags);
        Assert.False(input.Closed);
    }

    /// <summary>Absent fields differ from reserved flags, and uninterpreted optional bytes do not become clocks.</summary>
    /// <param name="flags">Absent or reserved original timestamp flags.</param>
    /// <param name="malformed">Whether those flags declare an invalid clock representation.</param>
    [Theory]
    [InlineData((byte)0, false)]
    [InlineData((byte)1, true)]
    public void MissingAndReservedTimestampFlagsStayDistinct(byte flags, bool malformed)
    {
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(),
            flags: flags, fields: [0xFF, 0xFF, 0xFF]), 1);
        var packets = new List<PsmfAudioPacketTiming>();

        PsmfAudioExtractor.ReadTiming(input, packets.Add, static _ => { }, TestContext.Current.CancellationToken);

        var observed = Assert.Single(packets);
        Assert.Equal(flags, observed.PtsDtsFlags);
        Assert.Equal(malformed, observed.HasMalformedTimestamp);
        Assert.Null(observed.PresentationTimestamp90Khz);
        Assert.Null(observed.DecodeTimestamp90Khz);
    }

    /// <summary>The original private header is retained exactly, including the longer B0–BF channel grammar.</summary>
    /// <param name="channel">The exact private-channel byte.</param>
    /// <param name="header">Literal packed big-endian private bytes.</param>
    /// <param name="length">Their independently expected extent.</param>
    [Theory]
    [InlineData((byte)0x03, 0x0012ABCDu, 3)]
    [InlineData((byte)0xB3, 0x89ABCDEFu, 4)]
    public void PreservesAllPrivateHeaderBytes(byte channel, uint header, int length)
    {
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(),
            channel, privateHeader: header), 1);
        var packets = new List<PsmfAudioPacketTiming>();
        var units = new List<PsmfAudioAccessUnit>();

        var result = PsmfAudioExtractor.ReadTiming(input, packets.Add, units.Add,
            TestContext.Current.CancellationToken);

        var observed = Assert.Single(packets);
        Assert.Equal(channel, observed.PrivateStreamId);
        Assert.Equal(header, observed.PrivateHeader);
        Assert.Equal(length, observed.PrivateHeaderLength);
        Assert.Equal(channel, result.PrivateStreamId);
        Assert.Equal(channel, Assert.Single(units).PrivateStreamId);
    }

    /// <summary>Completed AU coordinates survive split sync/header bytes, leading packet continuations and multiple units in one payload.</summary>
    /// <param name="maximumRead">An unrelated physical read boundary.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(997)]
    public void FragmentedUnitsRetainIndependentPacketAndFrameCoordinates(int maximumRead)
    {
        var elementary = Enumerable.Range(0, 3).SelectMany(static _ => PsmfTimingTestData.Frame()).ToArray();
        var first = PsmfTimingTestData.Packet(elementary.AsSpan(0, 1), flags: 2,
            fields: PsmfTimingTestData.Timestamp(85820, 2));
        var second = PsmfTimingTestData.Packet(elementary.AsSpan(1, 4));
        var third = PsmfTimingTestData.Packet(elementary.AsSpan(5, 24), flags: 2,
            fields: PsmfTimingTestData.Timestamp(90000, 2));
        var fourth = PsmfTimingTestData.Packet(elementary.AsSpan(29));
        var bytes = first.Concat(second).Concat(third).Concat(fourth).ToArray();
        using var input = new PsmfGeneratedInput([], 0, bytes, maximumRead);
        var packets = new List<PsmfAudioPacketTiming>();
        var units = new List<PsmfAudioAccessUnit>();
        var sequence = new List<string>();

        var result = PsmfAudioExtractor.ReadTiming(input,
            packet => { packets.Add(packet); sequence.Add("packet"); },
            unit => { units.Add(unit); sequence.Add($"unit-{unit.FrameOrdinal}"); },
            TestContext.Current.CancellationToken);

        Assert.Equal(3, result.FrameCount);
        Assert.Equal(new long[] { 16, 16 + first.Length, 16 + first.Length + second.Length,
            16 + first.Length + second.Length + third.Length }, packets.Select(static item => item.SourcePesOffset));
        Assert.Equal(new long[] { 0, 1, 5, 29 }, packets.Select(static item => item.ElementaryOffset));
        Assert.Equal(FragmentPayloadLengths, packets.Select(static item => item.PayloadLength));
        Assert.Equal(new long?[] { 85820, null, 90000, null },
            packets.Select(static item => item.PresentationTimestamp90Khz));
        Assert.Equal(new[] { new PsmfAudioAccessUnit(0, 0, 0, 24), new PsmfAudioAccessUnit(0, 1, 24, 24),
            new PsmfAudioAccessUnit(0, 2, 48, 24) }, units);
        Assert.Equal(FragmentEventOrder, sequence);
        Assert.False(input.Closed);
    }

    /// <summary>Packet observations retain unknown private channels without promoting their bytes to an ATRAC access unit.</summary>
    [Fact]
    public void ObservesAnUnselectedUnknownPrivateChannelWithoutInventingItsFrames()
    {
        var bytes = PsmfTimingTestData.Packet([0x55, 0x66, 0x77], 0x44)
            .Concat(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(), 0x03)).ToArray();
        using var input = new PsmfGeneratedInput([], 0, bytes);
        var packets = new List<PsmfAudioPacketTiming>();
        var units = new List<PsmfAudioAccessUnit>();

        var result = PsmfAudioExtractor.ReadTiming(input, packets.Add, units.Add,
            TestContext.Current.CancellationToken);

        Assert.Equal((byte)0x03, result.PrivateStreamId);
        Assert.Equal(new byte[] { 0x44, 0x03 }, packets.Select(static item => item.PrivateStreamId));
        Assert.All(packets, static item => Assert.Equal(0, item.ElementaryOffset));
        Assert.Equal((byte)0x03, Assert.Single(units).PrivateStreamId);
    }

    /// <summary>A later incomplete unit invalidates the walk while leaving earlier observations explicitly provisional and the source open.</summary>
    [Fact]
    public void LaterFormatFailureDoesNotEraseProvisionalObservationsOrDisposeTheBorrowedSource()
    {
        var payload = PsmfTimingTestData.Frame().Concat(new byte[] { 0x0F, 0xD0, 0x28 }).ToArray();
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(payload), 1);
        var packets = new List<PsmfAudioPacketTiming>();
        var units = new List<PsmfAudioAccessUnit>();

        Assert.Throws<InvalidDataException>(() => PsmfAudioExtractor.ReadTiming(input, packets.Add, units.Add,
            TestContext.Current.CancellationToken));

        Assert.Single(packets);
        Assert.Equal(new PsmfAudioAccessUnit(0, 0, 0, 24), Assert.Single(units));
        Assert.False(input.Closed);
        Assert.True(input.CanRead);
    }

    /// <summary>Original observer failures propagate unchanged from either event kind and never close borrowed inputs.</summary>
    /// <param name="failAtUnit">Whether the exception originates after one complete AU rather than at packet observation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObserverExceptionIdentityIsPreserved(bool failAtUnit)
    {
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame()), 1);
        var failure = new IOException("Authored observer failure.");

        var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.ReadTiming(input,
            _ => { if (!failAtUnit) { throw failure; } },
            _ => { if (failAtUnit) { throw failure; } }, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation before reading or during the packet callback preserves the caller token and stops AU publication.</summary>
    /// <param name="beforeRead">Whether cancellation precedes input admission.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationPreservesTokenAndBorrowedOwnership(bool beforeRead)
    {
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame()), 1);
        using var cancellation = new CancellationTokenSource();
        var packetCount = 0;
        var unitCount = 0;
        if (beforeRead)
        {
            cancellation.Cancel();
        }

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => PsmfAudioExtractor.ReadTiming(input,
            _ => { packetCount++; cancellation.Cancel(); }, _ => unitCount++, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(beforeRead ? 0 : 1, packetCount);
        Assert.Equal(0, unitCount);
        if (beforeRead)
        {
            Assert.Equal(0, input.BytesRead);
        }
        Assert.False(input.Closed);
    }

    /// <summary>An original source I/O error remains distinguishable from format rejection and leaves retirement to its caller.</summary>
    [Fact]
    public void ReadExceptionIdentityIsPreserved()
    {
        var failure = new IOException("Authored input failure.");
        using var input = new AudioRetirementTestStream(PsmfTestBuilder.Create(1, 24)) { ReadFailure = failure };

        var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.ReadTiming(input,
            static _ => { }, static _ => { }, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(input.Closed);
    }

    /// <summary>Observers are validated before any original source bytes are consumed.</summary>
    /// <param name="missingPacketObserver">Which mandatory observer is absent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingObserverRejectsBeforeTheWalk(bool missingPacketObserver)
    {
        using var input = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame()), 1);
        Action<PsmfAudioPacketTiming> packet = static _ => { };
        Action<PsmfAudioAccessUnit> unit = static _ => { };

        Assert.Throws<ArgumentNullException>(() => PsmfAudioExtractor.ReadTiming(input,
            missingPacketObserver ? null! : packet, missingPacketObserver ? unit : null!,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, input.BytesRead);
        Assert.False(input.Closed);
    }

    /// <summary>A generated soundtrack streams event counters with bounded parser storage instead of retaining every packet or AU.</summary>
    [Fact]
    public void GeneratedTimingWalkKeepsDurationIndependentStorage()
    {
        const int count = 32768;
        var packet = PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(568));
        using var input = new PsmfGeneratedInput(packet, count);
        var packets = 0;
        var units = 0;
        long lastPacketOffset = -1;
        long lastUnitOffset = -1;
        var lastOrdinal = -1;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var result = PsmfAudioExtractor.ReadTiming(input,
            value => { packets++; lastPacketOffset = value.SourcePesOffset; },
            value => { units++; lastUnitOffset = value.ElementaryOffset; lastOrdinal = value.FrameOrdinal; },
            TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(input.Length > 16L * 1024 * 1024);
        Assert.Equal(count, result.FrameCount);
        Assert.Equal(count, packets);
        Assert.Equal(count, units);
        Assert.Equal(16L + (long)(count - 1) * packet.Length, lastPacketOffset);
        Assert.Equal((long)(count - 1) * 568, lastUnitOffset);
        Assert.Equal(count - 1, lastOrdinal);
        Assert.True(allocated < 4L * 1024 * 1024, $"The timing walk allocated {allocated:N0} bytes.");
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }
}
