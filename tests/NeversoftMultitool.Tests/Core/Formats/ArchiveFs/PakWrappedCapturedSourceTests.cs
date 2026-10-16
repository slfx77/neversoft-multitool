using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks private LZSS coordinates and wrapped-empty admission against captured physical sources.</summary>
public sealed class PakWrappedCapturedSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13];
    private static readonly byte[] SecondBytes = [21, 22, 23, 24];

    /// <summary>LZSS preserves original primary and PAB bytes in file coordinates after both naming paths change.</summary>
    /// <param name="layout">Five for the bounded all-literal LZSS snapshot route.</param>
    [Theory]
    [InlineData(5)]
    public async Task CapturedCoordinatesKeepOriginalInputsAfterBothPathsChange(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(layout, FirstBytes, SecondBytes);
        var replacement = PakRetainedArchiveFixture.Pair(layout, [91, 92, 93, 94, 95], [81, 82]);
        var path = Path.Combine(directory.Path, fixture.Name);
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(companionPath, fixture.Companion!, token);
        var primaryOpens = 0;
        var companionOpens = 0;
        SafeFileHandle? primary = null;
        SafeFileHandle? companion = null;
        try
        {
            using var openedArchive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                primaryOpens++;
                var opened = OpenTestHandle(suppliedPath);
                primary = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + fixture.Name));
                File.WriteAllBytes(suppliedPath, replacement.Primary);
                return opened;
            }, null, suppliedPath =>
            {
                Assert.Equal(companionPath, suppliedPath);
                companionOpens++;
                var opened = OpenTestHandle(suppliedPath);
                companion = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + Path.GetFileName(companionPath)));
                File.WriteAllBytes(suppliedPath, replacement.Companion!);
                return opened;
            });
            var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
            Assert.NotNull(primary);
            Assert.NotNull(companion);
            Assert.Equal(ArchiveAssetType.Pak, archive.Type);
            Assert.Equal(["assets/first.bin", "assets/second.bin"],
                archive.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { fixture.FirstOffset, fixture.SecondOffset },
                archive.Entries.Select(static entry => entry.Offset));
            Assert.All(archive.Entries, static entry => Assert.True(entry.IsCompressed));
            Assert.All(archive.Entries, static entry => Assert.False(entry.InCompanion));
            await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
            await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
            var coordinates = GetFileCoordinates(archive);
            Assert.False(coordinates.Primary.CanWrite);
            Assert.False(coordinates.Companion.CanWrite);

            await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
            await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);

            Assert.Equal(1, primaryOpens);
            Assert.Equal(1, companionOpens);
            Assert.Equal(replacement.Primary, await File.ReadAllBytesAsync(path, token));
            Assert.Equal(replacement.Companion, await File.ReadAllBytesAsync(companionPath, token));
            Assert.False(primary.IsClosed);
            Assert.False(companion.IsClosed);
            archive.Dispose();
            Assert.True(primary.IsClosed);
            Assert.True(companion.IsClosed);
            Assert.False(coordinates.Primary.CanRead);
            Assert.False(coordinates.Companion.CanRead);
        }
        finally
        {
            companion?.Dispose();
            primary?.Dispose();
        }
    }

    /// <summary>Prepared member cursors retain separate positions and exact bytes after their physical archive retires.</summary>
    /// <param name="layout">The bounded LZSS wrapper route.</param>
    [Theory]
    [InlineData(5)]
    public async Task IndependentMembersSurvivePhysicalSnapshotRetirement(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(layout, FirstBytes, SecondBytes);
        var path = Path.Combine(directory.Path, fixture.Name);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(PakArchive.GetPabPath(path), fixture.Companion!, token);
        using var openedArchive = ArchiveFileSystem.TryOpen(path);
        var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
        var coordinates = GetFileCoordinates(archive);
        await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
        await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
        await using var first = archive.OpenRead(archive.Entries[0], token);
        await using var second = archive.OpenRead(archive.Entries[1], token);
        Assert.Equal(FirstBytes[0], first.ReadByte());
        Assert.Equal(0, second.Position);

        archive.Dispose();

        Assert.False(coordinates.Primary.CanRead);
        Assert.False(coordinates.Companion.CanRead);
        var remaining = new byte[FirstBytes.Length - 1];
        await first.ReadExactlyAsync(remaining, token);
        Assert.Equal(FirstBytes.AsSpan(1).ToArray(), remaining);
        var actualSecond = new byte[SecondBytes.Length];
        await second.ReadExactlyAsync(actualSecond, token);
        Assert.Equal(SecondBytes, actualSecond);
        Assert.Equal(0, await second.ReadAsync(new byte[1], token));
    }

    /// <summary>Missing and historical short companions remain unopened while resident LZSS coordinates retain both original payloads.</summary>
    /// <param name="stubSize">Minus one for no companion file, or its historical zero-through-32-byte stub extent.</param>
    /// <returns>Completion after the captured physical source supplies both exact resident members.</returns>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(32)]
    public async Task MissingAndHistoricalCompanionsStayUnopened(int stubSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "resident.pak.xen");
        var raw = PakRetainedArchiveFixture.Stored(true, true,
            ("assets/first.bin", PakRetainedArchiveFixture.QbType, 0u, FirstBytes),
            ("assets/second.bin", PakRetainedArchiveFixture.QbType, 0u, SecondBytes));
        await File.WriteAllBytesAsync(path, WrapEmpty(raw, false), token);
        var companionPath = PakArchive.GetPabPath(path);
        if (stubSize >= 0)
        {
            await File.WriteAllBytesAsync(companionPath, new byte[stubSize], token);
        }
        using var locked = stubSize >= 0
            ? new FileStream(companionPath, FileMode.Open, FileAccess.Read, FileShare.None)
            : null;
        var companionOpens = 0;
        using var opened = ArchiveFileSystem.TryOpen(path, OpenTestHandle, null, _ =>
        {
            companionOpens++;
            throw new IOException("Historical LZSS stubs must remain unopened.");
        });
        var archive = Assert.IsType<CapturedArchiveFileSystem>(opened);

        Assert.Equal(0, companionOpens);
        Assert.All(archive.Entries, entry => Assert.False(entry.IsCompressed));
        await AssertBothReadApisAsync(archive, archive.Entries[0], FirstBytes, token);
        await AssertBothReadApisAsync(archive, archive.Entries[1], SecondBytes, token);
    }

    /// <summary>Wrapped zero-byte placeholders retain the existing null admission result and close the captured primary.</summary>
    /// <param name="deflate">Whether to independently encode Deflate instead of literal LZSS.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrappedEmptyListingReturnsNullAndRetiresCapturedHandle(bool deflate)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var raw = PakRetainedArchiveFixture.Stored(true, true,
            ("assets/empty.bin", PakRetainedArchiveFixture.QbType, 0u, []));
        var path = Path.Combine(directory.Path, "empty.pak.xen");
        await File.WriteAllBytesAsync(path, WrapEmpty(raw, deflate), token);
        using var captured = OpenTestHandle(path);
        var opens = 0;
        using var archive = ArchiveFileSystem.TryOpen(path, _ =>
        {
            opens++;
            return captured;
        }, null, null);

        Assert.Null(archive);
        Assert.Equal(1, opens);
        Assert.True(captured.IsClosed);
        await using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Checks the actual retained primary and PAB coordinates instead of a weak container-sized array.</summary>
    /// <param name="archive">The actual wrapped filesystem containing private decoded file streams.</param>
    /// <returns>The two borrowed coordinate streams, valid until archive retirement.</returns>
    private static (ReadOnlyFileRangeStream Primary, ReadOnlyFileRangeStream Companion) GetFileCoordinates(
        CapturedArchiveFileSystem archive)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var primary = Assert.IsType<ReadOnlyFileRangeStream>(
            typeof(CapturedArchiveFileSystem).GetField("_primary", flags)!.GetValue(archive));
        var companion = Assert.IsType<ReadOnlyFileRangeStream>(
            typeof(CapturedArchiveFileSystem).GetField("_companion", flags)!.GetValue(archive));
        return (primary, companion);
    }

    /// <summary>Independently wraps only the bounded empty-table fixture without calling production encoders.</summary>
    /// <param name="raw">The existing independently authored zero-byte-placeholder table.</param>
    /// <param name="deflate">Whether to use headerless Deflate instead of literal LZSS.</param>
    /// <returns>The original encoded wrapper bytes.</returns>
    private static byte[] WrapEmpty(byte[] raw, bool deflate)
    {
        using var output = new MemoryStream();
        if (deflate)
        {
            using (var compressor = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                compressor.Write(raw);
            }
        }
        else
        {
            for (var index = 0; index < raw.Length; index += 8)
            {
                output.WriteByte(255);
                output.Write(raw, index, Math.Min(8, raw.Length - index));
            }
        }
        return output.ToArray();
    }

    /// <summary>Checks original decoded bytes through the filesystem's array and independent snapshot cursor APIs.</summary>
    /// <param name="archive">The owner-backed wrapped filesystem.</param>
    /// <param name="entry">The original table occurrence.</param>
    /// <param name="expected">The independently chosen member bytes.</param>
    /// <param name="token">The test cancellation token for asynchronous cursor reads.</param>
    private static async Task AssertBothReadApisAsync(IArchiveFileSystem archive, ArchiveEntry entry,
        byte[] expected, CancellationToken token)
    {
        Assert.Equal(expected, archive.ReadEntry(entry));
        await using var input = archive.OpenRead(entry, token);
        var bytes = new byte[expected.Length];
        await input.ReadExactlyAsync(bytes, token);
        Assert.Equal(expected, bytes);
        Assert.Equal(0, await input.ReadAsync(new byte[1], token));
    }

    /// <summary>Allows replacing a synthetic filename while the factory retains its exact original bytes.</summary>
    /// <param name="path">The tiny original primary or companion.</param>
    /// <returns>The real captured handle consumed by the factory.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
