using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks the actual SDAT factory's original source identity through both member read APIs.</summary>
public sealed class SdatCapturedArchiveSourceTests
{
    /// <summary>Replacing the path during primary admission retains its original names, ranges and bytes until filesystem disposal.</summary>
    [Fact]
    public void FactoryReplacementKeepsOriginalMetadataAndBothMemberReadRoutes()
    {
        using var directory = new AudioConversionTestDirectory();
        byte[] first = "STRM-original"u8.ToArray();
        byte[] second = "SWAV-original"u8.ToArray();
        var fixture = SdatRetainedFixture.Create([first, second], [(7, 0, "first"), (3, 1, "second")]);
        var replacement = SdatRetainedFixture.Create(["STRM-replacement"u8.ToArray()], [(7, 0, "changed")]).Bytes;
        var path = Path.Combine(directory.Path, "source.sdat");
        File.WriteAllBytes(path, fixture.Bytes);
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
                File.Move(path, Path.Combine(directory.Path, "captured.sdat"));
                File.WriteAllBytes(path, replacement);
                return captured;
            });

            Assert.NotNull(archive);
            Assert.IsType<FileArchiveFileSystem>(archive);
            Assert.Equal(ArchiveAssetType.Sdat, archive.Type);
            Assert.Equal(1, opens);
            Assert.NotNull(captured);
            (string Name, long Offset, long Size)[] expected =
            [
                ("strm/first.strm", fixture.MemberOffsets[0], first.Length),
                ("wave/second.swav", fixture.MemberOffsets[1], second.Length)
            ];
            Assert.Equal(expected, archive.Entries.Select(Describe));
            Assert.Equal(first, archive.ReadEntry(archive.Entries[0]));
            Assert.Equal(second, archive.ReadEntry(archive.Entries[1]));
            AssertCursorBytes(archive, archive.Entries[0], first);
            AssertCursorBytes(archive, archive.Entries[1], second);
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

    /// <summary>Checks the retained cursor path independently from the complete member-array API.</summary>
    /// <param name="archive">The actual captured physical filesystem.</param>
    /// <param name="entry">Its original FAT occurrence.</param>
    /// <param name="expected">The independently chosen body.</param>
    private static void AssertCursorBytes(IArchiveFileSystem archive, ArchiveEntry entry, byte[] expected)
    {
        using var input = archive.OpenRead(entry, TestContext.Current.CancellationToken);
        var bytes = new byte[expected.Length];
        input.ReadExactly(bytes);
        Assert.Equal(expected, bytes);
        Assert.Equal(-1, input.ReadByte());
    }

    /// <summary>Selects the original naming and physical range without looking the member up by its name.</summary>
    /// <param name="entry">The original FAT occurrence.</param>
    /// <returns>Its exact name, payload start and declared extent.</returns>
    private static (string Name, long Offset, long Size) Describe(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size);
}
