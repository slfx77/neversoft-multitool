// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawJ2MeLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-11-9, J2ME - Final; 1.0.83-1330e9a8)")]
    [InlineData("Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)")]
    public void OriginalJarAndLooseChunksUseTheSameAuthoredScenesAndPng(string build)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var package = MobileCorpus.PackageIn(install);
        var primaryPath = Path.Combine(install, "Contents", "game.0");
        var loaderPath = Path.Combine(install, "Contents", "i.class");
        Assert.SkipUnless(File.Exists(package) && File.Exists(primaryPath) && File.Exists(loaderPath),
            "Original American Wasteland handset media unavailable.");
        var token = TestContext.Current.CancellationToken;
        Assert.True(ThawJ2MeLevelCatalog.ContainsScenes(package, token));

        using var jar = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(jar);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(jar);
        Assert.NotNull(backend);
        var primary = Assert.Single(backend.FindAllByName("game.0"));
        using var nested = jar.TryOpenNested(primary, token);
        using var looseArchive = ArchiveFileSystem.TryOpen(primaryPath);
        Assert.NotNull(nested);
        Assert.NotNull(looseArchive);

        var catalog = new ThawJ2MeLevelCatalog();
        var packedRows = catalog.ReadArchive(backend, primary, nested, token);
        var looseRows = catalog.ReadLoose(primaryPath, looseArchive, token);
        Assert.Equal(["member_025", "member_027", "member_029"], packedRows.Select(row => row.MemberSelection));
        Assert.Equal(packedRows.Select(row => row.MemberSelection), looseRows.Select(row => row.MemberSelection));
        Assert.All(packedRows, row => Assert.Same(primary, Assert.IsType<ArchiveAssetSource>(row.Member).Entry));
        Assert.All(looseRows, row => Assert.Equal(primaryPath, row.Member.FileSystemPath));

        var original = ThawGraphBundleFile.Parse(JamdatArchive.ReadData(primaryPath), File.ReadAllBytes(loaderPath),
            token: token);
        var members = new[] { 25, 27, 29 };
        for (var i = 0; i < members.Length; i++)
        {
            var expected = ThawSceneRenderer.Render(original, members[i], token);
            foreach (var row in new[] { packedRows[i], looseRows[i] })
            {
                var image = row.Render(Level2DLayer.Art, token);
                Assert.NotNull(image);
                Assert.Equal((expected.Viewport.Width, expected.Viewport.Height), (image.Value.Width, image.Value.Height));
                Assert.Equal(expected.Pixels, image.Value.Rgba);
            }
        }

        var folder = Directory.CreateTempSubdirectory("nmt-thaw-handset-");
        try
        {
            var expected = ThawSceneRenderer.Render(original, 25, token);
            var target = Path.Combine(folder.FullName, "level.png");
            Assert.Equal((expected.Viewport.Width, expected.Viewport.Height),
                packedRows[0].ExportPng(target, Level2DLayer.Art, token));
            using var image = Image.Load<Rgba32>(target);
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            Assert.Equal(expected.Pixels, pixels);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
