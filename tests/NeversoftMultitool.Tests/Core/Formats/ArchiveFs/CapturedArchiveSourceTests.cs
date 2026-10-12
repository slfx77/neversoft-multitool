using System.Text;
using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks captured physical source identity across existing portable archive reader routes.</summary>
public sealed class CapturedArchiveSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13, 14];
    private static readonly byte[] SecondBytes = [21, 22, 23];

    /// <summary>Each actual factory route lists and reads the same captured file after its original name changes.</summary>
    /// <param name="type">The existing stream reader whose factory route is being adopted.</param>
    [Theory]
    [InlineData(ArchiveAssetType.Pre)]
    [InlineData(ArchiveAssetType.CompressedPre)]
    [InlineData(ArchiveAssetType.Pkr)]
    [InlineData(ArchiveAssetType.Ddx)]
    [InlineData(ArchiveAssetType.Bon)]
    [InlineData(ArchiveAssetType.Zip)]
    [InlineData(ArchiveAssetType.Cut)]
    public void FactoryReplacementKeepsOriginalMetadataAndMemberBytes(ArchiveAssetType type)
    {
        using var directory = new AudioConversionTestDirectory();
        var (extension, original) = CreateArchive(type);
        var replacement = CreateArchive(type, replacement: true).Bytes;
        var path = Path.Combine(directory.Path, "source" + extension);
        File.WriteAllBytes(path, original);
        (string Name, long Offset, long Size, bool Compressed, long StoredSize, uint Crc)[] metadata;
        using (var baseline = ArchiveFileSystem.TryOpen(path))
        {
            Assert.NotNull(baseline);
            Assert.Equal(type, baseline.Type);
            Assert.Equal(ExpectedRanges(type), baseline.Entries.Select(DescribeRange));
            metadata = baseline.Entries.Select(Describe).ToArray();
        }
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                captured = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
                File.Move(path, Path.Combine(directory.Path, "captured" + extension));
                File.WriteAllBytes(path, replacement);
                return captured;
            });

            Assert.NotNull(archive);
            Assert.NotNull(captured);
            Assert.Equal(type, archive.Type);
            Assert.Equal(1, opens);
            Assert.Equal(metadata, archive.Entries.Select(Describe));
            Assert.Equal(ExpectedRanges(type), archive.Entries.Select(DescribeRange));
            Assert.Equal(FirstBytes, archive.ReadEntry(archive.Entries[0]));
            Assert.Equal(SecondBytes, archive.ReadEntry(archive.Entries[1]));
            AssertCursorBytes(archive, archive.Entries[0], FirstBytes);
            AssertCursorBytes(archive, archive.Entries[1], SecondBytes);
            Assert.False(captured.IsClosed);
            Assert.Equal(replacement, File.ReadAllBytes(path));
            archive.Dispose();
            Assert.True(captured.IsClosed);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>An empty plain PRE keeps its original null result after the single captured handle closes.</summary>
    [Fact]
    public void EmptyPlainPreReturnsNullAndReleasesItsCapturedHandle()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "empty.pre");
        File.WriteAllBytes(path, SingleInputArchiveFixture.Pre());
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                opens++;
                captured = File.OpenHandle(suppliedPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
                return captured;
            });

            Assert.Null(archive);
            Assert.Equal(1, opens);
            Assert.NotNull(captured);
            Assert.True(captured.IsClosed);
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Checks the actual cursor path for both raw members and the existing compressed PKR/PRE adapters.</summary>
    /// <param name="archive">The filesystem retaining the original physical source.</param>
    /// <param name="entry">Its original table occurrence, without a filename lookup.</param>
    /// <param name="expected">The independently chosen decoded bytes.</param>
    private static void AssertCursorBytes(IArchiveFileSystem archive, ArchiveEntry entry, byte[] expected)
    {
        using var input = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var bytes = new byte[expected.Length];
        input.ReadExactly(bytes);
        Assert.Equal(expected, bytes);
        Assert.Equal(-1, input.ReadByte());
    }

    /// <summary>Creates source-order fixtures using existing independent writers, without production serialization.</summary>
    /// <param name="type">The selected existing archive reader.</param>
    /// <param name="replacement">Whether to change the names and payload extents for the later naming entry.</param>
    /// <returns>Its detection extension and two independently chosen member bodies.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The selected type has no fixture in this cohort.</exception>
    private static (string Extension, byte[] Bytes) CreateArchive(ArchiveAssetType type, bool replacement = false)
    {
        byte[] firstPayload = replacement ? [91, 92, 93, 94, 95, 96] : FirstBytes;
        byte[] secondPayload = replacement ? [81, 82] : SecondBytes;
        var firstName = replacement ? "changed-first.bin" : "first.bin";
        var secondName = replacement ? "changed-second.bin" : "second.bin";
        return type switch
        {
            ArchiveAssetType.Pre => (".pre", SingleInputArchiveFixture.Pre(
                (firstName, firstPayload), (secondName, secondPayload))),
            ArchiveAssetType.CompressedPre => (".prx", CompressedPreRetainedFixture.Simple(3,
                (firstName, firstPayload, true), (secondName, secondPayload, false))),
            ArchiveAssetType.Pkr => (".pkr", SingleInputArchiveFixture.Pkr(
                (firstName, firstPayload, firstPayload.Length, SingleInputArchiveFixture.Crc(firstPayload), false),
                (secondName, SingleInputArchiveFixture.Zlib(secondPayload), secondPayload.Length,
                    SingleInputArchiveFixture.Crc(secondPayload), true))),
            ArchiveAssetType.Ddx => (".ddx", DdxRetainedFixture.Build(
                (firstName, firstPayload), (secondName, secondPayload))),
            ArchiveAssetType.Bon => (".bon", SingleInputArchiveFixture.Bon(4,
                (replacement ? "changed-first" : "first", firstPayload),
                (replacement ? "changed-second" : "second", secondPayload))),
            ArchiveAssetType.Zip => (".zip", CreateZip(firstName, secondName, firstPayload, secondPayload)),
            ArchiveAssetType.Cut => (".cut", CutStreamingInputTests.Build(
                (0, 0x05CA1497, firstPayload), (0, 0x2E4BF21B, secondPayload))),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    /// <summary>Combines two existing stored local-record fixtures without duplicating the ZIP grammar.</summary>
    /// <param name="firstName">The exact first filename.</param>
    /// <param name="secondName">The exact second filename.</param>
    /// <param name="firstPayload">The independently chosen first body.</param>
    /// <param name="secondPayload">The independently chosen second body.</param>
    /// <returns>Two complete stored entries with exact ASCII names and chosen payload bytes.</returns>
    private static byte[] CreateZip(string firstName, string secondName, byte[] firstPayload, byte[] secondPayload)
    {
        var firstNameBytes = Encoding.ASCII.GetBytes(firstName);
        var secondNameBytes = Encoding.ASCII.GetBytes(secondName);
        var first = QZipArchiveTests.BuildLocalRecord(checked((ushort)firstNameBytes.Length), 0, firstNameBytes, firstPayload);
        var second = QZipArchiveTests.BuildLocalRecord(checked((ushort)secondNameBytes.Length), 0, secondNameBytes, secondPayload);
        return [.. first, .. second];
    }

    /// <summary>Provides explicit source ranges from the independently written fixture layouts.</summary>
    /// <param name="type">The reader layout whose exact names and byte offsets are expected.</param>
    /// <returns>Two source-order names and decoded sizes with physical stored-payload starts.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The selected type has no expected ranges in this cohort.</exception>
    private static (string Name, long Offset, long Size)[] ExpectedRanges(ArchiveAssetType type) => type switch
    {
        ArchiveAssetType.Pre => [("first.bin", 20, 4), ("second.bin", 40, 3)],
        ArchiveAssetType.CompressedPre => [("first.bin", 40, 4), ("second.bin", 76, 3)],
        ArchiveAssetType.Pkr => [("content/first.bin", 8, 4), ("content/second.bin", 12, 3)],
        ArchiveAssetType.Ddx => [("first.bin", 544, 4), ("second.bin", 548, 3)],
        ArchiveAssetType.Bon => [("first.DDS", 41, 4), ("second.DDS", 75, 3)],
        ArchiveAssetType.Zip => [("first.bin", 39, 4), ("second.bin", 83, 3)],
        ArchiveAssetType.Cut => [("camera.cam", 40, 4), ("object.oba", 44, 3)],
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>Captures the complete existing source metadata without normalizing its path, compression or checksum fields.</summary>
    /// <param name="entry">The exact original table occurrence.</param>
    /// <returns>Its current naming, physical and decoding metadata.</returns>
    private static (string Name, long Offset, long Size, bool Compressed, long StoredSize, uint Crc) Describe(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size, entry.IsCompressed, entry.CompressedSize, entry.Crc);

    /// <summary>Selects naming and range fields for comparison with independent encoded fixture values.</summary>
    /// <param name="entry">The exact original table occurrence.</param>
    /// <returns>Its path, physical payload start and decoded size.</returns>
    private static (string Name, long Offset, long Size) DescribeRange(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size);
}
