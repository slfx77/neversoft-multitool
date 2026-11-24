// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class ThugPs2ParkCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private static readonly string[] RetailStems =
    [
        "NJ", "NY", "FL", "SD", "HI", "VC", "SJ", "RU", "SE", "TestLevel", "SC", "DJ", "PH", "VN", "HN", "SC2",
        "mainmenu", "cas_bedroom", "nj_skateshop"
    ];

    [CorpusFact]
    public void OriginalLooseAndWadShareNamedOwnersAndUseExactArtwork()
    {
        var install = GetInstall();
        var manifest = ThugPs2ParkCatalog.FindLooseManifest(install);
        Assert.NotNull(manifest);
        var skate5 = Directory.GetParent(manifest)!.Parent!.Parent!.FullName;
        Assert.Equal(manifest, ThugPs2ParkCatalog.FindLooseManifest(manifest));
        Assert.Equal(manifest, ThugPs2ParkCatalog.FindLooseManifest(skate5));
        var token = TestContext.Current.CancellationToken;
        var loose = ThugPs2ParkCatalog.ReadLoose(manifest, token);
        Assert.Equal(RetailStems.SelectMany(stem => new[] { stem, stem + "_net" }), loose.Select(row => row.LevelStem));

        var wad = FileSystemAssetSource.FindRelativeFile(install, "SKATE5.WAD");
        Assert.SkipWhen(wad == null, "THUG PS2 root WAD is unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var archived = ThugPs2ParkCatalog.ReadArchive(backend, token);
        Assert.Equal(loose.Select(RowIdentity), archived.Select(RowIdentity));
        for (var i = 0; i < archived.Count; i++)
        {
            Assert.Equal(Components(loose[i]).Select(source => RelativeLoose(skate5, source)),
                Components(archived[i]).Select(source => RelativeArchive(backend, source)));
        }
        var newJersey = archived.Where(park => park.Name == "New Jersey").ToArray();
        Assert.Equal(new[] { "NJ", "NJ_net" }, newJersey.Select(park => park.LevelStem));
        Assert.Equal(new[] { false, true }, newJersey.Select(park => park.IsNetworkVariant));
        Assert.All(newJersey, row =>
        {
            Assert.Equal("levels/nj_sky/nj_sky.geom.ps2", RelativeArchive(backend, row.Sky));
            Assert.Null(row.OuterShell);
            Assert.Equal("images/loadscrn_jersey.img.ps2", RelativeArchive(backend, row.Artwork));
        });
        Assert.Equal("Old Hangar", archived.Single(park => park.LevelStem == "HN").Name);
        Assert.Equal("images/loadscrn_thps2_hang.img.ps2",
            RelativeArchive(backend, archived.Single(park => park.LevelStem == "HN").Artwork));
    }

    [CorpusFact]
    public void PartialInstallNeedsItsOwnUnsuffixedSkyButNotArtworkOrBothMainVariants()
    {
        var original = ThugPs2ParkCatalog.FindLooseManifest(GetInstall())!;
        var temp = Directory.CreateTempSubdirectory("nmt-thug-parks-");
        try
        {
            var install = Path.Combine(temp.FullName, "one");
            var skate5 = Path.Combine(install, "SKATE5");
            var manifest = Path.Combine(skate5, "Scripts", "game", "Levels.qb");
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            File.Copy(original, manifest);
            AddScene(skate5, "NJ", "NJ_net");
            AddScene(skate5, "NJ_Sky", "NJ_Sky_net");
            AddScene(skate5, "Default", "Default");
            AddScene(Path.Combine(temp.FullName, "two", "SKATE5"), "NJ_Sky", "NJ_Sky");
            var token = TestContext.Current.CancellationToken;
            Assert.Empty(ThugPs2ParkCatalog.ReadLoose(install, token));
            AddScene(skate5, "NJ_Sky", "NJ_Sky");
            var only = Assert.Single(ThugPs2ParkCatalog.ReadLoose(install, token));
            Assert.True(only.IsNetworkVariant);
            Assert.Equal("NJ_net", only.LevelStem);
            Assert.Equal("New Jersey", only.Name);
            Assert.Null(only.Artwork);
            Assert.Empty(ThugPs2ParkCatalog.ReadLoose(temp.FullName, token));
            var demo = Path.Combine(temp.FullName, "MTX");
            Directory.Move(install, demo);
            Assert.Null(ThugPs2ParkCatalog.FindLooseManifest(demo));
            Assert.Empty(ThugPs2ParkCatalog.ReadLoose(Path.Combine(demo, "SKATE5", "Scripts", "game", "Levels.qb"), token));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private string GetInstall()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds are unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Build));
        Assert.SkipWhen(ThugPs2ParkCatalog.FindLooseManifest(install) == null, "THUG PS2 shipping Levels.qb is unavailable.");
        return install;
    }

    private static (string Name, string Stem, bool Network) RowIdentity(ThugPs2ParkCatalog.Park row) =>
        (row.Name, row.LevelStem, row.IsNetworkVariant);

    private static AssetSource?[] Components(ThugPs2ParkCatalog.Park row) =>
        [row.Scene, row.Sky, row.OuterShell, row.Artwork];

    private static string? RelativeLoose(string skate5, AssetSource? source) => source == null ? null
        : Path.GetRelativePath(skate5, Assert.IsType<FileSystemAssetSource>(source).FileSystemPath)
            .Replace('\\', '/').ToLowerInvariant();

    private static string? RelativeArchive(ArchiveAssetBackend expectedOwner, AssetSource? source)
    {
        if (source is null) return null;
        var archive = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Same(expectedOwner, archive.Backend);
        return archive.Entry.FullName.Replace('\\', '/').ToLowerInvariant();
    }

    private static void AddScene(string skate5, string owner, string stem)
    {
        var folder = Directory.CreateDirectory(Path.Combine(skate5, "Levels", owner));
        File.WriteAllBytes(Path.Combine(folder.FullName, stem + ".geom.ps2"), [1]);
    }
}
