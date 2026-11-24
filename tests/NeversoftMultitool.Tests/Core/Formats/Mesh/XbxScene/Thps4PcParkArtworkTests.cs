// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thps4PcParkArtworkTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Alcatraz", "loadscrn_alcatrazimg.dat", 56, 48, 32)]
    [InlineData("College", "loadscrn_colimg.dat", 79, 68, 46)]
    public void NamedParkTileUsesItsOriginalLoadingImage(string name, string filename, int r, int g, int b)
    {
        var manifest = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Levels.qb");
        Assert.SkipWhen(manifest is null, "The THPS4 PC retail installation is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var park = Assert.Single(Thps4PcParkCatalog.Read(manifest, token), p => p.Name == name);
        Assert.NotNull(park.ArtworkPath);
        Assert.Equal(filename, Path.GetFileName(park.ArtworkPath), ignoreCase: true);
        var source = new FileSystemAssetSource(park.ArtworkPath);
        var tile = Thps4PcParkArtwork.Read(source, 96, token);
        Assert.Equal((96, 67), (tile.Width, tile.Height));
        // Independent box averages of the original 640x448 bottom-up BGRA bytes.
        byte[] center = [(byte)r, (byte)g, (byte)b, 255];
        Assert.Equal(center, tile.Pixels.Slice((33 * tile.Width + 48) * 4, 4).ToArray());
    }
}
