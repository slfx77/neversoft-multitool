// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaThps3NamedRiderImportTests(TestPaths paths)
{
    [CorpusFact]
    public void CartridgeOpensNamedSkaterWithOriginalClips()
    {
        var romPath = paths.FindRetailThpsGbaRom(3);
        Assert.SkipWhen(romPath == null, "THPS3 GBA cartridge unavailable");
        var archive = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var named = archive.Entries.Where(entry => entry.Directory == "models" && entry.Size == GbaThps3ProRoster.RecordSize)
            .ToArray();
        Assert.Equal(16, named.Length);
        var row = Assert.Single(named, entry => entry.Name == "14_wolverine.chr.gba");
        var source = new ArchiveAssetSource(archive, row);
        var document = Parse(source);
        Assert.Equal("Wolverine", document.Name);
        Assert.Equal(14, Assert.IsType<GbaThps3RiderNativeSource>(document.NativeSource).Pro?.Index);
        Assert.Equal("anim_13", Assert.Single(document.Animations).Name);
        var probes = GbaEmbeddedAnimationDiscovery.CreateProbes(source);
        Assert.Equal(232, probes.Count); // 239 table slots, seven authored-empty.
        Assert.All(probes, probe => Assert.Equal(139, probe.BoneCount));
    }

    [CorpusFact]
    public void RenamedLooseRowUsesTheCompanionProfileAndRejectsAlteredBytes()
    {
        var romPath = paths.FindRetailThpsGbaRom(3);
        Assert.SkipWhen(romPath == null, "THPS3 GBA cartridge unavailable");
        var rom = File.ReadAllBytes(romPath);
        var tony = Assert.Single(GbaThps3ProRoster.Read(rom), pro => pro.Index == 0);
        var record = rom.AsSpan(tony.RecordOffset, GbaThps3ProRoster.RecordSize).ToArray();
        const string prefix = "nmt-thps3-profile-";
        var temp = Directory.CreateTempSubdirectory(prefix);
        try
        {
            File.WriteAllBytes(Path.Combine(temp.FullName, GbaLevelCarver.RomEntryName), rom);
            var path = Path.Combine(temp.FullName, "14_wolverine.chr.gba");
            File.WriteAllBytes(path, record);
            var source = new FileSystemAssetSource(path);
            Assert.Equal("Tony Hawk", Parse(source).Name);

            record[^1] ^= 0xFF;
            File.WriteAllBytes(path, record);
            Assert.Throws<InvalidDataException>(() => Parse(source));
            Assert.Null(GbaRiderClips.TryList(rom, record));
            Assert.Null(GbaRiderClips.TryGetVertexCount(rom, record));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static ModelDocument Parse(AssetSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source,
        SourceKind = ModelSourceKind.GbaModel,
        FileName = source.EntryName,
        OutputStem = "renamed",
        GbaAnimationIndices = [13]
    });
}
