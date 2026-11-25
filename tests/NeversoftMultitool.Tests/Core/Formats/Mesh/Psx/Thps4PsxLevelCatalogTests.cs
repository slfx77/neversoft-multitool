// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class Thps4PsxLevelCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";

    [CorpusFact]
    public void MenuRowsBindTheirOriginalPhotosAndSpoolTheirOwnGeometryAndObjectBanks()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps4ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var install = Path.GetDirectoryName(executable)!;
        var token = TestContext.Current.CancellationToken;
        var parks = ThpsPsxLevelInstall.ReadCatalog(executable, token);
        Assert.Equal(["California College", "San Francisco Pier", "Alcatraz", "The Sewers", "Shipyard",
            "Kona Skatepark", "London", "Little Big World"], parks.Select(park => park.Name));
        Assert.Equal(["CA", "CA", "Somewhere", "Somewhere", "Somewhere", "Somewhere", "UK", "Somewhere"],
            parks.Select(park => park.Location));
        string[] stems = ["a1col", "a2sfp", "a3alc", "a5und", "a6shp", "a7kon", "a8lon", "a9xxx"];
        uint[] hashes = [0x79DFFF87, 0xA87A29C1, 0x8C9A0FAE, 0xECC6D3C6, 0x3D630580, 0x198323EF,
            0x6CBB557B, 0x485B7314];
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(install, "CD.WAD"));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        foreach (var park in parks)
        {
            var stem = stems[park.Index];
            Assert.Equal((stem + "_g.psx", stem + "_t.trg", stem + "_o.psx", stem + "_l.psx"),
                (park.GeometryFile, park.TriggerFile, park.ObjectFile, park.TextureFile));
            Assert.Equal(stem[..2] + "_img.bmp", park.MenuArtwork);
            var photo = ThpsPsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
            Assert.NotNull(photo);
            Assert.Equal(hashes[park.Index], photo.Entry.Crc);
            var picture = ThpsPsxLevelInstall.FindLooseMenuArtwork(Path.Combine(install, "CD"), park);
            Assert.NotNull(picture);
            Assert.Equal(File.ReadAllBytes(picture), photo.ReadBytes());
            var geometry = ThpsPsxLevelInstall.FindMember(disc, park);
            Assert.NotNull(geometry);
            foreach (var file in new[] { park.GeometryFile, park.TriggerFile, park.ObjectFile, park.TextureFile })
            {
                var loose = FileSystemAssetSource.FindRelativeFile(install, "CD/" + file);
                Assert.NotNull(loose);
                Assert.Equal(File.ReadAllBytes(loose), geometry.TryReadRelativeCompanion(file));
            }
            var trigger = geometry.TryReadRelativeCompanion(park.TriggerFile);
            Assert.NotNull(trigger);
            using var reader = new BinaryReader(new MemoryStream(trigger, writable: false));
            var commands = TrgFile.Parse(reader, park.TriggerFile).Nodes
                .Where(node => node.Commands is not null).SelectMany(node => node.Commands!).ToArray();
            Assert.Contains(commands, command => command is { Opcode: 0x80, Args: [string name, ..] } &&
                                                 name.Equals(stem + "_g", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(commands, command => command is { Opcode: 0x7E, Args: [string name, ..] } &&
                                                 name.Equals(stem + "_o", StringComparison.OrdinalIgnoreCase));
            Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, park.ObjectFile, out _));
        }

        var college = parks[0];
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = ThpsPsxLevelInstall.FindMember(disc, college)!,
            FileName = college.GeometryFile, OutputStem = "a1col_g", SourceKind = ModelSourceKind.Psx,
            ThpsPsxLevel = college, IncludeLevelObjects = true, CancellationToken = token
        });
        Assert.Equal(10_586, model.TriangleCount);
        Assert.True(model.Textures.Count > 50);
    }

    [CorpusFact]
    public void AValidTriggerFromAnotherSlotCannotSupplyTheMenusPhoto()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps4ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var bytes = File.ReadAllBytes(executable);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes, ThpsPsxLevelCatalog.Thps3ExecutableName));
        // Swap two valid trigger pointers, preserving uniqueness and both table sentinels.
        const int pier = 0xABE68 + 0x68 + 0x10;
        const int alcatraz = pier + 0x68;
        var a = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pier));
        var b = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(alcatraz));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(pier), b);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(alcatraz), a);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes));
    }

    [Fact]
    public void PhotoLookupAcceptsOldExtractionsAndPrefersTheRestoredFilename()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ps1-park-");
        try
        {
            var park = new ThpsPsxLevelCatalog.Entry(0, "California College", "CA", "a1col_g.psx", "a1col_t.trg",
                "a1col_o.psx", "a1col_l.psx", "a1_img.bmp", "s3lvpari.bmp")
            { SourceExecutable = ThpsPsxLevelCatalog.Thps4ExecutableName };
            var hash = Path.Combine(directory.FullName, "79DFFF87.dat");
            File.WriteAllBytes(hash, []);
            Assert.Equal(hash, ThpsPsxLevelInstall.FindLooseMenuArtwork(directory.FullName, park));
            Assert.Null(ThpsPsxLevelInstall.FindLooseMenuArtwork(directory.FullName,
                park with { SourceExecutable = ThpsPsxLevelCatalog.Thps3ExecutableName }));
            var named = Path.Combine(directory.FullName, park.MenuArtwork);
            File.WriteAllBytes(named, []);
            Assert.Equal(named, ThpsPsxLevelInstall.FindLooseMenuArtwork(directory.FullName, park));
        }
        finally { directory.Delete(recursive: true); }
    }
}
