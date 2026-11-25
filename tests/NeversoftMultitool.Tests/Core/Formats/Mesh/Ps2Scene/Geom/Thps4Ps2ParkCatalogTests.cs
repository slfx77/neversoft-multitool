// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Thps4Ps2ParkCatalogTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    [CorpusFact]
    public void PackedEditorParkLoadsItsSkyAndShellWithTheirTextures()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS4 PS2 install unavailable.");
        var wad = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Retail), "SKATE4.WAD");
        Assert.SkipWhen(!File.Exists(wad), "THPS4 PS2 disc archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var park = Assert.Single(ThugPs2ParkCatalog.ReadArchive(backend, token),
            row => row.LevelStem.Equals("sk4ed", StringComparison.OrdinalIgnoreCase));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = park.Scene, FileName = park.Scene.EntryName, OutputStem = park.LevelStem,
            SourceKind = ModelSourceKind.Ps2Geom, CancellationToken = token
        });
        foreach (var layer in new[] { "sky__", "level__", "shell__" })
        {
            Assert.Contains(document.Meshes, mesh => mesh.Name.StartsWith(layer, StringComparison.Ordinal));
            Assert.Contains(document.Textures, texture => texture.Name.StartsWith(layer, StringComparison.Ordinal));
        }
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetailCatalogKeepsAuthoredNamesAndSharedComponentsInTheirSource(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS4 PS2 install unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Retail));
        var disc = Path.Combine(install, "SKATE4.WAD");
        Assert.SkipWhen(packed ? !File.Exists(disc) : ThugPs2ParkCatalog.FindLooseManifest(install) is null,
            "THPS4 PS2 park data unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = packed ? ArchiveAssetBackend.TryOpen(disc) : null;
        if (packed) Assert.NotNull(backend);
        using var owner = backend?.FileSystem;
        var parks = backend is null ? ThugPs2ParkCatalog.ReadLoose(install, token) :
            ThugPs2ParkCatalog.ReadArchive(backend, token);

        string[] names = ["Alcatraz", "Carnival", "Shipyard", "Kona", "London", "College", "San Francisco",
            "Zoo", "Skateshop", "Hoffman", "Motox", "Created Park", "Created Park"];
        Assert.Equal(names, parks.Select(park => park.Name));
        Assert.All(parks, park => Assert.False(park.IsNetworkVariant));
        AssertMember(parks[0].Scene, "levels/alc/alc.geom.ps2");
        AssertMember(parks[0].Artwork, "images/loadscrn_alcatraz.img.ps2");
        foreach (var park in parks.Where(park => park.Name is "Hoffman" or "Motox"))
        {
            AssertMember(park.Sky, "levels/hof_sky/hof_sky.geom.ps2");
            AssertMember(park.Artwork, "images/loadscrn_chicago.img.ps2");
        }
        Assert.Equal(new[] { "sk4ed", "sk4ed2" }, parks.Where(park => park.Name == "Created Park")
            .Select(park => park.LevelStem), StringComparer.OrdinalIgnoreCase);
        AssertMember(parks[^2].OuterShell, "levels/sk4ed_shell/sk4ed_shell.geom.ps2");
        AssertMember(parks[^1].OuterShell, "levels/sk4ed2_shell/sk4ed2_shell.geom.ps2");

        void AssertMember(AssetSource? member, string expected)
        {
            string relative;
            if (backend is null)
            {
                var path = Assert.IsType<FileSystemAssetSource>(member).FileSystemPath;
                relative = Path.GetRelativePath(Path.Combine(install, "SKATE4"), path);
            }
            else
            {
                var archived = Assert.IsType<ArchiveAssetSource>(member);
                Assert.Same(backend, archived.Backend);
                relative = archived.Entry.FullName;
            }
            Assert.Equal(expected, relative.Replace('\\', '/').TrimStart('/'), ignoreCase: true);
        }
    }
}
