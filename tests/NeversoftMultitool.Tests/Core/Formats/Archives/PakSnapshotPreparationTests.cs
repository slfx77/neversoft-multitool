// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks bounded PAK wrapper coordinates, original-stream borrowing and ordered snapshot retirement.</summary>
public sealed class PakSnapshotPreparationTests
{
    /// <summary>Raw, Deflate and LZSS inputs retain exact coordinate bytes and the original table metadata.</summary>
    /// <param name="layout">The existing independently authored resident or companion fixture layout.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task PreparedCoordinatesPreserveLayoutsAndBorrowOriginals(int layout)
    {
        var first = new byte[200_003];
        new Random(229).NextBytes(first);
        byte[] second = [71, 72, 73, 74];
        var fixture = PakRetainedArchiveFixture.Pair(layout, first, second);
        var raw = layout is 4 or 5 ? PakRetainedArchiveFixture.Pair(3, first, second) : fixture;
        if (layout == 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(raw.Primary.AsSpan(384), PakRetainedArchiveFixture.DotLast);
        }
        using var primary = new SingleInputArchiveReadProbe(fixture.Primary);
        using var companion = fixture.Companion is null ? null : new SingleInputArchiveReadProbe(fixture.Companion);
        await using var prepared = new PakArchivePreparation(primary, fixture.Name);
        Assert.False(prepared.IsInitialized);
        Assert.Equal(0, primary.MaximumRead);
        prepared.Initialize(TestContext.Current.CancellationToken);
        prepared.Initialize(TestContext.Current.CancellationToken);
        Assert.True(prepared.IsArchive);
        var expectedCodec = layout switch
        {
            4 => PakArchive.PakWrapperCodec.Deflate,
            5 => PakArchive.PakWrapperCodec.Lzss,
            _ => PakArchive.PakWrapperCodec.None
        };
        Assert.Equal(expectedCodec, prepared.WrapperCodec);
        var primaryCoordinates = prepared.Data.GetPayloadStream();
        var companionData = prepared.GetCompanion(companion, TestContext.Current.CancellationToken);
        Assert.Same(companionData, prepared.GetCompanion(companion, TestContext.Current.CancellationToken));
        var companionCoordinates = companionData?.GetPayloadStream();
        Assert.Equal(raw.Primary, ReadCoordinates(primaryCoordinates));
        if (companionCoordinates is not null)
        {
            Assert.Equal(raw.Companion, ReadCoordinates(companionCoordinates));
            Assert.InRange(companion!.MaximumRead, 1, 64 * 1024);
        }
        if (layout is 4 or 5)
        {
            Assert.IsNotType<MemoryStream>(primaryCoordinates);
            Assert.IsNotType<MemoryStream>(companionCoordinates);
            Assert.False(primaryCoordinates.CanWrite);
            Assert.False(companionCoordinates!.CanWrite);
        }
        else
        {
            Assert.Same(primary, primaryCoordinates);
            Assert.Same(companion, companionCoordinates);
        }
        var entries = PakArchive.GetFileList(prepared, companion is not null);
        Assert.Equal(["assets/first.bin", "assets/second.bin"], entries.Select(static entry => entry.FullName));
        Assert.Equal([first.Length, second.Length], entries.Select(static entry => checked((int)entry.Size)));
        Assert.InRange(primary.MaximumRead, 1, 64 * 1024);
        Assert.Equal(fixture.Primary, primary.ToArray());
        Assert.Equal(fixture.Companion, companion?.ToArray());

        await prepared.DisposeAsync();
#pragma warning disable S6966 // Intentionally exercise the synchronous disposal bridge after async retirement.
        prepared.Dispose();
#pragma warning restore S6966

        Assert.False(primary.WasDisposed);
        Assert.False(companion?.WasDisposed ?? false);
        Assert.Throws<ObjectDisposedException>(() => prepared.Initialize(TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => _ = prepared.Data);
        Assert.Throws<ObjectDisposedException>(() => prepared.GetCompanion(companion, TestContext.Current.CancellationToken));
        if (layout is 4 or 5)
        {
            Assert.False(primaryCoordinates.CanRead);
            Assert.False(companionCoordinates!.CanRead);
        }
    }

    /// <summary>Non-table and invalid Deflate candidates preserve the original unsupported raw-coordinate verdict.</summary>
    /// <param name="kind">Whether the wrapper is valid but not a table, empty or malformed.</param>
    [Theory]
    [InlineData("non-table")]
    [InlineData("empty")]
    [InlineData("malformed")]
    public async Task RejectedSnapshotFallsBackToOriginalCoordinates(string kind)
    {
        byte[] encoded = kind switch
        {
            "non-table" => Compress("decoded, but not a PAK table"u8),
            "empty" => [0x03, 0x00],
            _ => [0xFF, 0xFF, 0xFF, 0xFF]
        };
        using var original = new SingleInputArchiveReadProbe(encoded);
        await using var prepared = new PakArchivePreparation(original, "fixture.pak.xen");

        prepared.Initialize(TestContext.Current.CancellationToken);

        Assert.False(prepared.IsArchive);
        Assert.Equal(PakArchive.PakWrapperCodec.None, prepared.WrapperCodec);
        Assert.Equal(encoded, prepared.Data.ReadAllBytes());
        Assert.Empty(PakArchive.GetFileList(prepared));
        await prepared.DisposeAsync();
        Assert.False(original.WasDisposed);
    }

    /// <summary>Opaque compressed tails are completely read while decoded primary and companion bytes remain exact.</summary>
    [Fact]
    public async Task DeflateCoordinatesRetainCompleteEncodedTailAdmission()
    {
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        var raw = PakRetainedArchiveFixture.Pair(3, [11, 12, 13], [21, 22, 23, 24]);
        BinaryPrimitives.WriteUInt32BigEndian(raw.Primary.AsSpan(384), PakRetainedArchiveFixture.DotLast);
        using var primary = new NestedPkrCapturedInputStream(WithTail(pair.Primary));
        using var companion = new NestedPkrCapturedInputStream(WithTail(pair.Companion!));
        await using var prepared = new PakArchivePreparation(primary, pair.Name);
        prepared.Initialize(TestContext.Current.CancellationToken);
        var companionData = prepared.GetCompanion(companion, TestContext.Current.CancellationToken);

        Assert.Equal(raw.Primary, ReadCoordinates(prepared.Data.GetPayloadStream()));
        Assert.Equal(raw.Companion, ReadCoordinates(companionData!.GetPayloadStream()));
        Assert.True(primary.BytesRead >= primary.Length);
        Assert.Equal(companion.Length, companion.BytesRead);
        Assert.InRange(primary.MaximumRequest, 1, 64 * 1024);
        Assert.InRange(companion.MaximumRequest, 1, 64 * 1024);
        await prepared.DisposeAsync();
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion.ReleaseAttempts);
    }

