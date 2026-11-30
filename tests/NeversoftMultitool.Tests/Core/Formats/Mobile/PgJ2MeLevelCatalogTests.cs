// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgJ2MeLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("5d860c0bc476b42595ec6aaa6852e9e1ad3e692838dd88adf3795e119474d066", 9)]
    [InlineData("06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e", 12)]
    public void OriginalAndNestedPackagesExposeTheSameAreasAndNativeView(string identity, int areaCount)
    {
        var original = MobileCorpus.Package(paths.SampleBuildsDir, identity);
        Assert.SkipUnless(File.Exists(original), "Proving Ground handset corpus unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = new PgJ2MeLevelCatalog();
        var loose = new FileSystemAssetSource(original);
        var rows = catalog.Read(loose, token);
        Assert.Equal(areaCount, rows.Count);
        Assert.Equal(Enumerable.Range(0, areaCount).Select(area => FormattableString.Invariant($"area_{area:D2}")),
            rows.Select(row => row.MemberSelection));
        Assert.All(rows, row => Assert.Same(loose, row.Member));

        var folder = Directory.CreateTempSubdirectory("nmt-pg-j2me-levels-");
        try
        {
            var outerPath = Path.Combine(folder.FullName, "collection.jar");
            using (var outer = ZipFile.Open(outerPath, ZipArchiveMode.Create))
            {
                using (var manifest = outer.CreateEntry("META-INF/MANIFEST.MF").Open())
                    manifest.Write("Manifest-Version: 1.0\r\n\r\n"u8);
                outer.CreateEntryFromFile(original, "games/park.jar");
            }

            using var archive = ArchiveFileSystem.TryOpen(outerPath);
            Assert.NotNull(archive);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
            Assert.NotNull(backend);
            var nested = new ArchiveAssetSource(backend, Assert.Single(backend.FindAllByName("park.jar")));
            var nestedRows = catalog.Read(nested, token);
            Assert.Equal(rows.Select(row => row.MemberSelection), nestedRows.Select(row => row.MemberSelection));
            Assert.All(nestedRows, row => Assert.Same(nested, row.Member));

            var source = PgSceneSource.Read(original, token);
            var nativeView = PgSceneRenderer.Prepare(source, 0, new PgSceneCamera(0, 0), token);
            var expected = PgSceneRenderer.Render(nativeView, token).Composite;
            foreach (var row in new[] { rows[0], nestedRows[0] })
            {
                var image = row.Render(Level2DLayer.Art, token);
                Assert.NotNull(image);
                Assert.Equal((nativeView.Profile.Width, nativeView.Profile.Height), (image.Value.Width, image.Value.Height));
                Assert.Equal(expected, image.Value.Rgba);
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
