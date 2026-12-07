// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class Thps3PsxLevelCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";

    [CorpusFact]
    public void OriginalMenuLinksNineFixedParksToTheirTriggersAndDiscMembers()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps3ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var install = Path.GetDirectoryName(executable)!;
        var token = TestContext.Current.CancellationToken;
        var parks = ThpsPsxLevelInstall.ReadCatalog(executable, token);
        Assert.Equal(["Foundry", "Los Angeles", "Rio De Janeiro", "Suburbia", "Airport", "Skater Island",
            "Canada", "Tokyo", "Downhill"], parks.Select(park => park.Name));
        Assert.Equal(["Somewhere", "CA", "Brazil", "USA", "", "Rhode Island", "", "Japan", ""],
            parks.Select(park => park.Location));
        string[] stems = ["aafoun", "aala", "aario", "aaburb", "aaair", "aaskil", "aacana", "aajap", "aadnhl"];
        string[] photos = ["pari", "LA", "Rio", "burb", "air", "skil", "cana", "jap", "burb"];
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(install, "CD.WAD"));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        foreach (var park in parks)
        {
            var stem = stems[park.Index];
            Assert.Equal((stem + ".psx", stem + "_t.trg", stem + "_o.psx", stem + "_l.psx"),
                (park.GeometryFile, park.TriggerFile, park.ObjectFile, park.TextureFile));
            Assert.Equal("s3lv" + photos[park.Index] + ".bmp", park.MenuArtwork);
            Assert.Equal("s3mv" + photos[park.Index] + ".bmp", park.AlternateArtwork);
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
            var nodes = TrgFile.Parse(reader, park.TriggerFile).Nodes;
            Assert.Contains(nodes.Where(node => node.Commands is not null).SelectMany(node => node.Commands!),
                command => command is { Opcode: 0x80, Args: [string name, ..] } &&
                           name.Equals(stem, StringComparison.OrdinalIgnoreCase));
        }
        Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, "sked1.psx", out _));
        Assert.False(ThpsPsxLevelCatalog.TryMatch(parks, "aafoun_2.psx", out _));

        var tokyo = parks.Single(park => park.Name == "Tokyo");
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = ThpsPsxLevelInstall.FindMember(disc, tokyo)!,
            FileName = tokyo.GeometryFile, OutputStem = "aajap", SourceKind = ModelSourceKind.Psx,
            ThpsPsxLevel = tokyo, IncludeLevelObjects = true, CancellationToken = token
        });
        Assert.Equal(8777, model.TriangleCount);
        // 86 named textures plus the library's white tile whose checksum is 0, opaque and as a half-blend bake:
        // 297 triangles index it, and the texture hash treats 0 as an ordinary key.
        Assert.Equal(88, model.Textures.Count);
        Assert.True(BlendPackageManifest.FromDocument(model, "Tokyo.blend").FrameParkOnOpen);
    }

    [CorpusFact]
    public void EmptyCaptionsRequireAValidPointerToAnEmptyString()
    {
        var executable = paths.FindSampleFile(Build, ThpsPsxLevelCatalog.Thps3ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var bytes = File.ReadAllBytes(executable);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes, ThpsPsxLevelCatalog.Thps2ExecutableName));
        const int airport = 0xA9C04 + 4 * 0x174;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(airport + 4), uint.MaxValue);
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes));
    }
}
