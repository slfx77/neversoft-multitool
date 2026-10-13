using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks captured mobile primary identity and the borrowed listing adapters' cursor and lifetime contract.</summary>
public sealed class MobileCapturedFileSourceTests
{
    private static readonly byte[] FirstBytes = [11, 12, 13, 14];
    private static readonly byte[] SecondBytes = [21, 22, 23];

    /// <summary>Both actual mobile factory routes list and read the captured original after its path names a replacement.</summary>
    /// <param name="type">The existing mobile resource grammar being exercised.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    public void FactoryReplacementPreservesOriginalMetadataAndBothReadApis(ArchiveAssetType type)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, type == ArchiveAssetType.J2meResource ? "res2.raw" : "THSL.dat");
        var original = CreateArchive(type);
        var replacement = CreateArchive(type, replacement: true);
        File.WriteAllBytes(path, original);
        var opens = 0;
        SafeFileHandle? captured = null;
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(path, suppliedPath =>
            {
                Assert.Equal(path, suppliedPath);
                opens++;
                captured = File.OpenHandle(suppliedPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
                File.Move(path, Path.Combine(directory.Path, "original" + Path.GetExtension(path)));
                File.WriteAllBytes(path, replacement);
                return captured;
            });

            Assert.NotNull(archive);
            Assert.NotNull(captured);
            Assert.Equal(type, archive.Type);
            Assert.Equal(path, archive.ContainerPath);
            Assert.Equal(1, opens);
            Assert.Equal(ExpectedRanges(type), archive.Entries.Select(DescribeRange));
            Assert.All(archive.Entries, static entry =>
            {
                Assert.False(entry.IsCompressed);
                Assert.False(entry.InCompanion);
                Assert.Equal(0u, entry.Crc);
                Assert.Empty(entry.WadIndexNames);
            });
            if (type == ArchiveAssetType.J2meResource)
            {
                Assert.Equal(new long[] { 4, 3 }, archive.Entries.Select(static entry => entry.CompressedSize));
            }
            else
            {
                Assert.All(archive.Entries, static entry => Assert.Equal(0, entry.CompressedSize));
            }
            AssertBothReadApis(archive, archive.Entries[0], FirstBytes);
            AssertBothReadApis(archive, archive.Entries[1], SecondBytes);
            Assert.Equal(replacement, File.ReadAllBytes(path));
            Assert.False(captured.IsClosed);
            archive.Dispose();
            Assert.True(captured.IsClosed);
        }
        finally
        {
            captured?.Dispose();
        }
    }

    /// <summary>Both stream wrappers list from zero while preserving their borrowed source position and lifetime on success or failure.</summary>
    /// <param name="type">The existing mobile parser behind the borrowed wrapper.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    public void BorrowedListingPreservesCursorAndLifetimeOnSuccessAndFailure(ArchiveAssetType type)
    {
        var original = CreateArchive(type);
        using var input = new WadCompanionTestStream(original);
        var originalPosition = original.Length - 1;
        input.Position = originalPosition;

        var entries = List(type, input);

        Assert.Equal(ExpectedRanges(type), entries.Select(DescribeRange));
        Assert.Equal(originalPosition, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.ReleaseAttempts);
        Assert.Equal(original[^1], input.ReadByte());

        using var invalid = new WadCompanionTestStream(original[..^1]);
        invalid.Position = 1;
        Assert.Throws<InvalidDataException>(() => List(type, invalid));
        Assert.Equal(1, invalid.Position);
        Assert.False(invalid.Closed);
        Assert.Equal(0, invalid.ReleaseAttempts);
        Assert.Equal(original[1], invalid.ReadByte());
    }

    /// <summary>Invokes only the existing parser's new borrowed stream adapter.</summary>
    /// <param name="type">The selected original mobile grammar.</param>
    /// <param name="input">The caller-owned source at an intentionally nonzero position.</param>
    /// <returns>The complete source-order entry descriptors.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The selected type is outside this two-format cohort.</exception>
    private static List<ArchiveEntry> List(ArchiveAssetType type, Stream input) => type switch
    {
        ArchiveAssetType.J2meResource => J2MeResourceArchive.GetFileList(input),
        ArchiveAssetType.Zodiac => ZodiacArchive.GetFileList(input),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>Checks exact original payloads through array and retained cursor access.</summary>
    /// <param name="archive">The filesystem owning the original mobile source.</param>
    /// <param name="entry">One exact original table occurrence.</param>
    /// <param name="expected">The independently chosen original payload.</param>
    private static void AssertBothReadApis(IArchiveFileSystem archive, ArchiveEntry entry, byte[] expected)
    {
        Assert.Equal(expected, archive.ReadEntry(entry));
        using var input = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var bytes = new byte[expected.Length];
        input.ReadExactly(bytes);
        Assert.Equal(expected, bytes);
        Assert.Equal(-1, input.ReadByte());
    }

    /// <summary>Provides exact source names and physical extents from the independent two-entry fixtures.</summary>
    /// <param name="type">The selected mobile fixture layout.</param>
    /// <returns>The independently encoded names, offsets and decoded sizes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The type has no fixture in this cohort.</exception>
    private static (string Name, long Offset, long Size)[] ExpectedRanges(ArchiveAssetType type) => type switch
    {
        ArchiveAssetType.J2meResource => [("resource_017_type_00.bin", 25, 4), ("resource_066_type_03.bin", 29, 3)],
        ArchiveAssetType.Zodiac => [("fonts/first.fnt", 156, 4), ("second.lvc", 160, 3)],
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>Selects original naming and range metadata for an independent fixture comparison.</summary>
    /// <param name="entry">The exact original table occurrence.</param>
    /// <returns>Its full path, physical start and decoded size.</returns>
    private static (string Name, long Offset, long Size) DescribeRange(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size);

    /// <summary>Authors small mobile sources with distinct replacement names and payload extents.</summary>
    /// <param name="type">The selected established grammar.</param>
    /// <param name="replacement">Whether to author the later naming entry instead of the captured original.</param>
    /// <returns>Two complete entries using the original grammar, without production serialization.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The selected type has no independent fixture.</exception>
    private static byte[] CreateArchive(ArchiveAssetType type, bool replacement = false)
    {
        byte[] first = replacement ? [91, 92] : FirstBytes;
        byte[] second = replacement ? [81, 82, 83, 84, 85] : SecondBytes;
        return type switch
        {
            ArchiveAssetType.J2meResource => J2MeBundle(replacement ? (byte)18 : (byte)17, first, second),
            ArchiveAssetType.Zodiac => ZodiacBundle(replacement ? "fonts/changed.fnt" : "fonts/first.fnt", first, second),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }

    /// <summary>Writes the two-resource big-endian mobile index and contiguous raw bodies.</summary>
    /// <param name="firstId">The first native resource identifier.</param>
    /// <param name="first">The exact first body.</param>
    /// <param name="second">The exact second body.</param>
    /// <returns>The complete independent J2ME resource bundle.</returns>
    private static byte[] J2MeBundle(byte firstId, byte[] first, byte[] second)
    {
        var result = new byte[25 + first.Length + second.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result, checked((uint)result.Length - 4));
        result[4] = 2;
        result[5] = firstId;
        result[6] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(11), checked((uint)first.Length));
        result[15] = 66;
        result[16] = 3;
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(17), checked((uint)first.Length));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(21), checked((uint)second.Length));
        first.CopyTo(result, 25);
        second.CopyTo(result, 25 + first.Length);
        return result;
    }

    /// <summary>Writes native padded Zodiac paths and explicit contiguous physical ranges.</summary>
    /// <param name="firstName">The exact first relative path.</param>
    /// <param name="first">The first raw body.</param>
    /// <param name="second">The second raw body.</param>
    /// <returns>The complete independent Zodiac source.</returns>
    private static byte[] ZodiacBundle(string firstName, byte[] first, byte[] second)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.ASCII, leaveOpen: true);
        writer.Write(2u);
        var offset = 156;
        (string Name, byte[] Payload)[] entries = [(firstName, first), ("second.lvc", second)];
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(@"\PALM\PROGRAMS\TonyHawk-THSL\" + entry.Name.Replace('/', '\\'));
            writer.Write(name);
            writer.Write(new byte[64 - name.Length]);
            writer.Write(0x12345678u);
            writer.Write(checked((uint)offset));
            writer.Write(checked((uint)entry.Payload.Length));
            offset += entry.Payload.Length;
        }
        writer.Write(first);
        writer.Write(second);
        return input.ToArray();
    }
}
