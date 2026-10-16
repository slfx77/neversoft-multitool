// SPDX-License-Identifier: 0BSD

using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks actual bounded timing walks against independently authored PSP pointers and source clocks.</summary>
/// <param name="paths">Locates the optional unchanged original PSP movie.</param>
public sealed class PsmfAudioClockTests(TestPaths paths)
{
    /// <summary>Pointer-selected AU headers may cross both PES and physical read boundaries without moving their PTS.</summary>
    /// <param name="maximumRead">An independently chosen physical source-read boundary.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(997)]
    public void FragmentedPointersSelectActualUnitsAndIgnoreUnselectedTiming(int maximumRead)
    {
        var frames = Frames(3);
        var packets = PssPlaybackTestData.Join([
            PsmfTimingTestData.Packet([0x55, 0x66], channel: 0x44, flags: 1),
            Packet(frames.AsSpan(0, 1), 85820, 0),
            Packet(frames.AsSpan(1, 26), 90000, 23),
            Packet(frames.AsSpan(27))
        ]);
        using var input = new PsmfGeneratedInput([], 0, packets, maximumRead);
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        var clock = Assert.IsType<PsmfAudioClock>(PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));

        Assert.Equal(metadata, clock.Metadata);
        Assert.Equal(6144, clock.TotalFrames);
        Assert.Equal(TimeSpan.FromTicks(9_535_555), clock.Timestamp(0));
        Assert.Equal(TimeSpan.FromSeconds(1), clock.Timestamp(2048));
        Assert.Equal(2048, clock.FramesToNextAnchor(0, 5000));
        Assert.Equal(2048, clock.FrameAtOrAfter(TimeSpan.FromTicks(9_999_999)));
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }

    /// <summary>Actual quantized anchor values survive without an invented exact global cadence or lost lead-in.</summary>
    [Fact]
    public void PreservesActualQuantizedAnchorsAndMonotonicBoundarySamples()
    {
        var clock = ReadClock(Packet(Frames(4), 85820, 0), Packet(Frames(14), 102538, 0),
            Packet(Frames(1), 161052, 0));

        Assert.Equal(TimeSpan.FromTicks(9_535_555), clock.Timestamp(0));
        Assert.Equal(TimeSpan.FromTicks(11_392_925), clock.Timestamp(8191));
        Assert.Equal(TimeSpan.FromTicks(11_393_111), clock.Timestamp(8192));
        Assert.Equal(TimeSpan.FromTicks(17_894_666), clock.Timestamp(18L * 2048));
        Assert.True(clock.Timestamp(8191) < clock.Timestamp(8192));
        Assert.True(clock.Timestamp(18L * 2048 - 1) < clock.Timestamp(18L * 2048));
        Assert.Equal(19L * 2048, clock.TotalFrames);
    }

    /// <summary>A single anchor advances by complete sample frames rather than accumulating rounded AU durations.</summary>
    [Fact]
    public void SampleProgressionRetainsRationalPrecision()
    {
        var clock = ReadClock(Packet(Frames(4), 85820, 0));

        Assert.Equal(TimeSpan.FromTicks(9_999_954), clock.Timestamp(2048));
        Assert.Equal(TimeSpan.FromTicks(10_928_752), clock.Timestamp(6144));
        Assert.NotEqual(TimeSpan.FromSeconds(1), clock.Timestamp(2048));
        for (long frame = 0; frame <= clock.TotalFrames; frame += 137)
        {
            Assert.Equal(frame, clock.FrameAtOrAfter(clock.Timestamp(frame)));
        }
    }

    /// <summary>The first late timestamp defines earlier frames without inventing or dropping their payload.</summary>
    [Fact]
    public void LateFirstTimestampExtrapolatesAndBoundsReadsBeforeItsAnchor()
    {
        var clock = ReadClock(Packet(Frames(2)), Packet(Frames(1), 90000, 0));

        Assert.Equal(TimeSpan.FromTicks(9_071_201), clock.Timestamp(0));
        Assert.Equal(TimeSpan.FromSeconds(1), clock.Timestamp(4096));
        Assert.Equal(4096, clock.FramesToNextAnchor(0, int.MaxValue));
        Assert.Equal(1, clock.FramesToNextAnchor(4095, 100));
        Assert.Equal(2048, clock.FramesToNextAnchor(4096, int.MaxValue));
        Assert.Equal(4096, clock.FrameAtOrAfter(TimeSpan.FromTicks(9_999_999)));
    }

    /// <summary>Positive source gaps remain seekable boundaries instead of being compressed into the PCM rate.</summary>
    [Fact]
    public void PositiveGapInverseSelectsTheNextActualAnchor()
    {
        var clock = ReadClock(Packet(Frames(1), 0, 0), Packet(Frames(1), 50000, 0));

        Assert.Equal(TimeSpan.FromTicks(5_555_555), clock.Timestamp(2048));
        Assert.Equal(2048, clock.FrameAtOrAfter(TimeSpan.FromTicks(1_000_000)));
        Assert.Equal(1, clock.FramesToNextAnchor(2047, 4096));
        Assert.Equal(2048, clock.FramesToNextAnchor(2048, 4096));
        Assert.Equal(0, clock.FrameAtOrAfter(TimeSpan.MinValue));
        Assert.Equal(clock.TotalFrames, clock.FrameAtOrAfter(TimeSpan.MaxValue));
        Assert.Equal(0, clock.FramesToNextAnchor(clock.TotalFrames, 4096));
        Assert.Equal(0, clock.FramesToNextAnchor(0, 0));
    }

    /// <summary>Backward, ambiguous and sample-overlapping clock changes decline without changing framing acceptance.</summary>
    /// <param name="secondTimestamp">The independently authored later AU's original PTS.</param>
    [Theory]
    [InlineData(85819L)]
    [InlineData(85820L)]
    [InlineData(85821L)]
    [InlineData(4295053116L)]
    public void UnsupportedClockChangesDeclineAfterTheCompleteWalk(long secondTimestamp)
    {
        using var input = Input(Packet(Frames(1), 85820, 0), Packet(Frames(1), secondTimestamp, 0));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        Assert.Null(PsmfAudioClock.TryRead(input, metadata, TestContext.Current.CancellationToken));

        Assert.Equal(input.Length, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>A forward wrap below half the 33-bit clock range retains the unwrapped original time.</summary>
    [Fact]
    public void ForwardTimestampWrapPreservesTheCommonSourceClock()
    {
        const long modulus = 1L << 33;
        var clock = ReadClock(Packet(Frames(1), modulus - 2000, 0), Packet(Frames(1), 3000, 0));

        Assert.Equal(TimeSpan.FromTicks((modulus + 3000) * 1000 / 9), clock.Timestamp(2048));
        Assert.True(clock.Timestamp(2047) < clock.Timestamp(2048));
        Assert.Equal(2048, clock.FrameAtOrAfter(clock.Timestamp(2048)));
    }

    /// <summary>Independent video epochs move the complete audio clock by whole wraps while preserving its early lead-in.</summary>
    /// <param name="videoPts">The actual independently decoded video origin after the wrap.</param>
    [Theory]
    [InlineData(3000L)]
    [InlineData(90000L)]
    public void AlignEpochPreservesNegativeLeadInAcrossAForwardWrap(long videoPts)
    {
        const long modulus = 1L << 33;
        var original = ReadClock(Packet(Frames(1), modulus - 2000, 0), Packet(Frames(1), 3000, 0));
        var originalTimestamp = original.Timestamp(0);

        var aligned = Assert.IsType<PsmfAudioClock>(original.AlignEpoch(TimeSpan.FromTicks(videoPts * 1000 / 9)));

        Assert.Equal(TimeSpan.FromTicks(-222_223), aligned.Timestamp(0));
        Assert.Equal(TimeSpan.FromTicks(333_333), aligned.Timestamp(2048));
        Assert.Equal(originalTimestamp, original.Timestamp(0));
        Assert.NotEqual(original.Identity, aligned.Identity);
        Assert.Equal(original.TotalFrames, aligned.TotalFrames);
        Assert.Equal(2048, aligned.FramesToNextAnchor(0, 4096));
        Assert.Equal(2048, aligned.FrameAtOrAfter(TimeSpan.FromMilliseconds(30)));
        Assert.Same(aligned, aligned.AlignEpoch(TimeSpan.Zero));
    }

    /// <summary>A video in the next positive epoch preserves all audio quantization and gaps without co-starting.</summary>
    [Fact]
    public void AlignEpochCanMoveAudioIntoTheNextPositiveVideoEpoch()
    {
        const long modulus = 1L << 33;
        var original = ReadClock(Packet(Frames(1), 3000, 0), Packet(Frames(1), 10000, 0));
        var reference = TimeSpan.FromTicks((modulus + 90000) * 1000 / 9);

        var aligned = Assert.IsType<PsmfAudioClock>(original.AlignEpoch(reference));

        Assert.Equal(TimeSpan.FromTicks((modulus + 3000) * 1000 / 9), aligned.Timestamp(0));
        Assert.Equal(TimeSpan.FromTicks((modulus + 10000) * 1000 / 9), aligned.Timestamp(2048));
        Assert.Equal(TimeSpan.FromTicks(333_333), original.Timestamp(0));
        Assert.NotEqual(reference, aligned.Timestamp(0));
        Assert.NotEqual(original.Identity, aligned.Identity);
        Assert.Equal(aligned.Identity,
            Assert.IsType<PsmfAudioClock>(original.AlignEpoch(reference)).Identity);
        Assert.Equal(original.Identity,
            Assert.IsType<PsmfAudioClock>(aligned.AlignEpoch(TimeSpan.Zero)).Identity);
    }

    /// <summary>The ordinary source epoch keeps the same clock, identity and independently observed audio offset.</summary>
    [Fact]
    public void AlignEpochLeavesTheOrdinaryShabaOriginUnchanged()
    {
        var original = ReadClock(Packet(Frames(1), 85820, 0));

        var aligned = original.AlignEpoch(TimeSpan.FromSeconds(1));

        Assert.Same(original, aligned);
        Assert.Equal(TimeSpan.FromTicks(9_535_555), original.Timestamp(0));
    }

    /// <summary>Epoch selection compares the exact extrapolated frame-zero origin rather than a late anchor's PTS.</summary>
    [Fact]
    public void AlignEpochUsesTheRationalOriginBeforeALateFirstAnchor()
    {
        var original = ReadClock(Packet(Frames(2)), Packet(Frames(1), 5, 0));
        var reference = TimeSpan.FromTicks(477_218_589_000);

        var aligned = Assert.IsType<PsmfAudioClock>(original.AlignEpoch(reference));

        Assert.Equal(TimeSpan.FromTicks(954_436_248_646), aligned.Timestamp(0));
        Assert.True(original.Timestamp(0) < TimeSpan.Zero);
        Assert.NotEqual(original.Identity, aligned.Identity);
    }

    /// <summary>Exact rational half-wrap ties decline symmetrically instead of selecting an arbitrary video epoch.</summary>
    /// <param name="direction">The positive or negative equidistant reference epoch.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void AlignEpochRejectsExactHalfPeriodTies(int direction)
    {
        const long halfPeriod = 1L << 32;
        var pts = direction > 0 ? 5L : 4L;
        var original = ReadClock(Packet(Frames(1), pts, 0));
        var reference = TimeSpan.FromTicks((pts + direction * halfPeriod) * 1000 / 9);

        Assert.Null(original.AlignEpoch(reference));
    }

    /// <summary>No timestamp or no soundtrack is unsupported without inventing a zero audio origin.</summary>
    /// <param name="videoOnly">Whether the complete original source has no private audio at all.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingAnchorsDeclineWithoutClosingTheBorrowedSource(bool videoOnly)
    {
        using var input = Input(videoOnly ? PsmfPlaybackTestData.Video() : Packet(Frames(2)));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        Assert.Null(PsmfAudioClock.TryRead(input, metadata, TestContext.Current.CancellationToken));

        Assert.Equal(input.Length, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>A malformed pointer or declared timestamp cannot be mistaken for a clean codec decline.</summary>
    /// <param name="variant">The independently damaged pointer or marker.</param>
    [Theory]
    [InlineData("unaligned")]
    [InlineData("payload-end")]
    [InlineData("outside-payload")]
    [InlineData("marker")]
    [InlineData("continuation-pts")]
    public void MalformedSelectedTimingThrows(string variant)
    {
        var fields = PsmfTimingTestData.Timestamp(90000, 2);
        var pointer = variant switch
        {
            "unaligned" => 1u,
            "payload-end" => 24u,
            "outside-payload" => 25u,
            "continuation-pts" => ushort.MaxValue,
            _ => 0u
        };
        if (variant == "marker")
        {
            fields[2] &= 0xFE;
        }
        using var input = Input(PsmfTimingTestData.Packet(Frames(1), flags: 2, fields: fields,
            privateHeader: pointer));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        Assert.Throws<InvalidDataException>(() => PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));

        Assert.False(input.Closed);
    }

    /// <summary>Clock rejection does not bypass a later malformed selected pointer.</summary>
    [Fact]
    public void UnsupportedClockStillValidatesLaterSelectedPackets()
    {
        using var input = Input(Packet(Frames(1), 90000, 0), Packet(Frames(1), 89999, 0),
            Packet(Frames(1), pointer: 1));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        Assert.Throws<InvalidDataException>(() => PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));
    }

    /// <summary>A clock cannot publish provisional anchors from bytes contradicting the retained soundtrack metadata.</summary>
    [Fact]
    public void CompleteMetadataEquivalenceIsRequired()
    {
        using var input = Input(Packet(Frames(1), 90000, 0));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        Assert.Throws<InvalidDataException>(() => PsmfAudioClock.TryRead(input,
            metadata with { FrameCount = 2 }, TestContext.Current.CancellationToken));

        Assert.Equal(input.Length, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation before or during actual reads preserves the caller token and borrowed ownership.</summary>
    /// <param name="beforeRead">Whether cancellation precedes all input access.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationPreservesTheOriginalToken(bool beforeRead)
    {
        using var input = Input(Packet(Frames(2), 90000, 0));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));
        using var cancellation = new CancellationTokenSource();
        if (beforeRead)
        {
            cancellation.Cancel();
        }
        else
        {
            input.AfterRead = _ => cancellation.Cancel();
        }
        var before = input.BytesRead;

        var actual = Assert.Throws<OperationCanceledException>(() =>
            PsmfAudioClock.TryRead(input, metadata, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeRead, input.BytesRead == before);
        Assert.False(input.Closed);
    }

    /// <summary>Operational read failure propagates unchanged and does not retire the borrowed cursor.</summary>
    [Fact]
    public void OriginalReadExceptionIsNotNormalized()
    {
        var data = PsmfPlaybackTestData.Container([], Packet(Frames(1), 90000, 0));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(data, TestContext.Current.CancellationToken));
        var failure = new IOException("Original PSMF clock cursor failed.");
        using var input = new AudioRetirementTestStream(data) { ReadFailure = failure };

        var actual = Assert.Throws<IOException>(() => PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(input.Closed);
    }

    /// <summary>The stable source-clock recipe changes when actual timing changes, independent of cursor identity.</summary>
    [Fact]
    public void IdentityIncludesActualAnchorsAndCanonicalMetadata()
    {
        var packets = Packet(Frames(2), 90000, 0);
        var first = ReadClock(packets);
        var same = ReadClock(packets);
        var shifted = ReadClock(Packet(Frames(2), 90001, 0));

        Assert.Equal(64, first.Identity.Length);
        Assert.Equal(first.Identity, same.Identity);
        Assert.NotEqual(first.Identity, shifted.Identity);
    }

    /// <summary>Long missing-PTS regions retain fixed parser storage and one late anchor.</summary>
    [Fact]
    public void GeneratedDurationDoesNotRetainPacketsOrAccessUnits()
    {
        const int count = 32768;
        var packet = Packet(PsmfTimingTestData.Frame(568));
        using var input = new PsmfGeneratedInput(packet, count,
            Packet(PsmfTimingTestData.Frame(568), 2_000_000_000, 0));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));
        var before = GC.GetAllocatedBytesForCurrentThread();

        var clock = Assert.IsType<PsmfAudioClock>(PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(input.Length > 16L * 1024 * 1024);
        Assert.Equal((count + 1L) * 2048, clock.TotalFrames);
        Assert.Equal(count * 2048L, clock.FramesToNextAnchor(0, int.MaxValue));
        Assert.True(allocated < 2L * 1024 * 1024, $"The bounded clock allocated {allocated:N0} bytes.");
        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.False(input.Closed);
    }

    /// <summary>An over-limit but otherwise forward clock declines after a complete bounded virtual source walk.</summary>
    [Fact]
    public void AnchorLimitDeclinesWithoutMaterializingTheOriginalMovie()
    {
        const int count = 1_048_577;
        var packet = Packet(Frames(1), 0, 0);
        using var input = new PsmfGeneratedInput(packet, count);
        var lastOrdinal = -1L;
        input.AfterRead = source =>
        {
            var ordinal = Math.Max(0, (source.Position - 16) / packet.Length);
            if (ordinal != lastOrdinal && ordinal < count)
            {
                PsmfTimingTestData.Timestamp(ordinal * 5000, 2).CopyTo(packet, 9);
                lastOrdinal = ordinal;
            }
        };
        var metadata = new PsmfAudioProbeResult(true, 0, count, count, 24, 44100, 2, count * 2048d / 44100);

        Assert.Null(PsmfAudioClock.TryRead(input, metadata, TestContext.Current.CancellationToken));

        Assert.Equal(input.Length, input.BytesRead);
        Assert.False(input.Closed);
    }

    /// <summary>Public cursor coordinates reject invalid positions while retaining the inclusive EOF contract.</summary>
    [Fact]
    public void FrameArgumentsRespectTheFullDecodedExtent()
    {
        var clock = ReadClock(Packet(Frames(1), 0, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Timestamp(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Timestamp(clock.TotalFrames + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.FramesToNextAnchor(0, -1));
        Assert.Equal(clock.TotalFrames, clock.FrameAtOrAfter(clock.Timestamp(clock.TotalFrames)));
    }

    /// <summary>The optional unchanged original movie preserves actual early, fragmented and quantized AU timestamps.</summary>
    [CorpusFact]
    public void OriginalShabaClockPreservesItsActualSourceAnchors()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
                "PSP_GAME", "USRDIR", "Movies", "shaba.pmf")
            : string.Empty;
        Assert.SkipWhen(!File.Exists(path), "Original shaba.pmf fixture not found.");
        using var input = File.OpenRead(path);
        Assert.Equal("A1EDDBB35DB73B364D6D02D5201BEBAB83243253590E9A06D2AFDB049C278F68",
            Convert.ToHexString(SHA256.HashData(input)));
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));

        var clock = Assert.IsType<PsmfAudioClock>(PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));

        Assert.Equal(299008, clock.TotalFrames);
        Assert.Equal(TimeSpan.FromTicks(9_535_555), clock.Timestamp(0));
        Assert.Equal(TimeSpan.FromTicks(11_393_111), clock.Timestamp(4L * 2048));
        Assert.Equal(TimeSpan.FromTicks(17_894_666), clock.Timestamp(18L * 2048));
        Assert.Equal(4L * 2048, clock.FrameAtOrAfter(clock.Timestamp(4L * 2048)));
    }

    /// <summary>Authors a small full framed elementary extent with existing independent literal frame bytes.</summary>
    /// <param name="count">The number of complete 24-byte framed ATRAC units.</param>
    /// <returns>The original framed elementary bytes.</returns>
    private static byte[] Frames(int count) => Enumerable.Range(0, count)
        .SelectMany(static _ => PsmfTimingTestData.Frame()).ToArray();

    /// <summary>Authors explicit PSP pointer and optional PTS bytes without using the production clock.</summary>
    /// <param name="payload">The complete or fragmented original elementary bytes.</param>
    /// <param name="timestamp">An actual source PTS, or null for an unstamped packet.</param>
    /// <param name="pointer">The payload-relative AU header or FFFF continuation sentinel.</param>
    /// <returns>One independent MPEG private packet.</returns>
    private static byte[] Packet(ReadOnlySpan<byte> payload, long? timestamp = null, int pointer = ushort.MaxValue) =>
        PsmfTimingTestData.Packet(payload, flags: timestamp is null ? (byte)0 : (byte)2,
            fields: timestamp is { } value ? PsmfTimingTestData.Timestamp(value, 2) : null,
            privateHeader: checked((uint)pointer));

    /// <summary>Wraps authored packets in the existing bounded borrowed-source fixture.</summary>
    /// <param name="packets">The literal complete packet sequence.</param>
    /// <returns>The owning test cursor; production only borrows it.</returns>
    private static PsmfGeneratedInput Input(params byte[][] packets) =>
        new([], 0, PssPlaybackTestData.Join(packets));

    /// <summary>Admits an actual clock only after the existing complete metadata and timing walks.</summary>
    /// <param name="packets">The independently authored original packets.</param>
    /// <returns>The real production clock after the test cursor has safely closed.</returns>
    private static PsmfAudioClock ReadClock(params byte[][] packets)
    {
        using var input = Input(packets);
        var metadata = Assert.IsType<PsmfAudioProbeResult>(PsmfAudioExtractor.Probe(input, TestContext.Current.CancellationToken));
        return Assert.IsType<PsmfAudioClock>(PsmfAudioClock.TryRead(input, metadata,
            TestContext.Current.CancellationToken));
    }
}
