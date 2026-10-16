// SPDX-License-Identifier: 0BSD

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

/// <summary>Checks physical Deflate PAK/PAB admission, bounded decoded storage and original-source ownership.</summary>
public sealed class PhysicalPakDeflateSnapshotTests
{
    private static readonly string[] EntryNames = ["assets/first.bin", "assets/second.bin"];
    private static readonly byte[] FirstBytes = [11, 12, 13];
    private static readonly byte[] SecondBytes = [21, 22, 23, 24];

    /// <summary>Physical identity and exact decoded members survive renamed originals, using private file coordinates.</summary>
    /// <returns>Completion after archive retirement closes captured handles without invalidating prepared members.</returns>
    [Fact]
    public async Task CapturesBothOriginalsAndRetainsMembersAfterArchiveRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var first = new byte[180_001];
        var second = new byte[240_003];
        new Random(29).NextBytes(first);
        new Random(31).NextBytes(second);
        var fixture = PakRetainedArchiveFixture.Pair(4, first, second);
        var replacement = PakRetainedArchiveFixture.Pair(4, FirstBytes, SecondBytes);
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
                primary = OpenTestHandle(suppliedPath);
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + fixture.Name));
                File.WriteAllBytes(suppliedPath, replacement.Primary);
                return primary;
            }, null, suppliedPath =>
            {
                Assert.Equal(companionPath, suppliedPath);
                companionOpens++;
                companion = OpenTestHandle(suppliedPath);
                File.Move(suppliedPath, Path.Combine(directory.Path, "original-" + Path.GetFileName(companionPath)));
                File.WriteAllBytes(suppliedPath, replacement.Companion!);
                return companion;
            });
            var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
            Assert.NotNull(primary);
            Assert.NotNull(companion);
            Assert.Equal(fixture.Name, archive.DisplayPath);
            Assert.Equal(path, archive.ContainerPath);
            Assert.Equal(0, archive.NestingDepth);
            Assert.Null(archive.Parent);
            Assert.Equal(ArchiveAssetType.Pak, archive.Type);
            Assert.Equal(EntryNames, archive.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { fixture.FirstOffset, fixture.SecondOffset },
                archive.Entries.Select(static entry => entry.Offset));
            Assert.Equal(new long[] { first.Length, second.Length },
                archive.Entries.Select(static entry => entry.Size));
            Assert.All(archive.Entries, static entry => Assert.True(entry.IsCompressed));
            Assert.All(archive.Entries, static entry => Assert.False(entry.InCompanion));
            var primaryCoordinates = GetFileCoordinates(archive, "_primary");
            var companionCoordinates = GetFileCoordinates(archive, "_companion");
            Assert.Equal(fixture.FirstOffset, primaryCoordinates.Length);
            Assert.Equal(first.Length + second.Length, companionCoordinates.Length);
            Assert.Equal(first, archive.ReadEntry(archive.Entries[0]));
            Assert.Equal(second, archive.ReadEntry(archive.Entries[1]));
            await using var firstMember = archive.OpenRead(archive.Entries[0], token);
            await using var secondMember = archive.OpenRead(archive.Entries[1], token);
            Assert.Equal(1, primaryOpens);
            Assert.Equal(1, companionOpens);
            Assert.False(primary.IsClosed);
            Assert.False(companion.IsClosed);
            Assert.Equal(replacement.Primary, await File.ReadAllBytesAsync(path, token));
            Assert.Equal(replacement.Companion, await File.ReadAllBytesAsync(companionPath, token));

            archive.Dispose();

            Assert.True(primary.IsClosed);
            Assert.True(companion.IsClosed);
            Assert.False(primaryCoordinates.CanRead);
            Assert.False(companionCoordinates.CanRead);
            await AssertMemberAsync(firstMember, first, token);
            await AssertMemberAsync(secondMember, second, token);
            Assert.Throws<ObjectDisposedException>(() => archive.ReadEntry(archive.Entries[0]));
            Assert.Throws<ObjectDisposedException>(() => archive.OpenRead(archive.Entries[1], token));
        }
        finally
        {
            companion?.Dispose();
            primary?.Dispose();
        }
    }

    /// <summary>Malformed selected PAB bytes preserve direct failure and public null-admission behavior.</summary>
    /// <param name="directFactory">Whether to inspect the direct factory's original exception instead of public rejection.</param>
    /// <returns>Completion after both captured originals close and the primary can be opened exclusively.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedCompanionRetiresBothCapturedHandles(bool directFactory)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(4, FirstBytes, SecondBytes);
        var path = Path.Combine(directory.Path, fixture.Name);
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(companionPath, Enumerable.Repeat((byte)255, 80).ToArray(), token);
        using var primary = OpenTestHandle(path);
        using var companion = OpenTestHandle(companionPath);
        if (directFactory)
        {
            var failure = Assert.Throws<InvalidDataException>(() =>
                FileArchiveFileSystem.OpenPakWithListing(path, _ => primary, _ => companion));
            Assert.Equal("PAK companion .pab did not inflate with the archive's deflate wrapper.", failure.Message);
        }
        else
        {
            using var archive = ArchiveFileSystem.TryOpen(path, _ => primary, null, _ => companion);
            Assert.Null(archive);
        }
        Assert.True(primary.IsClosed);
        Assert.True(companion.IsClosed);
        await using var primaryExclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await using var companionExclusive = new FileStream(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Historical short companions stay absent while resident Deflate members remain readable.</summary>
    /// <param name="stubSize">The lower or upper boundary of the existing at-most-32-byte stub rule.</param>
    /// <returns>Completion after reading both original decoded resident payloads.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task LockedShortCompanionIsNeverOpened(int stubSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "resident.pak.xen");
        var raw = PakRetainedArchiveFixture.Stored(true, true,
            (EntryNames[0], PakRetainedArchiveFixture.QbType, 0u, FirstBytes),
            (EntryNames[1], PakRetainedArchiveFixture.QbType, 0u, SecondBytes));
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, Deflate(raw), token);
        await File.WriteAllBytesAsync(companionPath, new byte[stubSize], token);
        await using var locked = new FileStream(companionPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var companionOpens = 0;
        using var openedArchive = ArchiveFileSystem.TryOpen(path, OpenTestHandle, null, _ =>
        {
            companionOpens++;
            throw new IOException("A historical stub must remain unopened.");
        });
        var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
        Assert.Equal(0, companionOpens);
        Assert.All(archive.Entries, static entry => Assert.False(entry.IsCompressed));
        Assert.Equal(FirstBytes, archive.ReadEntry(archive.Entries[0]));
        Assert.Equal(SecondBytes, archive.ReadEntry(archive.Entries[1]));
        await using var member = archive.OpenRead(archive.Entries[1], token);
        await AssertMemberAsync(member, SecondBytes, token);
    }

    /// <summary>An original PAB opener failure retires the already prepared primary snapshot and captured handle.</summary>
    /// <returns>Completion after the original failure propagates and exclusive primary access is restored.</returns>
    [Fact]
    public async Task CompanionOpenFailureRetiresPreparedPrimary()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = PakRetainedArchiveFixture.Pair(4, FirstBytes, SecondBytes);
        var path = Path.Combine(directory.Path, fixture.Name);
        await File.WriteAllBytesAsync(path, fixture.Primary, token);
        await File.WriteAllBytesAsync(PakArchive.GetPabPath(path), fixture.Companion!, token);
        using var primary = OpenTestHandle(path);
        var failure = new IOException("The selected original PAB could not open.");
        var companionOpens = 0;

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenPakWithListing(path,
            _ => primary, _ =>
            {
                companionOpens++;
                throw failure;
            }));

        Assert.Same(failure, actual);
        Assert.Equal(1, companionOpens);
        Assert.True(primary.IsClosed);
        await using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Checks that the actual filesystem retains file coordinates rather than decoded container arrays.</summary>
    /// <param name="archive">The admitted physical Deflate filesystem.</param>
    /// <param name="name">The existing primary or companion coordinate field.</param>
    /// <returns>The retained bounded file cursor, borrowed only until archive retirement.</returns>
    private static ReadOnlyFileRangeStream GetFileCoordinates(CapturedArchiveFileSystem archive, string name)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        return Assert.IsType<ReadOnlyFileRangeStream>(
            typeof(CapturedArchiveFileSystem).GetField(name, flags)!.GetValue(archive));
    }

    /// <summary>Reads and seeks one prepared member independently of its former archive and naming paths.</summary>
    /// <param name="member">The owning member snapshot that remains open.</param>
    /// <param name="expected">The independently chosen original payload.</param>
    /// <param name="token">The test cancellation token.</param>
    /// <returns>Completion after exact bytes, EOF and an independent backward seek are checked.</returns>
    private static async Task AssertMemberAsync(Stream member, byte[] expected, CancellationToken token)
    {
        var bytes = new byte[expected.Length];
        await member.ReadExactlyAsync(bytes, token);
        Assert.Equal(expected, bytes);
        Assert.Equal(0, await member.ReadAsync(new byte[1], token));
        member.Position = expected.Length / 2;
        Assert.Equal(expected[expected.Length / 2], member.ReadByte());
    }

    /// <summary>Independently encodes a resident table without invoking the production wrapper code.</summary>
    /// <param name="raw">The complete independently authored resident PAK.</param>
    /// <returns>The synthetic headerless Deflate input.</returns>
    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressor.Write(raw);
        }
        return output.ToArray();
    }

    /// <summary>Allows replacing the filename while preserving the exact opened synthetic input.</summary>
    /// <param name="path">The original physical primary or companion.</param>
    /// <returns>The real handle transferred to the admission owner.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
