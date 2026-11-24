// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class ThugPs2ParkArtworkTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";

    [CorpusTheory]
    [InlineData("NJ", "loadscrn_jersey.img.ps2", false, 141, 242, 241)]
    [InlineData("NJ_net", "loadscrn_jersey.img.ps2", true, 141, 242, 241)]
    [InlineData("RU", "loadscrn_moscow.img.ps2", false, 59, 41, 56)]
    public void RetainedParkUsesItsOwnOriginalLoadingScreen(string stem, string image, bool useWad,
        int r, int g, int b)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Underground PS2 installation unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Build));
        var wadPath = Path.Combine(install, "SKATE5.WAD");
        var manifest = Path.Combine(install, "SKATE5", "Scripts", "game", "Levels.qb");
        Assert.SkipWhen(!File.Exists(useWad ? wadPath : manifest), "Underground PS2 source unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = useWad ? ArchiveAssetBackend.TryOpen(wadPath) : null;
        using var owner = backend?.FileSystem;
        if (useWad) Assert.NotNull(backend);
        var parks = backend is null ? ThugPs2ParkCatalog.ReadLoose(install, token) :
            ThugPs2ParkCatalog.ReadArchive(backend, token);
        var park = Assert.Single(parks, item => string.Equals(item.LevelStem, stem, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(park.Artwork);
        Assert.Equal(image, park.Artwork.EntryName, ignoreCase: true);
        if (backend is not null)
            Assert.Same(backend, Assert.IsType<ArchiveAssetSource>(park.Artwork).Backend);
        var tile = ThugPs2ParkArtwork.Read(park.Artwork, 96, token);
        Assert.Equal((96, 67), (tile.Width, tile.Height));
        // The printed park title is upright after reversing the stored row order. This center box covers
        // x=320..325 and stored y=221..227: expand each RGB5551 channel (v << 3 | v >> 2), then average 42 texels.
        Assert.Equal(new byte[] { (byte)r, (byte)g, (byte)b, 255 },
            tile.Pixels.Slice((33 * tile.Width + 48) * 4, 4).ToArray());
    }
}
