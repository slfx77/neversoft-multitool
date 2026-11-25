// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Thug2Ps2ParkCatalogTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";

    // Shipping menu order. The scene identifier and default loading image come from the matched level definition.
    private static readonly (string Name, string Stem, string Image)[] RetailParks =
    [
        ("Training", "TR", "training"), ("Boston", "BO", "boston"), ("Barcelona", "BA", "barcelona"),
        ("Berlin", "BE", "berlin"), ("Australia", "AU", "australia"), ("New Orleans", "NO", "new_orleans"),
        ("Skatopia", "ST", "skatopia"), ("Pro Skater", "SE", "secret_1"), ("The Triangle", "SE2", "secret_2"),
        ("School 1", "SC", "school"), ("Philly", "PH", "philly"), ("Downhill Jam", "DJ", "downhill"),
        ("Los Angeles", "LA", "los_angeles"), ("Canada", "CA", "canada"), ("Airport", "AP", "airport")
    ];

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetailMenuSelectsTheSameNamedMainNetworkSkyAndDefaultArtwork(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Underground 2 PS2 builds are unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Build));
        var data = Path.Combine(install, "DATAP");
        var wad = Path.Combine(install, "DATAP.WAD");
        var manifest = FileSystemAssetSource.FindRelativeFile(data, "scripts/game/levels.qb");
        Assert.SkipWhen(packed ? !File.Exists(wad) : manifest is null, "Underground 2 PS2 source unavailable.");

        var token = TestContext.Current.CancellationToken;
        var backend = packed ? ArchiveAssetBackend.TryOpen(wad) : null;
        if (packed) Assert.NotNull(backend);
        using var owner = backend?.FileSystem;
        var parks = backend == null ? ThugPs2ParkCatalog.ReadLoose(install, token) :
            ThugPs2ParkCatalog.ReadArchive(backend, token);

        Assert.Equal(RetailParks.Length * 2, parks.Count);
        for (var i = 0; i < RetailParks.Length; i++)
        {
            var (name, stem, image) = RetailParks[i];
            for (var variant = 0; variant < 2; variant++)
            {
                var park = parks[i * 2 + variant];
                var network = variant == 1;
                var scene = network ? stem + "_net" : stem;
                Assert.Equal((name, scene, network), (park.Name, park.LevelStem, park.IsNetworkVariant));
                Assert.Null(park.OuterShell);
                Assert.Equal($"levels/{stem}/{scene}.geom.ps2", RelativePath(park.Scene), ignoreCase: true);
                Assert.Equal($"levels/{stem}_sky/{stem}_sky.geom.ps2", RelativePath(park.Sky), ignoreCase: true);
                Assert.Equal($"images/loadscrn_{image}.img.ps2", RelativePath(park.Artwork), ignoreCase: true);
            }
        }

        var triangle = Assert.Single(parks, park => park.LevelStem == "SE2_net");
        Assert.NotNull(triangle.Artwork);
        var tile = ThugPs2ParkArtwork.Read(triangle.Artwork, 96, token);
        Assert.Equal((96, 67), (tile.Width, tile.Height));
        // Average the 42 source RGB5551 texels at x=320..325 and stored y=221..227.
        Assert.Equal(new byte[] { 22, 40, 38, 255 }, tile.Pixels.Slice((33 * tile.Width + 48) * 4, 4).ToArray());

        string RelativePath(AssetSource? source)
        {
            if (backend == null)
                return Path.GetRelativePath(data, Assert.IsType<FileSystemAssetSource>(source).FileSystemPath)
                    .Replace('\\', '/');
            var archive = Assert.IsType<ArchiveAssetSource>(source);
            Assert.Same(backend, archive.Backend);
            return archive.Entry.FullName.Replace('\\', '/');
        }
    }
}
