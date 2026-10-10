using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks strict Bink metadata admission over borrowed streams and owned source cursors without decoding packets.</summary>
public sealed class BinkAudioCarrierStreamTests
{
    /// <summary>Fragmented seekable reads retain the original byte admission and literal authored fields.</summary>
    /// <param name="smo">Whether the exact stereo SMO profile is selected.</param>
    /// <param name="sampleRate">The literal measured rate.</param>
    /// <param name="flags">The literal channel flags.</param>
    /// <param name="channels">The independently expected channel count.</param>
    [Theory]
    [InlineData(false, 11_025, 0x5000, 1)]
    [InlineData(false, 22_050, 0x5000, 1)]
    [InlineData(false, 44_100, 0x7000, 2)]
    [InlineData(true, 44_100, 0x7000, 2)]
    [InlineData(true, 48_000, 0x7000, 2)]
    public void FragmentedStreamRetainsOriginalAdmissionAndAuthoredMetadata(bool smo, int sampleRate,
        int flags, int channels)
    {
        var maximum = smo ? 145_920U : 4096U;
        var bytes = BinkProbeTestData.Small(sampleRate, checked((ushort)flags), maximum);
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3);

        var actual = BinkAudioCarrier.Probe(cursor, Profile(smo), TestContext.Current.CancellationToken);
        var legacy = BinkAudioCarrier.Probe(bytes, Profile(smo));

