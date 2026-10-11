using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks changed archive admission, bounded reads and ordered ownership without game corpora or converters.</summary>
public sealed class ArchiveVideoAdmissionTests
{
    /// <summary>Checks representative existing TGR signatures through owned seekable and forward cursors.</summary>
    /// <param name="header">An accepted, rejected or truncated existing signature.</param>
    /// <param name="seekable">Whether the source can be rewound.</param>
    /// <returns>Completion after parity, bounded reading and retirement are checked.</returns>
    [Theory]
    [InlineData("BIKi", true)]
    [InlineData("KB2k", false)]
    [InlineData("BIKx", true)]
    [InlineData("BIK", false)]
    public async Task TgrMatchesExistingGateWithoutArrayTransport(string header, bool seekable)
    {
        var bytes = Encoding.ASCII.GetBytes(header);
        var cursor = new ArchiveVideoAdmissionStream(bytes, seekable: seekable,
            lengthKnown: seekable, chunkBytes: 2);
        var source = new ArchiveVideoAdmissionSource(cursor, "movies/INTRO.TgR");
        var token = TestContext.Current.CancellationToken;

        var actual = await ArchiveVideoAdmission.IsVideoAsync(source, token);

        Assert.Equal(FfmpegVideoFormats.IsBink(bytes), actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(token, source.OpenToken);
        Assert.Equal(token, cursor.ReadToken);
        Assert.InRange(cursor.BytesRead, 0L, 4L);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 4);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Preserves the existing SMO gate while reading only the exact profile header.</summary>
    /// <param name="variant">The accepted profile or one representative malformed identity, profile or truncation.</param>
    /// <returns>Completion after the existing gate and owning admission agree.</returns>
    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-profile")]
    [InlineData("wrong-length")]
    [InlineData("truncated")]
    public async Task SmoMatchesExistingProfileAndActualLength(string variant)
    {
        var bytes = CreateSmoHeader();
        if (variant == "wrong-profile")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), 8);
        }
        else if (variant == "wrong-length")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 121);
        }
        else if (variant == "truncated")
        {
            bytes = bytes[..59];
        }
        var cursor = new ArchiveVideoAdmissionStream(bytes, chunkBytes: 7);
        var source = new ArchiveVideoAdmissionSource(cursor, "music/TRACK.SmO");

        var actual = await ArchiveVideoAdmission.IsVideoAsync(source, TestContext.Current.CancellationToken);

        Assert.Equal(FfmpegVideoFormats.IsThps4PcSmo(bytes), actual);
        Assert.Equal(0, source.ArrayReads);
        Assert.InRange(cursor.BytesRead, 0L, 60L);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 60);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Proves that known-length admission reads no encoded body even for a large virtual source.</summary>
    /// <param name="smo">Whether the source requires the sixty-byte SMO gate instead of four-byte TGR admission.</param>
    /// <returns>Completion after exact header consumption and cursor retirement are verified.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownLengthVirtualSourceReadsOnlyRequiredHeader(bool smo)
    {
        const int virtualLength = 768 * 1024 * 1024;
        var required = smo ? 60 : 4;
        var prefix = smo ? CreateSmoHeader(virtualLength) : "BIKi"u8.ToArray();
        var cursor = new ArchiveVideoAdmissionStream(prefix, virtualLength, chunkBytes: 11)
        {
            ReadBudget = required
        };
        var source = new ArchiveVideoAdmissionSource(cursor, smo ? "large.smo" : "large.tgr");

        Assert.True(await ArchiveVideoAdmission.IsVideoAsync(source, TestContext.Current.CancellationToken));

        Assert.Equal((long)required, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, required);
        Assert.Equal(0, source.ArrayReads);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Checks bounded complete snapshot copying when an SMO cursor is forward-only or its length is unavailable.</summary>
    /// <param name="seekable">Whether seeking is available despite unknown length.</param>
    /// <param name="lengthKnown">Whether the forward-only source exposes a total length.</param>
    /// <returns>Completion after every body byte was copied with bounded read buffers and the original cursor retired.</returns>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SmoWithoutSeekableKnownLengthCopiesCompleteBoundedInput(bool seekable, bool lengthKnown)
    {
        const int length = 128 * 1024 + 17;
        var cursor = new ArchiveVideoAdmissionStream(CreateSmoHeader(length), length,
            seekable, lengthKnown, chunkBytes: 1021);
        var source = new ArchiveVideoAdmissionSource(cursor, "forward.smo");
        var token = TestContext.Current.CancellationToken;

        Assert.True(await ArchiveVideoAdmission.IsVideoAsync(source, token));

        Assert.Equal((long)length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(token, source.OpenToken);
        Assert.Equal(0, source.ArrayReads);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Preserves name-only archive routing without opening ordinary video or non-video entries.</summary>
    /// <returns>Completion after the finite representative suffixes make no source requests.</returns>
    [Fact]
    public async Task OtherSuffixesNeverOpenEncodedInput()
    {
        foreach (var (name, expected) in new[]
                 {
                     ("intro.BIK.XEN", true), ("intro.vid", true), ("intro.str", true), ("model.psx", false)
                 })
        {
            var cursor = new ArchiveVideoAdmissionStream([]);
            var source = new ArchiveVideoAdmissionSource(cursor, name)
            {
                OpenFailure = new IOException("Name-only routing must not open this source.")
            };

            Assert.Equal(expected, await ArchiveVideoAdmission.IsVideoAsync(source,
                TestContext.Current.CancellationToken));
            Assert.Equal(0, source.Opens);
            Assert.Equal(0, source.ArrayReads);
            Assert.Equal(0, cursor.DisposeAttempts);
        }
    }

    /// <summary>Checks cancellation before cursor ownership transfers.</summary>
    /// <returns>Completion after the original token and absence of any opening are verified.</returns>
    [Fact]
    public async Task PreCancellationPreservesTokenAndDoesNotOpen()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var cursor = new ArchiveVideoAdmissionStream("BIKi"u8.ToArray());
        var source = new ArchiveVideoAdmissionSource(cursor, "canceled.tgr");

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ArchiveVideoAdmission.IsVideoAsync(source, cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.Null(ArchiveVideoAdmission.GetRetirement(failure));
    }

    /// <summary>Checks caller cancellation during a header read or a forward SMO snapshot copy.</summary>
    /// <param name="smo">Whether cancellation interrupts snapshot preparation instead of a TGR header read.</param>
    /// <returns>Completion after the original token propagates and acquired input retires.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InReadCancellationPreservesTokenAndRetiresCursor(bool smo)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cursor = new ArchiveVideoAdmissionStream(smo ? CreateSmoHeader() : "BIKi"u8.ToArray(),
            seekable: false, lengthKnown: false, chunkBytes: 2)
        {
            AfterFirstRead = cancellation.Cancel
        };
        var source = new ArchiveVideoAdmissionSource(cursor, smo ? "canceled.smo" : "canceled.tgr");

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ArchiveVideoAdmission.IsVideoAsync(source, cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(cancellation.Token, source.OpenToken);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        Assert.Null(ArchiveVideoAdmission.GetRetirement(failure));
    }

    /// <summary>Checks that ordinary opening or reading failures decline only after transferred cursors retire.</summary>
    /// <param name="opening">Whether failure occurs before ownership transfers.</param>
    /// <returns>Completion after no array fallback and exact cursor retirement are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryIoFailureDeclinesAfterOwnedCursorCleanup(bool opening)
    {
        var ioFailure = new IOException("Ordinary archive cursor failure.");
        var cursor = new ArchiveVideoAdmissionStream("BIKi"u8.ToArray())
        {
            ReadFailure = opening ? null : ioFailure
        };
        var source = new ArchiveVideoAdmissionSource(cursor, "failed.tgr")
        {
            OpenFailure = opening ? ioFailure : null
        };

        Assert.False(await ArchiveVideoAdmission.IsVideoAsync(source, TestContext.Current.CancellationToken));

        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.ArrayReads);
        Assert.Equal(opening ? 0 : 1, cursor.DisposeAttempts);
        Assert.Equal(!opening, cursor.IsDisposed);
    }

    /// <summary>Checks that a failed cursor retirement stays retryable and precedes the caller's source lease.</summary>
    /// <returns>Completion after a second failed attempt and successful ordered retry are observed.</returns>
    [Fact]
    public async Task CleanupFailureRetainsRetryBeforeSourceLeaseRelease()
    {
        List<string> order = [];
        var cursor = new ArchiveVideoAdmissionStream("BIKi"u8.ToArray())
        {
            FailedDisposeAttempts = 2,
            OnDispose = _ => order.Add("cursor")
        };
        var source = new ArchiveVideoAdmissionSource(cursor, "retained.tgr");
        var failure = await Assert.ThrowsAnyAsync<IOException>(() =>
            ArchiveVideoAdmission.IsVideoAsync(source, TestContext.Current.CancellationToken).AsTask());
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(ArchiveVideoAdmission.GetRetirement(failure));
        var sourceLease = new ArchiveVideoAdmissionStream([])
        {
            OnDispose = _ => order.Add("lease")
        };
        var ordered = new MediaInputOwner(retirement, sourceLease);

        await Assert.ThrowsAnyAsync<IOException>(() => ordered.DisposeAsync().AsTask());
        Assert.Equal(0, sourceLease.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        await ordered.DisposeAsync();
        await ordered.DisposeAsync();

        Assert.Equal(["cursor", "cursor", "cursor", "lease"], order);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, sourceLease.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        Assert.True(sourceLease.IsDisposed);
    }

    /// <summary>Checks that a primary read exception is not replaced by failed cursor cleanup.</summary>
    /// <returns>Completion after the original exception and retryable cleanup owner are verified.</returns>
    [Fact]
    public async Task ReadFailureRemainsPrimaryWhenCleanupFails()
    {
        var readFailure = new IOException("The primary admission read failed.");
        var cursor = new ArchiveVideoAdmissionStream("BIKi"u8.ToArray())
        {
            ReadFailure = readFailure,
            FailedDisposeAttempts = 1
        };
        var source = new ArchiveVideoAdmissionSource(cursor, "retained.tgr");

        var failure = await Assert.ThrowsAnyAsync<IOException>(() =>
            ArchiveVideoAdmission.IsVideoAsync(source, TestContext.Current.CancellationToken).AsTask());

        Assert.Same(readFailure, failure);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(ArchiveVideoAdmission.GetRetirement(failure));
        Assert.False(cursor.IsDisposed);
        await retirement.DisposeAsync();
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Creates the existing THPS4 PC profile prefix without allocating its optionally large body.</summary>
    /// <param name="length">The actual source extent encoded in its declared payload identity.</param>
    /// <returns>A 128-byte fixture prefix with the accepted odd first-frame offset and audio profile.</returns>
    private static byte[] CreateSmoHeader(int length = 128)
    {
        var data = new byte[128];
        "BIKi"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), checked((uint)(length - 8)));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), 15);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), 4096);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), 48_000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(50), 0x7000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 77);
        return data;
    }
}