    /// <summary>A selected bad Deflate companion preserves the existing error and rejects changing its original occurrence.</summary>
    /// <param name="empty">Whether a complete empty Deflate block replaces malformed encoded bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BadCompanionRetainsDiagnosticAndOriginalBinding(bool empty)
    {
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        using var primary = new SingleInputArchiveReadProbe(pair.Primary);
        using var companion = new SingleInputArchiveReadProbe(WithTail(empty ? [0x03, 0x00] : [0xFF, 0xFF, 0xFF, 0xFF]));
        using var replacement = new SingleInputArchiveReadProbe(pair.Companion!);
        await using var prepared = new PakArchivePreparation(primary, pair.Name);
        prepared.Initialize(TestContext.Current.CancellationToken);

        var failure = Assert.Throws<InvalidDataException>(() => prepared.GetCompanion(companion, TestContext.Current.CancellationToken));

        Assert.Equal("PAK companion .pab did not inflate with the archive's deflate wrapper.", failure.Message);
        Assert.Throws<ArgumentException>(() => prepared.GetCompanion(replacement, TestContext.Current.CancellationToken));
        Assert.True(prepared.IsArchive);
        await prepared.DisposeAsync();
        Assert.False(primary.WasDisposed);
        Assert.False(companion.WasDisposed);
        Assert.False(replacement.WasDisposed);
    }

    /// <summary>Short companion stubs retain their absent-data meaning without attempting Deflate.</summary>
    [Fact]
    public async Task ShortCompanionStubRemainsBorrowedAndAbsent()
    {
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        using var primary = new SingleInputArchiveReadProbe(pair.Primary);
        using var companion = new SingleInputArchiveReadProbe(new byte[32]);
        await using var prepared = new PakArchivePreparation(primary, pair.Name);
        prepared.Initialize(TestContext.Current.CancellationToken);

        Assert.Null(prepared.GetCompanion(companion, TestContext.Current.CancellationToken));
        Assert.Null(prepared.GetCompanion(companion, TestContext.Current.CancellationToken));
        Assert.Equal(0, companion.MaximumRead);
        await prepared.DisposeAsync();
        Assert.False(companion.WasDisposed);
    }

