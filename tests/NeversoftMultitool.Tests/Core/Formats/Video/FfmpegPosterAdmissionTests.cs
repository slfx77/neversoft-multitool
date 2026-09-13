using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises borrowed-stream admission without FFmpeg, filesystem reopening or private media.</summary>
public sealed class FfmpegPosterAdmissionTests
{
    /// <summary>Ensures a logical source above 4 GiB does not turn a small header into a payload allocation.</summary>
    [Fact]
    public async Task Psmf_UsesTheBorrowedLengthWithBoundedShortReads()
    {
        const long totalLength = 16L + uint.MaxValue;
        using var stream = new FfmpegPosterProbeStream(Psmf(uint.MaxValue, 60), totalLength)
        {
            MaximumRead = 3,
            Position = 7
        };

        Assert.True(await FfmpegVideoFormats.IsPosterInputAsync(stream, "missing/path/Movie.PMF"));
        Assert.Equal(60, stream.BytesRead);
        Assert.InRange(stream.MaximumRequest, 1, 60);
        Assert.Equal(7, stream.Position);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks explicit source lengths without treating a prefix buffer as the whole container.</summary>
    [Fact]
    public void SpanLengthOverloads_RetainTheOriginalStrictSizeIdentities()
    {
        var psmf = Psmf(64, 80);
        Assert.True(FfmpegVideoFormats.IsPsmf(psmf));
        Assert.False(FfmpegVideoFormats.IsPsmf(psmf.AsSpan(0, 16)));
        Assert.True(FfmpegVideoFormats.IsPsmf(psmf.AsSpan(0, 16), 80));
        Assert.False(FfmpegVideoFormats.IsPsmf(psmf.AsSpan(0, 15), 80));
        Assert.False(FfmpegVideoFormats.IsPsmf(psmf.AsSpan(0, 16), 81));

        var smo = Smo();
        Assert.True(FfmpegVideoFormats.IsThps4PcSmo(smo));
        Assert.False(FfmpegVideoFormats.IsThps4PcSmo(smo.AsSpan(0, 60)));
        Assert.True(FfmpegVideoFormats.IsThps4PcSmo(smo.AsSpan(0, 60), smo.Length));
        Assert.False(FfmpegVideoFormats.IsThps4PcSmo(smo.AsSpan(0, 59), smo.Length));
        Assert.False(FfmpegVideoFormats.IsThps4PcSmo(smo.AsSpan(0, 60), smo.Length + 1L));
    }

    /// <summary>Confirms borrowed admission enforces the SMO carrier profile beyond its Bink signature.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Smo_RequiresTheExistingCarrierProfile(bool invalidateDimensions)
    {
        var bytes = Smo();
        if (invalidateDimensions) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 640);
        using var stream = new FfmpegPosterProbeStream(bytes) { Position = 7 };

        Assert.Equal(!invalidateDimensions, await FfmpegVideoFormats.IsPosterInputAsync(stream, "Music.SmO"));
        Assert.Equal(60, stream.BytesRead);
        Assert.Equal(7, stream.Position);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Verifies the extracted MPEG span gate against every retained pack-header fixture.</summary>
    /// <param name="description">Existing fixture description retained in test discovery.</param>
    /// <param name="data">Existing complete or malformed MPEG header.</param>
    /// <param name="expected">The legacy gate's expected result.</param>
    [Theory]
    [MemberData(nameof(MpegProgramStreamProbeTests.PackHeaderCases), MemberType = typeof(MpegProgramStreamProbeTests))]
    public async Task Mpeg_BorrowedAdmissionReusesTheRetainedPackHeaderCases(
        string description, byte[] data, bool expected)
    {
        Assert.False(string.IsNullOrEmpty(description));
        Assert.Equal(expected, MpegProgramStreamProbe.HasPackHeader(data));
        using var stream = new FfmpegPosterProbeStream(data) { MaximumRead = 2, Position = 1 };
        Assert.Equal(expected, await FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.sfd"));
        Assert.Equal(expected, await FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.PSS"));
        Assert.Equal(1, stream.Position);
    }

    /// <summary>Content-gates Bink poster variants while preserving legacy suffix-only conversion admission.</summary>
    /// <param name="name">One supported Bink suffix.</param>
    [Theory]
    [InlineData("clip.bik")]
    [InlineData("clip.BIK.XEN")]
    [InlineData("clip.TgR")]
    public async Task Bink_RejectsUnknownRevisionsForPosterInputs(string name)
    {
        using var valid = new FfmpegPosterProbeStream("KB2k"u8.ToArray());
        using var invalid = new FfmpegPosterProbeStream("BIKx"u8.ToArray());
        Assert.True(await FfmpegVideoFormats.IsPosterInputAsync(valid, name));
        Assert.False(await FfmpegVideoFormats.IsPosterInputAsync(invalid, name));
        Assert.True(FfmpegVideoFormats.IsFfmpegVideo("not-present.bik"));
        Assert.True(FfmpegVideoFormats.IsFfmpegVideo("not-present.sfd"));
        Assert.True(FfmpegVideoFormats.IsFfmpegVideo("not-present.pss"));
    }

    /// <summary>Rejects overloaded and unsupported suffixes before any stream read.</summary>
    [Fact]
    public async Task UnsupportedSuffix_DoesNotReadOrRepositionTheBorrowedSource()
    {
        using var stream = new FfmpegPosterProbeStream("BIKi"u8.ToArray()) { Position = 2 };
        Assert.False(await FfmpegVideoFormats.IsPosterInputAsync(stream, "mesh.smo.ngc"));
        Assert.Equal(0, stream.BytesRead);
        Assert.Equal(2, stream.Position);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Rejects a source that reaches physical EOF before its advertised bounded prefix completes.</summary>
    [Fact]
    public async Task PrematureEof_RejectsInsteadOfAcceptingAHeaderFromAnIncompleteSource()
    {
        using var stream = new FfmpegPosterProbeStream(Psmf(64, 16), 80) { Position = 7 };
        Assert.False(await FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.pmf"));
        Assert.Equal(16, stream.BytesRead);
        Assert.Equal(7, stream.Position);
    }

    /// <summary>Rejects resizing observed on the same handle while leaving content-stability ownership to its caller.</summary>
    [Fact]
    public async Task SourceLengthChange_DuringTheProbeRejectsAdmission()
    {
        FfmpegPosterProbeStream? observed = null;
        using var stream = new FfmpegPosterProbeStream(Psmf(64, 80))
        {
            Position = 7,
            AfterRead = () => observed!.ReportedLength = 81
        };
        observed = stream;
        Assert.False(await FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.pmf"));
        Assert.Equal(7, stream.Position);
    }

    /// <summary>Preserves the caller token when cancellation occurs after the read or restoration also fails.</summary>
    /// <param name="failRestore">Whether position restoration should throw after cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterRead_PreservesTheCallerToken(bool failRestore)
    {
        using var cancellation = new CancellationTokenSource();
        FfmpegPosterProbeStream? observed = null;
        using var stream = new FfmpegPosterProbeStream(Psmf(64, 80))
        {
            Position = 7,
            AfterRead = () =>
            {
                observed!.FailRestore = failRestore;
                cancellation.Cancel();
            }
        };
        observed = stream;

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.pmf", cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(stream.WasDisposed);
        if (!failRestore) Assert.Equal(7, stream.Position);
    }

    /// <summary>Gives pre-canceled callers their own cancellation before validating supplied arguments.</summary>
    [Fact]
    public async Task PreCancellation_PrecedesArgumentValidation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FfmpegVideoFormats.IsPosterInputAsync(null!, null!, cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    /// <summary>Surfaces I/O failures and still restores and retains the borrowed stream.</summary>
    [Fact]
    public async Task ReadFailure_PropagatesWithoutTakingStreamOwnership()
    {
        var failure = new IOException("Synthetic read failure.");
        using var stream = new FfmpegPosterProbeStream(Psmf(64, 80)) { ReadFailure = failure, Position = 7 };
        var error = await Assert.ThrowsAsync<IOException>(
            () => FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.pmf").AsTask());
        Assert.Same(failure, error);
        Assert.Equal(7, stream.Position);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Rejects streams that cannot honor the borrowed read-and-restore contract without reading them.</summary>
    /// <param name="allowRead">Whether the fixture exposes reading.</param>
    /// <param name="allowSeek">Whether the fixture exposes seeking.</param>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task MissingStreamCapability_IsExplicitlyUnsupported(bool allowRead, bool allowSeek)
    {
        using var stream = new FfmpegPosterProbeStream("BIKi"u8.ToArray())
        {
            AllowRead = allowRead,
            AllowSeek = allowSeek
        };
        await Assert.ThrowsAsync<NotSupportedException>(
            () => FfmpegVideoFormats.IsPosterInputAsync(stream, "clip.bik").AsTask());
        Assert.Equal(0, stream.BytesRead);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Builds a PSMF prefix with an independently specified physical allocation and declared payload size.</summary>
    /// <param name="streamSize">Declared payload byte count.</param>
    /// <param name="allocationLength">Synthetic bytes to allocate; at least 16.</param>
    /// <returns>The synthetic header and optional zero-filled payload.</returns>
    private static byte[] Psmf(uint streamSize, int allocationLength)
    {
        var data = new byte[allocationLength];
        "PSMF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 16);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), streamSize);
        return data;
    }

    /// <summary>Builds a single-frame THPS4 PC carrier fixture with a valid 64-byte frame-index boundary.</summary>
    /// <returns>A complete 80-byte synthetic carrier.</returns>
    private static byte[] Smo()
    {
        var data = new byte[80];
        "BIKi"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 72);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 15);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), 4096);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), 48_000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(50), 0x7000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 65);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60), 80);
        return data;
    }
}