        Assert.NotNull(actual);
        Assert.Equal(legacy, actual);
        Assert.Equal(sampleRate, actual.SampleRate);
        Assert.Equal(channels, actual.Channels);
        Assert.Equal(4U, actual.FrameCount);
        Assert.Equal(4d / 15d, actual.DurationSeconds, 12);
        Assert.Equal(16U, actual.LargestFrameSize);
        Assert.Equal(maximum, actual.MaximumDecodedAudioSize);
        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
        Assert.InRange(cursor.BytesRead, 1, 128);
        Assert.InRange(cursor.MaximumRequested, 1, 65_536);
        Assert.Equal(original, bytes);
    }

    /// <summary>Borrowed metadata rejects distinct malformed layouts exactly as the established byte probe does.</summary>
    /// <param name="fault">The independently corrupted scalar or frame-table identity.</param>
    [Theory]
    [InlineData("magic")]
    [InlineData("extent")]
    [InlineData("movie")]
    [InlineData("profile")]
    [InlineData("first-key")]
    [InlineData("descending")]
    [InlineData("sentinel")]
    [InlineData("largest")]
    public void MalformedStreamMatchesOriginalNullAdmission(string fault)
    {
        var bytes = Malformed(fault);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 2);

        Assert.Null(BinkAudioCarrier.Probe(bytes, BinkAudioCarrierProfile.Thps4Dee));
        Assert.Null(BinkAudioCarrier.Probe(cursor, BinkAudioCarrierProfile.Thps4Dee,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>A large sparse extent reads only metadata and the final existence byte from a positioned origin.</summary>
    [Fact]
    public void SparseSeekablePayloadIsSkippedAndOriginalPositionRestored()
    {
        const uint frameSize = 32U * 1024 * 1024;
        const int origin = 11;
        var prefix = BinkProbeTestData.AtOrigin(BinkProbeTestData.SparsePrefix(frameSize), origin);
        var length = origin + 76L + 4L * frameSize;
        using var cursor = new BinkProbeTestStream(prefix, length, maximumRead: 3);
        cursor.Position = origin;

        var result = BinkAudioCarrier.Probe(cursor, BinkAudioCarrierProfile.Thps4Dee,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(frameSize, result.LargestFrameSize);
        Assert.Equal(4d / 15d, result.DurationSeconds, 12);
        Assert.Equal(origin, cursor.Position);
        Assert.InRange(cursor.BytesRead, 1, 256);
        Assert.InRange(cursor.PayloadBytesRead, 0, 1);
        Assert.InRange(cursor.MaximumRequested, 1, 65_536);
        Assert.False(cursor.Closed);
    }

    /// <summary>All original index words are inspected across bounded blocks without reading packet interiors.</summary>
    [Fact]
    public void IndexCrossingMetadataBlockBoundaryRetainsSentinelAndMaximumSpan()
    {
        var bytes = BinkProbeTestData.ManyFrames();
        const int indexEnd = 56 + 1026 * 4;
        using var cursor = new BinkProbeTestStream(bytes[..indexEnd], bytes.Length, maximumRead: 137);

        var actual = BinkAudioCarrier.Probe(cursor, BinkAudioCarrierProfile.Thps4Dee,
            TestContext.Current.CancellationToken);

        Assert.NotNull(actual);
        Assert.Equal(BinkAudioCarrier.Probe(bytes, BinkAudioCarrierProfile.Thps4Dee), actual);
        Assert.Equal(1025U, actual.FrameCount);
        Assert.Equal(1025d / 15d, actual.DurationSeconds, 12);
        Assert.Equal(2U, actual.LargestFrameSize);
        Assert.InRange(cursor.MaximumRequested, 1, 4096);
        Assert.InRange(cursor.PayloadBytesRead, 0, 1);
        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>The existing public path probe matches authored byte metadata and retains its original missing-file policy.</summary>
    /// <param name="smo">Whether the path is an exact SMO carrier.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicPathProbeRetainsExactMetadataAndMissingFilePolicy(bool smo)
    {
        using var directory = new VideoConversionTestDirectory();
        var bytes = BinkProbeTestData.Small(smo ? 48_000 : 44_100,
            smo ? (ushort)0x7000 : (ushort)0x5000, smo ? 145_920U : 4096U);
        var path = Path.Combine(directory.Path, smo ? "soundtrack.smo" : "voice.dee");
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        if (smo)
        {
            Assert.Equal(Thps4PcSmoAudio.Probe(bytes), Thps4PcSmoAudio.Probe(path, TestContext.Current.CancellationToken));
            Assert.Null(Thps4PcSmoAudio.Probe(path + ".missing", TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Equal(Thps4PcDeeAudio.Probe(bytes), Thps4PcDeeAudio.Probe(path, TestContext.Current.CancellationToken));
            Assert.Null(Thps4PcDeeAudio.Probe(path + ".missing", TestContext.Current.CancellationToken));
        }

        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    /// <summary>Physical EOF, lying length and changing length cannot qualify a merely seekable payload extent.</summary>
    /// <param name="fault">The independent source extent defect.</param>
    [Theory]
    [InlineData("truncated")]
    [InlineData("lying")]
    [InlineData("grown")]
    public void InvalidSeekableExtentReturnsNullAndRestoresCursor(string fault)
    {
        var bytes = BinkProbeTestData.Small();
        var reported = fault == "truncated" ? bytes.Length - 1 : bytes.Length;
        var actualLength = fault == "lying" ? bytes.Length - 1 : reported;
        using var cursor = new BinkProbeTestStream(bytes, reported, actualLength, maximumRead: 3);
        if (fault == "grown")
        {
            cursor.AfterRead = _ => cursor.ReportedLength = bytes.Length + 1;
        }

        Assert.Null(BinkAudioCarrier.Probe(cursor, BinkAudioCarrierProfile.Thps4Dee,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>The former materializable-array admission bound remains closed without reading a huge logical payload.</summary>
    [Fact]
    public void BeyondLegacyArrayLimitDoesNotClaimMetadata()
    {
        var frameSize = checked((uint)(((Array.MaxLength - 76L) / 8 + 1) * 2));
        var prefix = BinkProbeTestData.SparsePrefix(frameSize);
        var length = 76L + 4L * frameSize;
        using var cursor = new BinkProbeTestStream(prefix, length);

        Assert.Null(BinkAudioCarrier.Probe(cursor, BinkAudioCarrierProfile.Thps4Dee,
            TestContext.Current.CancellationToken));

        Assert.True(length > Array.MaxLength);
        Assert.InRange(cursor.BytesRead, 0, 256);
        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>Original read faults retain identity while the borrowed cursor remains open and restored.</summary>
    [Fact]
    public void BorrowedReadFailureIsNotReclassifiedAsMalformed()
    {
        var bytes = BinkProbeTestData.Small();
        var failure = new IOException("Independent Bink header input fault.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3)
        {
            ReadFailure = failure,
            FailAfterBytes = 9
        };

        var actual = Assert.Throws<IOException>(() => BinkAudioCarrier.Probe(cursor,
            BinkAudioCarrierProfile.Thps4Dee, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
    }

    /// <summary>A restoration fault is retained independently without replacing the original metadata read exception.</summary>
    [Fact]
    public void BorrowedReadAndRestoreFailureKeepsOriginalPrimary()
    {
        var bytes = BinkProbeTestData.Small();
        var primary = new IOException("Original Bink read failure.");
        var restoration = new IOException("Independent Bink cursor restoration failure.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3)
        {
            ReadFailure = primary,
            FailAfterBytes = 9
        };
        cursor.BeforePositionSet = position =>
        {
            if (position == 0 && cursor.ReadFailureRaised)
            {
                throw restoration;
            }
        };

        var actual = Assert.Throws<IOException>(() => BinkAudioCarrier.Probe(cursor,
            BinkAudioCarrierProfile.Thps4Dee, TestContext.Current.CancellationToken));

        Assert.Same(primary, actual);
        Assert.Same(restoration, actual.Data["BinkAudioCarrier.CursorRestoreFailure"]);
        Assert.False(cursor.Closed);
    }

    /// <summary>Pre-read, header, endpoint and missing-endpoint EOF cancellation preserve the request token and cursor lifetime.</summary>
    /// <param name="boundary">The deterministic cancellation boundary.</param>
    [Theory]
    [InlineData("before")]
    [InlineData("header")]
    [InlineData("endpoint")]
    [InlineData("eof")]
    public void BorrowedCancellationRetainsTokenAndRestoresPosition(string boundary)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = BinkProbeTestData.Small();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length,
            actualLength: boundary == "eof" ? bytes.Length - 1 : bytes.Length, maximumRead: 3);
        if (boundary == "before")
        {
            cancellation.Cancel();
        }
        else
        {
            cursor.AfterRead = count =>
            {
                if ((boundary == "header" && cursor.BytesRead >= 9) ||
                    (boundary == "endpoint" && cursor.Position == cursor.ActualLength && count > 0) ||
                    (boundary == "eof" && count == 0 && cursor.Position == cursor.ActualLength))
                {
                    cancellation.Cancel();
                }
            };
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => BinkAudioCarrier.Probe(cursor,
            BinkAudioCarrierProfile.Thps4Dee, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, cursor.Position);
        Assert.False(cursor.Closed);
        if (boundary == "before")
        {
            Assert.Equal(0, cursor.BytesRead);
        }
    }

    /// <summary>Source metadata accepts both exact profiles through positioned seekable or fragmented forward-only cursors.</summary>
    /// <param name="smo">Whether to exercise the SMO source wrapper.</param>
    /// <param name="forwardOnly">Whether Shared must prepare an encoded snapshot before inspection.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SourceProbePreservesMetadataAndClosesOnlyOpenedCursor(bool smo, bool forwardOnly)
    {
        const uint frameSize = 32_768;
        var origin = forwardOnly ? 0 : 9;
        var prefix = BinkProbeTestData.AtOrigin(BinkProbeTestData.SparsePrefix(frameSize, smo), origin);
        var length = origin + 76L + 4L * frameSize;
        using var cursor = new BinkProbeTestStream(prefix, length, maximumRead: 137, seekable: !forwardOnly);
        if (!forwardOnly)
        {
            cursor.Position = origin;
        }

        using var source = new WavePassThroughTestSource(smo ? "track.smo" : "voice.dee", () => cursor);

        var result = ProbeSource(source, smo, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(smo ? 48_000 : 44_100, result.SampleRate);
        Assert.Equal(smo ? 2 : 1, result.Channels);
        Assert.Equal(4U, result.FrameCount);
        Assert.Equal(4d / 15d, result.DurationSeconds, 12);
        Assert.Equal(frameSize, result.LargestFrameSize);
        Assert.Equal(smo ? 145_920U : 4096U, result.MaximumDecodedAudioSize);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequested, 1, 65_536);
        if (forwardOnly)
        {
            Assert.Equal(length, cursor.BytesRead);
        }
        else
        {
            Assert.InRange(cursor.BytesRead, 1, 256);
            Assert.InRange(cursor.PayloadBytesRead, 0, 1);
        }
    }

    /// <summary>Malformed source metadata remains null while its independently owned cursor still retires.</summary>
    /// <param name="smo">Whether the malformed carrier reaches the SMO wrapper.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedSourceClosesCursorWithoutClosingOwner(bool smo)
    {
        var bytes = BinkProbeTestData.Small();
        bytes[3] = (byte)'f';
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length);
        using var source = new WavePassThroughTestSource(smo ? "bad.smo" : "bad.dee", () => cursor);

        Assert.Null(ProbeSource(source, smo, TestContext.Current.CancellationToken));

        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>A source-open or actual read fault retains original identity rather than becoming an unsupported carrier.</summary>
    /// <param name="openFailure">Whether the original fault precedes cursor ownership.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceFailurePreservesIdentityAndOwnershipBoundary(bool openFailure)
    {
        var bytes = BinkProbeTestData.Small();
        var failure = new IOException("Original Bink source input error.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length)
        {
            ReadFailure = failure,
            FailAfterBytes = 7
        };
        using var source = new WavePassThroughTestSource("unreadable.dee", () => openFailure ? throw failure : cursor);

        var actual = Assert.Throws<IOException>(() => ProbeSource(source, false, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(!openFailure, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A first owned-cursor close fault remains original after successful metadata and leaves the source owner alive.</summary>
    [Fact]
    public void SourceCloseFailurePreservesOriginalIdentity()
    {
        var bytes = BinkProbeTestData.Small();
        var failure = new IOException("Original Bink cursor close error.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length) { CloseFailure = failure };
        using var source = new WavePassThroughTestSource("close-fault.dee", () => cursor);

        var actual = Assert.Throws<IOException>(() => ProbeSource(source, false, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Source cancellation before opening or during forward snapshot copying keeps the original request token.</summary>
    /// <param name="beforeOpen">Whether no cursor should be acquired.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceCancellationClosesOnlyAdmittedCursor(bool beforeOpen)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var prefix = BinkProbeTestData.SparsePrefix(32_768);
        using var cursor = new BinkProbeTestStream(prefix, 76L + 4L * 32_768,
            maximumRead: 137, seekable: false);
        using var source = new WavePassThroughTestSource("cancelled.dee", () => cursor);
        if (beforeOpen)
        {
            cancellation.Cancel();
        }
        else
        {
            cursor.AfterRead = _ => cancellation.Cancel();
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => ProbeSource(source, false, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Selects an established profile without deriving it from source extensions.</summary>
    /// <param name="smo">Whether the SMO dialect is requested.</param>
    /// <returns>The exact requested measured profile.</returns>
    private static BinkAudioCarrierProfile Profile(bool smo) => smo
        ? BinkAudioCarrierProfile.Thps4Smo : BinkAudioCarrierProfile.Thps4Dee;

    /// <summary>Projects only test result types into the existing raw carrier shape so both wrappers share literal assertions.</summary>
    /// <param name="source">The synthetic source that forbids whole-payload reads.</param>
    /// <param name="smo">Whether to exercise the SMO source wrapper.</param>
    /// <param name="cancellationToken">The current test request token.</param>
    /// <returns>The unchanged fields, or null if the exact wrapper rejects the container.</returns>
    private static BinkAudioCarrierInfo? ProbeSource(WavePassThroughTestSource source, bool smo,
        CancellationToken cancellationToken)
    {
        if (smo)
        {
            var result = Thps4PcSmoAudio.ProbeSource(source, cancellationToken);
            return result is null ? null : new BinkAudioCarrierInfo(result.SampleRate, result.Channels,
                result.FrameCount, result.DurationSeconds, result.LargestFrameSize, result.MaximumDecodedAudioSize);
        }

        var dee = Thps4PcDeeAudio.ProbeSource(source, cancellationToken);
        return dee is null ? null : new BinkAudioCarrierInfo(dee.SampleRate, dee.Channels,
            dee.FrameCount, dee.DurationSeconds, dee.LargestFrameSize, dee.MaximumDecodedAudioSize);
    }

    /// <summary>Changes independent structural facts already rejected by the original byte admission tests.</summary>
    /// <param name="fault">The requested malformed condition.</param>
    /// <returns>A new small container with exactly that mutation.</returns>
    private static byte[] Malformed(string fault)
    {
        var bytes = BinkProbeTestData.Small();
        switch (fault)
        {
            case "magic":
                bytes[3] = (byte)'f';
                break;
            case "extent":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 119);
                break;
            case "movie":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 640);
                break;
            case "profile":
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(48), 48_000);
                break;
            case "first-key":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 76);
                break;
            case "descending":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(64), 80);
                break;
            case "sentinel":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(72), 124);
                break;
            case "largest":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 15);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault));
        }

        return bytes;
    }
}