    /// <summary>Marked partial-storage failures close admission and retain ordered cleanup for an explicit retry.</summary>
    /// <param name="companionFailure">Whether the marked failure occurs during companion rather than primary decoding.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedPreparationFailureRemainsRetryableWithoutClosingOriginals(bool companionFailure)
    {
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        using var pending = new RetainedZipRetirementStream([1, 2, 3], failures: 1);
        var pendingOwner = new MediaInputOwner(new ExploreArchiveOwner(pending));
        var expected = new NotSupportedException("Partial decoded storage must retire before the original input.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = pendingOwner;
        using var primary = companionFailure
            ? new NestedPkrCapturedInputStream(pair.Primary)
            : new NestedPkrCapturedInputStream(pair.Primary) { ReadFailure = expected, FailureOffset = 0 };
        using var companion = new NestedPkrCapturedInputStream(pair.Companion!) { ReadFailure = expected, FailureOffset = 0 };
        var prepared = new PakArchivePreparation(primary, pair.Name);
        Stream? privatePrimary = null;
        try
        {
            Exception actual;
            if (companionFailure)
            {
                prepared.Initialize(TestContext.Current.CancellationToken);
                privatePrimary = prepared.Data.GetPayloadStream();
                actual = Assert.Throws<NotSupportedException>(() => prepared.GetCompanion(companion, TestContext.Current.CancellationToken));
            }
            else
            {
                actual = Assert.Throws<NotSupportedException>(() => prepared.Initialize(TestContext.Current.CancellationToken));
            }
            Assert.Same(expected, actual);
            Assert.Same(prepared, actual.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Equal(0, pending.ReleaseAttempts);
            Assert.Throws<ObjectDisposedException>(() => prepared.Initialize(TestContext.Current.CancellationToken));
            Assert.Throws<ObjectDisposedException>(() => _ = prepared.Data);
            Assert.Throws<ObjectDisposedException>(() => prepared.GetCompanion(companion, TestContext.Current.CancellationToken));

            var cleanup = await Assert.ThrowsAsync<IOException>(async () => await prepared.DisposeAsync());

            Assert.Same(pending.Failure, cleanup);
            Assert.Same(prepared, cleanup.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Equal(1, pending.ReleaseAttempts);
            Assert.True(privatePrimary?.CanRead ?? true);
            Assert.Equal(0, primary.ReleaseAttempts);
            Assert.Equal(0, companion.ReleaseAttempts);
            await prepared.DisposeAsync();
            Assert.Equal(2, pending.ReleaseAttempts);
            Assert.False(privatePrimary?.CanRead ?? false);
            Assert.Equal(0, primary.ReleaseAttempts);
            Assert.Equal(0, companion.ReleaseAttempts);
        }
        finally
        {
            await prepared.DisposeAsync();
        }
    }

    /// <summary>The convenience factory preserves the original marked failure and exposes its retained holder for retry.</summary>
    [Fact]
    public async Task FailedConveniencePreparationRetainsCleanupWithoutAnImmediateRetry()
    {
        var pair = PakRetainedArchiveFixture.Pair(4, [11, 12, 13], [21, 22, 23, 24]);
        using var pending = new RetainedZipRetirementStream([1, 2, 3], failures: 1);
        var expected = new NotSupportedException("Partial wrapper storage is still owned.");
        expected.Data["SeekableInputSnapshot.InputRetirement"] = new MediaInputOwner(new ExploreArchiveOwner(pending));
        using var source = new NestedPkrCapturedInputStream(pair.Primary) { ReadFailure = expected, FailureOffset = 0 };

        var actual = Assert.Throws<NotSupportedException>(() => PakArchive.Prepare(source, pair.Name));

        Assert.Same(expected, actual);
        Assert.Equal(0, pending.ReleaseAttempts);
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        try
        {
            var cleanup = await Assert.ThrowsAsync<IOException>(async () => await retained.DisposeAsync());
            Assert.Same(pending.Failure, cleanup);
            Assert.Equal(1, pending.ReleaseAttempts);
            Assert.Equal(0, source.ReleaseAttempts);
            await retained.DisposeAsync();
            Assert.Equal(2, pending.ReleaseAttempts);
            Assert.Equal(0, source.ReleaseAttempts);
        }
        finally
        {
            await retained.DisposeAsync();
        }
    }

    /// <summary>Reads exact retained coordinates without taking ownership of their borrowed cursor.</summary>
    /// <param name="stream">The raw, snapshot or legacy array-backed coordinate view.</param>
    /// <returns>The complete independently compared synthetic coordinate bytes.</returns>
    private static byte[] ReadCoordinates(Stream stream)
    {
        stream.Position = 0;
        var bytes = new byte[checked((int)stream.Length)];
        for (var offset = 0; offset < bytes.Length; offset += 64 * 1024)
        {
            stream.ReadExactly(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
        }
        Assert.Equal(-1, stream.ReadByte());
        return bytes;
    }

    /// <summary>Creates an independent headerless Deflate wrapper for a rejected non-table fixture.</summary>
    /// <param name="raw">The expected decoded bytes.</param>
    /// <returns>The complete independent encoded bytes.</returns>
    private static byte[] Compress(ReadOnlySpan<byte> raw)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw);
        }
        return output.ToArray();
    }

    /// <summary>Adds enough opaque encoded bytes to exceed Deflate read-ahead while retaining the old suffix allowance.</summary>
    /// <param name="encoded">The independently compressed wrapper.</param>
    /// <returns>The encoded wrapper followed by an uninterpreted fixed suffix.</returns>
    private static byte[] WithTail(byte[] encoded)
    {
        var bytes = new byte[encoded.Length + 70_001];
        encoded.CopyTo(bytes, 0);
        bytes.AsSpan(encoded.Length).Fill(0xD3);
        return bytes;
    }
}
