// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class Thps2PsxLevelCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    [CorpusFact]
    public void FixedParksResolveToOriginalGeometryAndBothMenuImagesFromLooseFilesAndDisc()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps2ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation executable is unavailable.");
        var install = Path.GetDirectoryName(executable)!;
        var parks = ThpsPsxLevelInstall.ReadCatalog(executable, TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(0, 10), parks.Select(p => p.Index));
        Assert.Equal(["The Hangar", "School II", "Marseille", "NY City", "Venice Beach", "SkateStreet",
            "Philadelphia", "The Bullring", "Chopper Drop", "Skate Heaven"], parks.Select(p => p.Name));
        Assert.Equal(["Mullet Falls MT", "Southern Cali", "France", "New York", "California", "Ventura",
            "Pennsylvania", "Mexico", "Hawaii", ""], parks.Select(p => p.Location));
        string[] stems = ["skhan", "sksl2", "skmar", "skny", "skven", "skss", "skph", "skbul", "skb1", "skhvn"];
        string[] photos = ["07", "04", "01", "03", "06", "02", "05", "08", "09", "00"];
        string[] renders = ["06", "04", "01", "03", "07", "02", "05", "08", "09", "10"];
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(install, "CD.WAD"));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;

        foreach (var park in parks)
        {
            var stem = stems[park.Index];
            Assert.Equal((stem + ".psx", stem + "_t.trg", stem + "_o.psx", stem + "_l.psx"),
                (park.GeometryFile, park.TriggerFile, park.ObjectFile, park.TextureFile));
            Assert.True(ThpsPsxLevelCatalog.TryMatch(parks, park.GeometryFile.ToUpperInvariant(), out var match));
            Assert.Same(park, match);
            Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, stem + "_2.psx", out _));
            Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, park.ObjectFile, out _));
            Assert.Equal("s2levl" + photos[park.Index] + ".bmp", park.MenuArtwork);
            Assert.Equal("s2rend" + renders[park.Index] + ".bmp", park.AlternateArtwork);

            var geometry = ThpsPsxLevelInstall.FindLoose(install, park);
            var member = ThpsPsxLevelInstall.FindMember(disc, park);
            Assert.NotNull(geometry);
            Assert.NotNull(member);
            Assert.True(File.ReadAllBytes(geometry).AsSpan().SequenceEqual(member.ReadBytes()), park.GeometryFile);
            var directory = Path.GetDirectoryName(geometry)!;
            foreach (var filename in new[] { park.TriggerFile, park.ObjectFile, park.TextureFile,
                         park.MenuArtwork, park.AlternateArtwork })
            {
                var loose = FileSystemAssetSource.FindRelativeFile(directory, filename);
                var packed = ThpsPsxLevelInstall.FindDiscMember(disc, filename);
                Assert.NotNull(loose);
                Assert.NotNull(packed);
                Assert.True(File.ReadAllBytes(loose).AsSpan().SequenceEqual(packed.ReadBytes()), filename);
            }
        }
        Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, "sked.psx", out _));
    }

    [CorpusFact]
    public void RejectsWrongGameNameTruncatedImageAndInvalidTablePointers()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps2ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation executable is unavailable.");
        var bytes = File.ReadAllBytes(executable);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes, ThpsPsxLevelCatalog.Thps1ExecutableName));
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes.AsSpan(0, bytes.Length - 1)));
        const int table = 0xA8C44;
        const int stride = 0x174;
        foreach (var pointer in new[] { table + 0x14, table + 9 * stride + 0x14, table + stride + 0x40,
                     table + stride + 0x30, table + 9 * stride + 4 })
        {
            var malformed = (byte[])bytes.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(pointer), uint.MaxValue);
            Assert.Empty(ThpsPsxLevelCatalog.Read(malformed));
        }
    }

    [CorpusFact]
    public void OriginalDemoDoesNotClaimTheRetailParkTable()
    {
        var executable = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE");
        Assert.SkipWhen(executable is null, "The May 2000 PlayStation demo is unavailable.");
        Assert.Empty(ThpsPsxLevelCatalog.Read(File.ReadAllBytes(executable)));
    }
}
