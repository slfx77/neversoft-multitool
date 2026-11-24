using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaDhjCourseCatalogTests(TestPaths paths)
{
    private string? RomPath => paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)",
        "Tony Hawk's Downhill Jam (USA).gba");

    [CorpusFact]
    public void ArchiveExposesOriginalPolygonHeadersWithOneSharedCartridge()
    {
        var path = RomPath;
        Assert.SkipWhen(path is null, "Downhill Jam GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var originalTable = GbaDhjResources.Read(rom);
        var carved = GbaLevelCarver.Carve(rom);
        Assert.Equal(12, carved.Count(c => c.Path.StartsWith("levels/", StringComparison.Ordinal)));
        Assert.Same(rom, Assert.Single(carved, c => c.Path == "levels/rom.gbarom").Data);
        Assert.Equal(ArchiveAssetType.Gba, ArchiveTypeDetector.DetectAssetType(path));
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        Assert.Equal(carved.Select(c => c.Path), archive.Entries.Select(e => e.FullName));
        var named = GbaLevelCarver.ListLevels(rom);
        Assert.Equal(11, named.Count);
        for (var index = 0; index < named.Count; index++)
        {
            var data = archive.ReadEntry(archive.Entries[index]);
            var resource = originalTable[0xED + index * 2];
            Assert.Equal(rom.AsSpan(resource.DataOffset, 32).ToArray(), data);
            Assert.Equal($"levels/{index:D2}_course.lvl.gba", named[index].EntryName);
            Assert.Equal($"Course {index:D2}", named[index].Name);
            Assert.True(GbaDhjCourseCatalog.TryGetIndex(archive.Entries[index].Name, out var fromName));
            Assert.Equal(index, fromName);
            var course = GbaDhjCourseCatalog.TryResolve(rom, data);
            Assert.NotNull(course);
            Assert.Equal((index, resource.DataOffset, resource.Size, originalTable[0xEC + index * 2].DataOffset),
                (course.Index, course.HeaderOffset, course.EndOffset - course.HeaderOffset, course.TextureOffset));
        }
    }

    [CorpusFact]
    public void ResolutionRejectsDamagedGeometryAndDuplicateOriginalHeaders()
    {
        var path = RomPath;
        Assert.SkipWhen(path is null, "Downhill Jam GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var course = GbaDhjCourseCatalog.List(rom)[0];
        var header = rom.AsSpan(course.HeaderOffset, 32).ToArray();
        var foreign = (byte[])header.Clone();
        foreign[0x0C] ^= 1;
        Assert.Null(GbaDhjCourseCatalog.TryResolve(rom, foreign));

        var firstIndex = rom.AsSpan(course.FaceDataOffset, sizeof(ushort));
        var savedIndex = BinaryPrimitives.ReadUInt16LittleEndian(firstIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(firstIndex, ushort.MaxValue);
        // Listing reads the original package boundaries. Loading validates all index and texture references.
        Assert.Equal(11, GbaDhjCourseCatalog.List(rom).Count);
        Assert.Null(GbaDhjCourseCatalog.TryResolve(rom, header));
        BinaryPrimitives.WriteUInt16LittleEndian(firstIndex, savedIndex);

        var firstPair = GbaDhjResources.TableAddress - 0x08000000 + 0xEC * GbaDhjResources.EntryBytes;
        var pairBytes = GbaDhjResources.EntryBytes * 2;
        rom.AsSpan(firstPair, pairBytes).CopyTo(rom.AsSpan(firstPair + pairBytes, pairBytes));
        Assert.Null(GbaDhjCourseCatalog.TryResolve(rom, header));
    }

    [Fact]
    public void RejectsUnrelatedRecordsAndObservesCancellation()
    {
        Assert.False(GbaDhjCourseCatalog.LooksLikeRecord(new byte[32]));
        Assert.False(GbaDhjCourseCatalog.TryGetIndex("11_course.lvl.gba", out _));
        Assert.False(GbaDhjCourseCatalog.TryGetIndex("0_course.lvl.gba", out _));
        Assert.False(GbaDhjCourseCatalog.TryGetIndex("00_other.lvl.gba", out _));
        Assert.Throws<OperationCanceledException>(() =>
            GbaDhjCourseCatalog.TryResolve([], [], new CancellationToken(true)));
    }
}
