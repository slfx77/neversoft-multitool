using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class PakArchiveMetadataTests
{
    private const uint SkinType = 0x64112E85;
    private const uint SkeletonType = 0x7330095C;
    private const uint SkinAssetChecksum = 0x822B4A5A;
    private const uint SkeletonAssetChecksum = 0xEC0843A4;
    private const uint ShortNameChecksum = 0x12345678;
    private const uint FullNameChecksum = 0x23456789;
    private const int PayloadOffset = 0x400;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Enumeration_RetainsRawMetadataAndLegacyEntryFields(
        bool fullEntries, bool bigEndian, bool hasCompanion)
    {
        var data = CreatePak(fullEntries, bigEndian, ShortNameChecksum, FullNameChecksum);
        var sourceName = bigEndian ? "probe.pak.ngc" : "probe.pak.psp";

        var ordinary = PakArchive.GetFileList(data, hasCompanion, sourceName);
        var typed = PakArchive.GetTypedEntries(data, hasCompanion, sourceName);

        Assert.Equal(2, ordinary.Count);
        Assert.Equal(2, typed.Count);
        for (var i = 0; i < ordinary.Count; i++)
        {
            var entry = ordinary[i];
            var typedEntry = typed[i].Entry;
            var expectedType = i == 0 ? SkinType : SkeletonType;
            var expectedAsset = i == 0 ? SkinAssetChecksum : SkeletonAssetChecksum;
            Assert.Equal(expectedType, typed[i].TypeHash);
            Assert.Equal(expectedType, entry.PakTypeHash);
            Assert.Equal(expectedType, typedEntry.PakTypeHash);
            Assert.Equal(expectedAsset, entry.PakAssetChecksum);
            Assert.Equal(expectedAsset, typedEntry.PakAssetChecksum);
            Assert.Equal(bigEndian ? expectedAsset : ShortNameChecksum, entry.Crc);
            Assert.Equal(entry.Crc, typedEntry.Crc);
            Assert.Equal(PayloadOffset + i * 0x10L, entry.Offset);
            Assert.Equal(entry.Offset, typedEntry.Offset);
            Assert.Equal(0x10L, entry.Size);
            Assert.Equal(entry.Size, typedEntry.Size);
            Assert.Equal(hasCompanion, entry.IsCompressed);
            Assert.Equal(entry.IsCompressed, typedEntry.IsCompressed);
            Assert.False(entry.InCompanion);
            Assert.False(typedEntry.InCompanion);
            Assert.Equal(entry.FullName, typedEntry.FullName);

            if (fullEntries)
            {
                Assert.Equal(i == 0 ? "models/probe.skin.psp" : "anims/probe.ske.psp", entry.FullName);
            }
            else
            {
                var nameKey = bigEndian ? expectedAsset : ShortNameChecksum;
                var stem = QbKey.TryResolve(nameKey) ?? $"{nameKey:X8}";
                var extension = i == 0 ? ".skin" : ".ske";
                Assert.Equal(stem + extension + (bigEndian ? ".ngc" : ""), entry.FullName);
            }
        }
    }

    [Fact]
    public void PspRuntimeAssetChecksum_DoesNotReplaceOffsetBasedNamesOrCrc()
    {
        var data = CreatePak(false, false, 0, 0);

        foreach (var entries in new[]
                 {
                     PakArchive.GetFileList(data, sourceName: "probe.pak.psp"),
                     PakArchive.GetTypedEntries(data, sourceName: "probe.pak.psp")
                         .Select(static item => item.Entry).ToList()
                 })
        {
            Assert.Equal(2, entries.Count);
            Assert.Equal("00000400.skin", entries[0].FullName);
            Assert.Equal("00000410.ske", entries[1].FullName);
            Assert.All(entries, static entry => Assert.Equal(0u, entry.Crc));
            Assert.Equal(SkinAssetChecksum, entries[0].PakAssetChecksum);
            Assert.Equal(SkeletonAssetChecksum, entries[1].PakAssetChecksum);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnsetAssetChecksum_PreservesFullPathNameFallback(bool bigEndian)
    {
        // Xenon retains the LE short/full-name fallback when +0x0C is zero.
        var sourceName = bigEndian ? "probe.pak.xen" : "probe.pak.psp";
        var data = CreatePak(false, bigEndian, 0, FullNameChecksum);
        var entrySize = 0x20;
        for (var i = 0; i < 2; i++)
        {
            WriteU32(data, i * entrySize + 0x0C, 0, bigEndian);
        }

        var ordinary = PakArchive.GetFileList(data, sourceName: sourceName);
        var typed = PakArchive.GetTypedEntries(data, sourceName: sourceName);

        Assert.Equal(2, ordinary.Count);
        Assert.Equal(2, typed.Count);
        for (var i = 0; i < ordinary.Count; i++)
        {
            Assert.Equal(0u, ordinary[i].PakAssetChecksum);
            Assert.Equal(0u, typed[i].Entry.PakAssetChecksum);
            Assert.Equal(FullNameChecksum, ordinary[i].Crc);
            Assert.Equal(FullNameChecksum, typed[i].Entry.Crc);
            Assert.Equal(ordinary[i].FullName, typed[i].Entry.FullName);
        }
    }

    [Fact]
    public void NonPakEntry_HasNoPakMetadata()
    {
        var entry = new ArchiveEntry { Crc = SkinAssetChecksum };

        Assert.Equal(0u, entry.PakTypeHash);
        Assert.Equal(0u, entry.PakAssetChecksum);
        Assert.Equal(SkinAssetChecksum, entry.Crc);
    }

    [Theory]
    [InlineData(true, "probe.pak.xen", 0x04)]
    [InlineData(true, "probe.pak.ps3", 0x04)]
    [InlineData(true, "probe.pak.ngc", 0x04)]
    [InlineData(false, "probe.pak.ps2", 0x04)]
    [InlineData(false, "probe.pak.ps2", 0x08)]
    [InlineData(false, "probe.pak.wpc", 0x08)]
    public void AnEntryWithAnExtraFlagDoesNotEndTheTable(bool bigEndian, string name, uint flag)
    {
        var data = CreatePak(false, bigEndian, ShortNameChecksum, FullNameChecksum);
        WriteU32(data, 0x1C, flag, bigEndian);
        WriteU32(data, 0x3C, 0, bigEndian);
        var ordinary = PakArchive.GetFileList(data, sourceName: name);
        var typed = PakArchive.GetTypedEntries(data, sourceName: name);
        Assert.Equal(2, ordinary.Count);
        Assert.Equal(flag, ordinary[0].PakFlags);
        Assert.Equal(ordinary.Select(e => e.PakAssetChecksum), typed.Select(e => e.Entry.PakAssetChecksum));
    }

    private static byte[] CreatePak(
        bool fullEntries, bool bigEndian, uint shortNameChecksum, uint fullNameChecksum)
    {
        var entrySize = fullEntries ? 0xC0 : 0x20;
        var data = new byte[PayloadOffset + 0x20];
        for (var i = 0; i < 2; i++)
        {
            var header = i * entrySize;
            WriteU32(data, header, i == 0 ? SkinType : SkeletonType, bigEndian);
            WriteU32(data, header + 0x04, (uint)(PayloadOffset + i * 0x10 - header), bigEndian);
            WriteU32(data, header + 0x08, 0x10, bigEndian);
            WriteU32(data, header + 0x0C, i == 0 ? SkinAssetChecksum : SkeletonAssetChecksum, bigEndian);
            WriteU32(data, header + 0x10, fullNameChecksum, bigEndian);
            WriteU32(data, header + 0x14, shortNameChecksum, bigEndian);
            // Keep the field adjacent to the asset key visibly different too.
            WriteU32(data, header + 0x18, 0x3456789A, bigEndian);
            var flags = (fullEntries ? 0x20u : 0u) | (bigEndian ? 0x80000000u : 0u);
            WriteU32(data, header + 0x1C, flags, bigEndian);
            if (fullEntries)
            {
                var name = i == 0 ? "models\\probe.skin.psp" : "anims\\probe.ske.psp";
                Encoding.ASCII.GetBytes(name).CopyTo(data, header + 0x20);
            }
        }

        WriteU32(data, 2 * entrySize, 0xB524565F, bigEndian);
        return data;
    }

    private static void WriteU32(byte[] data, int offset, uint value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset, 4), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
        }
    }
}
