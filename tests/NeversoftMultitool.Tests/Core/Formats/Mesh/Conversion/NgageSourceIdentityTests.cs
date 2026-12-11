// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageSourceIdentityTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RecognizesTheOriginalArchiveAndItsContainingFolder()
    {
        var path = NgageStartupFixture.PathToArchive(paths);
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        Assert.True(await NgageLevelCatalog.MatchesRetailSourceAsync(Assert.IsType<BrowserSnapshot>(session.Current), token));

        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(path)!), token);
        Assert.True(await NgageLevelCatalog.MatchesRetailSourceAsync(Assert.IsType<BrowserSnapshot>(session.Current), token));
    }

    [Fact]
    public async Task AReusedArchiveNameAndRegionNamesDoNotSetTheGameIdentity()
    {
        var folder = Directory.CreateTempSubdirectory("nmt-ngage-source-");
        try
        {
            var path = Path.Combine(folder.FullName, "game_data.dz");
            using (var file = File.Create(path))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                zip.CreateEntry("SkBurn.psx");
                zip.CreateEntry("SkRos.psx");
            }

            var token = TestContext.Current.CancellationToken;
            await using var session = new BrowserSession();
            await session.ReplaceAsync(new ExploreArchiveSource(path), token);
            Assert.False(await NgageLevelCatalog.MatchesRetailSourceAsync(Assert.IsType<BrowserSnapshot>(session.Current), token));

            await session.ReplaceAsync(new FolderAssetSource(folder.FullName), token);
            Assert.False(await NgageLevelCatalog.MatchesRetailSourceAsync(Assert.IsType<BrowserSnapshot>(session.Current), token));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
