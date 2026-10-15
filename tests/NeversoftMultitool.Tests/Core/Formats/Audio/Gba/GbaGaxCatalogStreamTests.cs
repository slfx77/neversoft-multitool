// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Audio.Gba;

/// <summary>Checks bounded GAX signature detection through borrowed forward-only ROM cursors.</summary>
public sealed class GbaGaxCatalogStreamTests
{
    /// <summary>Fragmented and boundary-spanning banners match without metadata or seeking.</summary>
    /// <param name="maximumRead">The independently imposed fragment size.</param>
    /// <param name="signatureOffset">The banner's source offset, including buffer-edge cases.</param>
    [Theory]
    [InlineData(1, 177)]
    [InlineData(7, 4093)]
    [InlineData(4096, 4080)]
    [InlineData(4096, 4081)]
    [InlineData(4096, 4095)]
    [InlineData(4096, 8191)]
    public void FragmentedBannerIsRecognized(int maximumRead, int signatureOffset)
    {
        var bytes = CreateRom(16_384, signatureOffset);
        using var stream = new GbaGaxProbeStream(bytes, maximumRead);

        Assert.True(GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.InRange(stream.BytesRead, Math.Max(0xC0, signatureOffset + 17), bytes.Length);
        Assert.InRange(stream.MaximumRequestedBytes, 1, 4096);
        Assert.Equal(0, stream.MetadataAccesses);
        Assert.False(stream.Closed);
    }

    /// <summary>A complete banner does not replace the minimum actual remaining-ROM extent.</summary>
    /// <param name="remainingLength">The real bytes available from the borrowed cursor.</param>
    [Theory]
    [InlineData(17)]
    [InlineData(191)]
    [InlineData(192)]
    public void MinimumExtentCountsObservedBytesFromCurrentCursor(int remainingLength)
    {
        const int prefixLength = 37;
        var bytes = CreateRom(prefixLength + remainingLength, prefixLength);
        using var stream = new GbaGaxProbeStream(bytes, 13, prefixLength);

        Assert.Equal(remainingLength >= 0xC0,
            GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.Equal(remainingLength, stream.BytesRead);
        Assert.Equal(0, stream.MetadataAccesses);
        Assert.False(stream.Closed);
    }

    /// <summary>Missing and independently corrupted banners remain unsupported through EOF.</summary>
    /// <param name="mutatedByte">The banner byte to change, or minus one for an absent banner.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(16)]
    public void MissingOrMutatedBannerIsRejected(int mutatedByte)
    {
        var bytes = CreateRom(12_289, mutatedByte < 0 ? -1 : 4090);
        if (mutatedByte >= 0)
        {
            bytes[4090 + mutatedByte] ^= 1;
        }
        using var stream = new GbaGaxProbeStream(bytes, 97);

        Assert.False(GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.Equal(bytes.Length, stream.BytesRead);
        Assert.InRange(stream.MaximumRequestedBytes, 1, 4096);
        Assert.Equal(0, stream.MetadataAccesses);
        Assert.False(stream.Closed);
    }

    /// <summary>A sufficient match stops before unrelated trailing bytes or their read failure.</summary>
    [Fact]
    public void SupportedPrefixStopsWithBoundedReads()
    {
        using var stream = new GbaGaxProbeStream(CreateRom(65_536, 0))
        {
            ReadFailure = new IOException("Trailing bytes must not be needed."),
            SuccessfulReadsBeforeFailure = 1
        };

        Assert.True(GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.InRange(stream.BytesRead, 0xC0, 4096);
        Assert.Equal(1, stream.ReadCalls);
        Assert.InRange(stream.MaximumRequestedBytes, 1, 4096);
        Assert.False(stream.Closed);
    }

    /// <summary>Earlier prefix bytes are not searched and the caller retains the advanced cursor.</summary>
    /// <param name="remainingBanner">Whether a second banner exists after the caller's initial cursor.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProbeBorrowsCurrentCursorWithoutRewinding(bool remainingBanner)
    {
        var bytes = CreateRom(512, 0);
        if (remainingBanner)
        {
            "GAX Sound Engine "u8.CopyTo(bytes.AsSpan(128));
        }
        using var stream = new GbaGaxProbeStream(bytes, initialOffset: 64);

        Assert.Equal(remainingBanner,
            GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.Equal(448, stream.BytesRead);
        Assert.Equal(0, stream.MetadataAccesses);
        Assert.False(stream.Closed);
        Assert.Equal(0, stream.DisposeCalls);
        Assert.Equal(-1, stream.ReadByte());
    }

    /// <summary>An already canceled token prevents source reads and never transfers cursor ownership.</summary>
    [Fact]
    public async Task CancellationBeforeReadPreservesTokenAndOwnership()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var stream = new GbaGaxProbeStream(CreateRom(192, 0));

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            GbaGaxCatalog.IsSupported(stream, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.Closed);
    }

    /// <summary>Cancellation raised by a read wins over both a successful match and an EOF rejection.</summary>
    /// <param name="length">The readable extent, including immediate EOF.</param>
    /// <param name="matching">Whether the returning read supplies a sufficient banner.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(192, true)]
    [InlineData(4096, false)]
    public async Task CancellationDuringReadPreventsReturn(int length, bool matching)
    {
        using var cancellation = new CancellationTokenSource();
        Task? canceled = null;
        using var stream = new GbaGaxProbeStream(CreateRom(length, matching ? 0 : -1))
        {
            AfterRead = _ => canceled = cancellation.CancelAsync()
        };

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            GbaGaxCatalog.IsSupported(stream, cancellation.Token));

        Assert.NotNull(canceled);
        await canceled;
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, stream.ReadCalls);
        Assert.False(stream.Closed);
    }

    /// <summary>A later source read failure propagates its exact object without closing the borrowed stream.</summary>
    [Fact]
    public void SourceFailurePropagatesUnchanged()
    {
        var expected = new IOException("Original ROM read failure.");
        using var stream = new GbaGaxProbeStream(CreateRom(512, -1), maximumRead: 7)
        {
            ReadFailure = expected,
            SuccessfulReadsBeforeFailure = 1
        };

        var actual = Assert.Throws<IOException>(() =>
            GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(7, stream.BytesRead);
        Assert.Equal(2, stream.ReadCalls);
        Assert.False(stream.Closed);
        Assert.Equal(0, stream.DisposeCalls);
    }

    /// <summary>Unreadable sources fail admission before any read and remain caller-owned.</summary>
    [Fact]
    public void UnreadableStreamIsRejectedBeforeReading()
    {
        using var stream = new GbaGaxProbeStream(CreateRom(192, 0), readable: false);

        Assert.Throws<ArgumentException>("rom", () =>
            GbaGaxCatalog.IsSupported(stream, TestContext.Current.CancellationToken));

        Assert.Equal(0, stream.ReadCalls);
        Assert.Equal(0, stream.MetadataAccesses);
        Assert.False(stream.Closed);
    }

    /// <summary>Creates an independent literal banner fixture without using the production signature constant.</summary>
    /// <param name="length">The fixture extent.</param>
    /// <param name="signatureOffset">The banner's offset, or minus one to omit it.</param>
    /// <returns>A zero-filled ROM with only the requested banner.</returns>
    private static byte[] CreateRom(int length, int signatureOffset)
    {
        var bytes = new byte[length];
        if (signatureOffset >= 0)
        {
            "GAX Sound Engine "u8.CopyTo(bytes.AsSpan(signatureOffset));
        }
        return bytes;
    }
}
