// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class NintendoStandalonePakTests(TestPaths paths)
{
    [Fact]
    public void StandaloneNintendoTableUsesEachFieldsOwnHeaderAndKeepsCompanionAdmission()
    {
        const string name = "bundle.pak.ngc";
        var bytes = new byte[0xE0];
        WriteHeader(0, 0xA7F505C4, 0x80, 3);
        WriteHeader(0x20, 0xA7F505C4, 0x80, 4);
        WriteHeader(0x40, 0xB524565F, 0x80, 4);
        bytes.AsSpan(0xC0, 4).Fill(0xAB);

        var plain = PakArchive.GetFileList(bytes, sourceName: name);
        var typed = PakArchive.GetTypedEntries(bytes, sourceName: name);
        Assert.Equal([0x80L, 0xA0L], plain.Select(entry => entry.Offset));
        Assert.Equal(plain.Select(entry => entry.Offset), typed.Select(entry => entry.Entry.Offset));
        Assert.All(plain, entry => Assert.False(entry.InCompanion));

        var split = PakArchive.GetFileList(bytes, hasPab: true, sourceName: name);
        Assert.Equal(2, split.Count);
        Assert.All(split, entry =>
        {
            Assert.True(entry.InCompanion);
            Assert.Equal(0x80L, entry.Offset);
        });

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x3C), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x4C), 0x6F980DC3);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x50), 0x6F980DC3);
        var mission = PakArchive.GetFileList(bytes, sourceName: name);
        Assert.Equal([0x80L, 0xA0L], mission.Select(entry => entry.Offset));
        Assert.Equal(4u, mission[1].PakFlags);

        bytes[0xC0] = 0;
        using var changed = new PakArchiveData(bytes);
        Assert.False(NintendoStandalonePakTable.TryFindEnd(changed, name, out _));

        void WriteHeader(int start, uint type, uint offset, uint size)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(start), type);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(start + 4), offset);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(start + 8), size);
        }
    }

    [CorpusFact]
    public void RetailDownhillJamDebugPakBrowsesOriginalPrimaryBytes()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "",
            "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)", "pak", "dbg.pak.ngc");
        Assert.SkipWhen(!File.Exists(path), "Original Wii debug PAK unavailable.");
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        Assert.Equal(1456, archive.Entries.Count);
        Assert.All(archive.Entries, entry => Assert.False(entry.InCompanion));
        var first = archive.Entries[0];
        Assert.Equal(0x559566CCu, first.PakTypeHash);
        Assert.Equal(0x44440L, first.Offset);
        var expected = new byte[0x20];
        using var source = File.OpenRead(path);
        source.Position = 0x44440;
        source.ReadExactly(expected);
        Assert.Equal(expected, archive.ReadEntry(first));
    }
}
