using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks one captured JAMDAT header and ordered original chunks through listing, repeated reads and retirement.</summary>
public sealed class JamdatCapturedFileSourceTests
{
    private static readonly string[] ChunkNames = ["game.1", "game.2"];
    private static readonly string[] MemberNames = ["member_000.bin", "member_001.bin"];
    private static readonly string[] PrerequisiteRetryOrder = ["pending-chunk", "pending-chunk"];

    /// <summary>Both chunk sizes select original companions once and read those captures after all source names disappear.</summary>
    /// <param name="chunkSize">The original header-selected physical chunk size.</param>
    /// <param name="memberSize">The independent size of both members, crossing the selected chunk boundaries.</param>
    [Theory]
    [InlineData(4096, 6000)]
    [InlineData(16384, 18000)]
    public async Task ReplacedHeaderAndChunkPathsPreserveOriginalListingAndRepeatedReads(int chunkSize, int memberSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, chunkSize, memberSize, token);
        var replacement = JamdatArchiveFixture.Build(chunkSize == 4096 ? 16384 : 4096, 100);
        var primaryOpens = 0;
        var openedNames = new List<string>();
        var chunks = new List<FileStream>();
        SafeFileHandle? primary = null;
        try
        {
            using var openedArchive = ArchiveFileSystem.TryOpen(fixture.Path, suppliedPath =>
            {
                Assert.Equal(fixture.Path, suppliedPath);
                primaryOpens++;
                var opened = OpenTestHandle(suppliedPath);
                primary = opened;
                File.Move(suppliedPath, Path.Combine(directory.Path, "captured-primary.bin"));
                File.WriteAllBytes(suppliedPath, replacement);
                return opened;
            }, suppliedPath =>
            {
                var name = Path.GetFileName(suppliedPath);
                openedNames.Add(name);
                var opened = new FileStream(suppliedPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete);
                chunks.Add(opened);
                File.Move(suppliedPath, Path.Combine(directory.Path, "captured-" + name + ".bin"));
                var changed = new byte[checked((int)opened.Length)];
                changed.AsSpan().Fill(0xEE);
                File.WriteAllBytes(suppliedPath, changed);
                opened.Position = opened.Length;
                return opened;
            }, null);
            var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
            Assert.NotNull(primary);
            Assert.Equal(ArchiveAssetType.Jamdat, archive.Type);
            Assert.Equal(1, primaryOpens);
            Assert.Equal(ChunkNames, openedNames);
            Assert.Equal(MemberNames, archive.Entries.Select(static entry => entry.FullName));
            Assert.Equal(new long[] { JamdatArchiveFixture.HeaderLength, JamdatArchiveFixture.HeaderLength + memberSize },
                archive.Entries.Select(static entry => entry.Offset));
            Assert.All(archive.Entries, entry => Assert.Equal(memberSize, entry.Size));
            Assert.All(archive.Entries, static entry => Assert.False(entry.IsCompressed));
            await AssertBothReadApisAsync(archive, archive.Entries[0], ExpectedPayload(memberSize, 1), token);
            await AssertBothReadApisAsync(archive, archive.Entries[1], ExpectedPayload(memberSize, 2), token);
            Assert.Equal(replacement, await File.ReadAllBytesAsync(fixture.Path, token));
            File.Delete(fixture.Path);
            foreach (var name in ChunkNames)
            {
                File.Delete(Path.Combine(directory.Path, name));
            }
            await AssertBothReadApisAsync(archive, archive.Entries[1], ExpectedPayload(memberSize, 2), token);
            await AssertBothReadApisAsync(archive, archive.Entries[0], ExpectedPayload(memberSize, 1), token);

            Assert.Equal(1, primaryOpens);
            Assert.Equal(ChunkNames, openedNames);
            Assert.False(primary.IsClosed);
            Assert.All(chunks, static chunk => Assert.True(chunk.CanRead));
            archive.Dispose();
            Assert.True(primary.IsClosed);
            Assert.All(chunks, static chunk => Assert.False(chunk.CanRead));
        }
        finally
        {
            foreach (var chunk in chunks)
            {
                await chunk.DisposeAsync();
            }
            primary?.Dispose();
        }
    }

    /// <summary>A captured member owns its bytes after the filesystem and every original chunk are retired.</summary>
    /// <param name="chunkSize">The original physical chunk size.</param>
    /// <param name="memberSize">A member crossing at least one numeric chunk boundary.</param>
    [Theory]
    [InlineData(4096, 6000)]
    [InlineData(16384, 18000)]
    public async Task OpenedMemberSurvivesFileSystemRetirement(int chunkSize, int memberSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, chunkSize, memberSize, token);
        using var archive = FileArchiveFileSystem.OpenJamdatWithListing(fixture.Path);
        await using var member = archive.OpenRead(archive.Entries[1], token);
        Assert.Equal(memberSize, member.Length);
        Assert.Equal(2, member.ReadByte());

        archive.Dispose();
        for (var offset = 0; offset < fixture.Data.Length; offset += chunkSize)
        {
            File.Delete(Path.Combine(directory.Path, $"game.{offset / chunkSize}"));
        }

        var remaining = new byte[memberSize - 1];
        await member.ReadExactlyAsync(remaining, token);
        Assert.Equal(ExpectedPayload(memberSize - 1, 2), remaining);
        Assert.Equal(-1, member.ReadByte());
        Assert.Equal(memberSize - 1, member.Seek(-1, SeekOrigin.End));
        Assert.Equal(2, member.ReadByte());
    }

    /// <summary>A later chunk opener failure preserves its exact exception after earlier captures and the primary retire.</summary>
    [Fact]
    public async Task LaterChunkOpenFailureReleasesEarlierCapturedSources()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, 4096, 6000, token);
        using var primary = OpenTestHandle(fixture.Path);
        using var earlier = ChunkInput(fixture.Data, 1);
        var failure = new IOException("Opening the second selected original chunk failed.");
        var openedNames = new List<string>();

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenJamdatWithListing(fixture.Path,
            _ => primary, suppliedPath =>
            {
                openedNames.Add(Path.GetFileName(suppliedPath));
                return openedNames.Count == 1 ? earlier : throw failure;
            }));

        Assert.Same(failure, actual);
        Assert.Equal(ChunkNames, openedNames);
        Assert.True(earlier.Closed);
        Assert.Equal(1, earlier.DisposeAttempts);
        Assert.True(primary.IsClosed);
        await using var exclusive = new FileStream(fixture.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>A marked later opener failure retains its pending work ahead of all earlier captured source retirement.</summary>
    [Fact]
    public async Task MarkedLaterOpenFailureRetainsCapturedSourcesThroughPrerequisiteRetry()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, 4096, 6000, token);
        using var primary = OpenTestHandle(fixture.Path);
        using var earlier = ChunkInput(fixture.Data, 1);
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("pending-chunk", order, failures: 1);
        var failure = new IOException("The second selected chunk opener left input pending.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        var openedNames = new List<string>();

        var actual = Assert.Throws<IOException>(() => ArchiveFileSystem.TryOpen(fixture.Path, _ => primary,
            suppliedPath =>
            {
                openedNames.Add(Path.GetFileName(suppliedPath));
                return openedNames.Count == 1 ? earlier : throw failure;
            }, null));

        Assert.Same(failure, actual);
        Assert.Equal(ChunkNames, openedNames);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(0, prerequisite.Attempts);
        Assert.Equal(0, earlier.DisposeAttempts);
        Assert.False(primary.IsClosed);
        Assert.Same(prerequisite.Failure,
            await Assert.ThrowsAsync<IOException>(() => retirement.DisposeAsync().AsTask()));
        Assert.Equal(0, earlier.DisposeAttempts);
        Assert.False(primary.IsClosed);

        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        Assert.Equal(PrerequisiteRetryOrder, order);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.True(earlier.Closed);
        Assert.Equal(1, earlier.DisposeAttempts);
        Assert.True(primary.IsClosed);
    }

    /// <summary>A failed original chunk close leaves later chunks and primary retained while read admission stays closed.</summary>
    [Fact]
    public async Task ChunkCleanupFailureRetriesBeforeLaterChunksAndPrimary()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, 4096, 6000, token);
        using var primary = OpenTestHandle(fixture.Path);
        var cleanupFailure = new IOException("The first captured chunk is still retiring.");
        using var earlier = ChunkInput(fixture.Data, 1);
        earlier.DisposeFailure = cleanupFailure;
        using var later = ChunkInput(fixture.Data, 2);
        using var openedArchive = FileArchiveFileSystem.OpenJamdatWithListing(fixture.Path, _ => primary,
            suppliedPath => Path.GetFileName(suppliedPath) == "game.1" ? earlier : later);
        var archive = Assert.IsType<CapturedArchiveFileSystem>(openedArchive);
        await AssertBothReadApisAsync(archive, archive.Entries[0], ExpectedPayload(6000, 1), token);

        Assert.Same(cleanupFailure, Assert.Throws<IOException>(archive.Dispose));

        Assert.Equal(1, earlier.DisposeAttempts);
        Assert.False(earlier.Closed);
        Assert.Equal(0, later.DisposeAttempts);
        Assert.False(primary.IsClosed);
        AssertReadAdmissionClosed(archive, archive.Entries[0], token);
        archive.Dispose();
        archive.Dispose();
        Assert.Equal(2, earlier.DisposeAttempts);
        Assert.True(earlier.Closed);
        Assert.Equal(1, later.DisposeAttempts);
        Assert.True(later.Closed);
        Assert.True(primary.IsClosed);
        AssertReadAdmissionClosed(archive, archive.Entries[0], token);
    }

    /// <summary>A table read failure remains primary when captured chunk cleanup fails and needs explicit retirement retry.</summary>
    [Fact]
    public async Task OriginalReadFailurePreservesCleanupDiagnosticAndCapturedSources()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await WriteTableSpanningChunkFixtureAsync(directory.Path, token);
        using var primary = OpenTestHandle(fixture.Path);
        var readFailure = new IOException("Reading the original table across its first companion failed.");
        var cleanupFailure = new IOException("Closing the original first companion failed.");
        using var earlier = new NdsStreamingTestInput(fixture.Data.AsSpan(4096, 4096).ToArray(), 4096)
        {
            ReadFailure = readFailure,
            FailureOffset = 31,
            DisposeFailure = cleanupFailure
        };
        using var later = ChunkInput(fixture.Data, 2);
        var openedNames = new List<string>();

        var actual = Assert.Throws<IOException>(() => FileArchiveFileSystem.OpenJamdatWithListing(fixture.Path,
            _ => primary, suppliedPath =>
            {
                openedNames.Add(Path.GetFileName(suppliedPath));
                return openedNames.Count == 1 ? earlier : later;
            }));

        Assert.Same(readFailure, actual);
        Assert.Same(cleanupFailure, actual.Data["FileArchiveFileSystem.JamdatInputCleanupFailure"]);
        Assert.Equal(ChunkNames, openedNames);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(1, earlier.DisposeAttempts);
        Assert.False(earlier.Closed);
        Assert.Equal(0, later.DisposeAttempts);
        Assert.False(primary.IsClosed);

        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        Assert.Equal(2, earlier.DisposeAttempts);
        Assert.True(earlier.Closed);
        Assert.Equal(1, later.DisposeAttempts);
        Assert.True(later.Closed);
        Assert.True(primary.IsClosed);
        Assert.Same(readFailure, actual);
        Assert.Same(cleanupFailure, actual.Data["FileArchiveFileSystem.JamdatInputCleanupFailure"]);
    }

    /// <summary>Non-first chunks and noncanonical root names keep their existing rejection without opening a captured source.</summary>
    /// <param name="name">The ordinary continuation name or a noncanonical numeric alias.</param>
    [Theory]
    [InlineData("game.1")]
    [InlineData("game.00")]
    public async Task NoncanonicalRootReturnsNullWithoutInvokingInjectedOpeners(string name)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = await JamdatArchiveFixture.WriteAsync(directory.Path, 4096, 6000, token);
        var path = Path.Combine(directory.Path, name);
        if (name == "game.00")
        {
            await File.WriteAllBytesAsync(path, fixture.Data.AsMemory(0, 4096), token);
        }
        var primaryOpens = 0;
        var chunkOpens = 0;
        using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
        {
            primaryOpens++;
            return OpenTestHandle(suppliedPath);
        }, suppliedPath =>
        {
            chunkOpens++;
            return new FileStream(suppliedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }, null);

        Assert.Null(archive);
        Assert.Equal(0, primaryOpens);
        Assert.Equal(0, chunkOpens);
    }

    /// <summary>Writes an independent 1,040-member table crossing the first 4 KiB boundary and three chunks in total.</summary>
    /// <param name="directory">The isolated synthetic input directory.</param>
    /// <param name="token">Cancels publication of the three original chunks.</param>
    /// <returns>The original game.0 name and exact 11,450-byte independently authored bundle.</returns>
    private static async Task<(string Path, byte[] Data)> WriteTableSpanningChunkFixtureAsync(string directory,
        CancellationToken token)
    {
        const int count = 1040;
        const int tableEnd = 10 + 4 * count;
        var data = new byte[tableEnd + 7 * count];
        BinaryPrimitives.WriteInt32BigEndian(data, 4096);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        data[8] = 0x21;
        data[9] = 0x10;
        for (var index = 0; index < count; index++)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(10 + 4 * index), tableEnd + 7 * index);
        }
        for (var offset = 0; offset < data.Length; offset += 4096)
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, $"game.{offset / 4096}"),
                data.AsMemory(offset, Math.Min(4096, data.Length - offset)), token);
        }
        return (Path.Combine(directory, "game.0"), data);
    }

    /// <summary>Supplies one immutable original chunk using the existing bounded short-read and cleanup observer.</summary>
    /// <param name="data">The fixed two-member 4096-byte-chunk fixture's independent joined bytes.</param>
    /// <param name="index">The original companion index, one or two.</param>
    /// <returns>A captured source exposing only that exact physical extent.</returns>
    private static NdsStreamingTestInput ChunkInput(byte[] data, int index)
    {
        var offset = index * 4096;
        var bytes = data.AsSpan(offset, Math.Min(4096, data.Length - offset)).ToArray();
        return new NdsStreamingTestInput(bytes, bytes.Length);
    }

    /// <summary>Creates independent expected member bytes from the fixed fixture's original literal body value.</summary>
    /// <param name="size">The exact original member extent.</param>
    /// <param name="value">One for the first member or two for the second.</param>
    /// <returns>The independent original payload used by both read API checks.</returns>
    private static byte[] ExpectedPayload(int size, byte value)
    {
        var bytes = new byte[size];
        bytes.AsSpan().Fill(value);
        return bytes;
    }

    /// <summary>Checks both original array bytes and an independently positioned entry cursor.</summary>
    /// <param name="archive">The filesystem retaining its original numeric source selection.</param>
    /// <param name="entry">The exact original occurrence.</param>
    /// <param name="expected">The independently chosen original member bytes.</param>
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

    /// <summary>Checks closed admission while original source retirement remains failed or has completed.</summary>
    /// <param name="archive">The retiring owner-backed filesystem.</param>
    /// <param name="entry">The original table occurrence.</param>
    /// <param name="token">The test cancellation token for opening a cursor.</param>
    private static void AssertReadAdmissionClosed(IArchiveFileSystem archive, ArchiveEntry entry,
        CancellationToken token)
    {
        Assert.Throws<ObjectDisposedException>(() => archive.ReadEntry(entry));
        Assert.Throws<ObjectDisposedException>(() =>
        {
            using var unexpected = archive.OpenRead(entry, token);
        });
    }

    /// <summary>Allows replacing only a synthetic naming entry while retaining the original primary's physical bytes.</summary>
    /// <param name="path">The original tiny game.0 source.</param>
    /// <returns>The same physical handle consumed by the actual factory.</returns>
    private static SafeFileHandle OpenTestHandle(string path) => File.OpenHandle(path, FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
}
