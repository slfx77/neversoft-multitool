// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class Thps1PsxLevelCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    [CorpusFact]
    public void OriginalMenuAndTriggersIdentifyAllNineLooseAndPackedParks()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps1ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var install = Path.GetDirectoryName(executable)!;
        var parks = ThpsPsxLevelInstall.ReadCatalog(executable, TestContext.Current.CancellationToken);
        Assert.Equal(["Warehouse", "School", "Mall", "Skate Park", "Downtown", "Downhill Jam", "Burnside",
            "Streets", "Roswell"], parks.Select(p => p.Name));
        Assert.Equal(["Woodland Hills", "Miami", "New York", "Chicago", "Minneapolis", "Phoenix", "Portland",
            "San Francisco", "New Mexico"], parks.Select(p => p.Location));
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(install, "CD.WAD"));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        foreach (var park in parks)
        {
            var path = ThpsPsxLevelInstall.FindLoose(install, park);
            Assert.NotNull(path);
            var source = ThpsPsxLevelInstall.FindMember(disc, park);
            Assert.NotNull(source);
            Assert.Equal(File.ReadAllBytes(path), source.ReadBytes());
            var trigger = source.TryReadRelativeCompanion(park.TriggerFile);
            Assert.NotNull(trigger);
            using var reader = new BinaryReader(new MemoryStream(trigger, writable: false));
            var scene = TrgFile.Parse(reader, park.TriggerFile);
            var stem = Path.GetFileNameWithoutExtension(park.GeometryFile);
            Assert.Contains(scene.Nodes.Where(n => n.Commands is not null).SelectMany(n => n.Commands!),
                cmd => cmd is { Opcode: 0x80, Args: [string name, ..] } &&
                       name.Equals(stem, StringComparison.OrdinalIgnoreCase));
            Assert.True(ThpsPsxLevelCatalog.TryMatch(parks, park.GeometryFile.ToUpperInvariant(), out var match));
            Assert.Same(park, match);
            Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, stem + "_2.psx", out _));
            Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, park.ObjectFile, out _));
            var art = ThpsPsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
            Assert.NotNull(art);
            var looseArt = FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(path)!, park.MenuArtwork);
            Assert.NotNull(looseArt);
            Assert.Equal(File.ReadAllBytes(looseArt), art.ReadBytes());
        }
        var warehouse = parks[0];
        Assert.Equal(("skware.psx", "skware_t.trg", "levsel0.bmp", "load_war.bmp"),
            (warehouse.GeometryFile, warehouse.TriggerFile, warehouse.MenuArtwork, warehouse.AlternateArtwork));
        var downhill = disc.FindAllByName(parks[5].MenuArtwork).ToArray();
        Assert.Equal(new long[] { 0x519000, 0x54F000 }, downhill.Select(m => m.Offset));
        Assert.All(downhill, m => Assert.Equal(73208L, m.Size));
        Assert.Equal(disc.ReadEntryBytes(downhill[0]), disc.ReadEntryBytes(downhill[1]));
        Assert.Same(downhill[0], ThpsPsxLevelInstall.FindDiscMember(disc, parks[5].MenuArtwork)!.Entry);
    }

    [CorpusFact]
    public void IntactRetailTableIsIndependentOfTheEntryPoint()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps1ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation executable is unavailable.");
        var bytes = File.ReadAllBytes(executable);
        var expected = ThpsPsxLevelCatalog.Read(bytes);
        Assert.Equal(9, expected.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x10), 0x80010000);
        Assert.Equal(expected, ThpsPsxLevelCatalog.Read(bytes, ThpsPsxLevelCatalog.Thps1ExecutableName));
    }

    [CorpusFact]
    public void RejectsIncompleteImagesAndUnsafeSceneOrArtworkNames()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps1ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation executable is unavailable.");
        var bytes = File.ReadAllBytes(executable);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes.AsSpan(0, 0x95B98)));
        var rows = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(rows.AsSpan(0x95B98 + 4), uint.MaxValue);
        Assert.Empty(ThpsPsxLevelCatalog.Read(rows));
        foreach (var field in new[] { 0x14, 0x24, 0x30 })
        {
            rows = (byte[])bytes.Clone();
            var pointer = BinaryPrimitives.ReadUInt32LittleEndian(rows.AsSpan(0x95B98 + 0x78 + field));
            rows[0x800 + (int)(pointer - 0x80010000)] = (byte)'/';
            Assert.Empty(ThpsPsxLevelCatalog.Read(rows));
        }
    }

    [Fact]
    public void NamedTerrainKeepsParkScaleWhenTheOptionalCompanionsAreAbsent()
    {
        var raw = new MeshLevelFacts
        {
            FileName = "skware.psx", FilePath = "skware.psx", RelativePath = "skware.psx",
            IsPsx = true, PsxFormatRevision = PsxMeshFormatRevision.NeversoftV4
        };
        Assert.False(MeshLevelPolicy.IsLevelContent(raw));
        var named = raw with { IsThpsPsxPark = true };
        Assert.True(MeshLevelPolicy.IsLevelContent(named));
        Assert.False(named.HasSupportedLevelObjectCompanion);
        Assert.Equal(MeshLevelPolicy.ThpsLevelWalkEyeHeight, MeshLevelPolicy.ResolveWalkEyeHeight(named, true));
    }
}
