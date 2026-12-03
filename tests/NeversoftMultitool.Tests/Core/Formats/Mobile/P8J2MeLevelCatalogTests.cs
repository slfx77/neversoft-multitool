// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8J2MeLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Project 8 (2007-2-23, J2ME - Final; 1.2.9)")]
    [InlineData("Tony Hawk's Project 8 (2006-11-3, J2ME - Final; 01.01.02)")]
    [InlineData("Tony Hawk's Project 8 (2006-10-19, J2ME - Final; 01.01.01-085129bd)")]
    [InlineData("Tony Hawk's Project 8 (2006-10-19, J2ME - Final; 1.1.1-04668905)")]
    public void OriginalAndExtractedScenesHaveTheSameFiveSelectionsAndOverview(string build)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var original = MobileCorpus.PackageIn(install);
        Assert.SkipUnless(File.Exists(original) && Directory.Exists(install), "P8 handset corpus unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = new P8J2MeLevelCatalog();
        var loose = catalog.ReadFolder(install, token);
        using var jar = ArchiveFileSystem.TryOpen(original);
        Assert.NotNull(jar);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(jar);
        Assert.NotNull(backend);
        var packed = catalog.ReadArchive(backend, token);
        Assert.Equal(["level_00", "level_01", "level_02", "level_03", "level_04"],
            packed.Select(level => level.MemberSelection));
        Assert.Equal(loose.Select(level => level.MemberSelection), packed.Select(level => level.MemberSelection));
        Assert.All(packed, level => Assert.Same(backend, Assert.IsType<ArchiveAssetSource>(level.Member).Backend));
        Assert.All(loose, level => Assert.StartsWith(Path.Combine(install, "Contents") + Path.DirectorySeparatorChar,
            Assert.IsType<FileSystemAssetSource>(level.Member).FileSystemPath, StringComparison.OrdinalIgnoreCase));

        var scene = P8SceneFile.Read(original);
        var level = scene.Levels[0];
        var view = P8SceneRenderer.Overview(P8SceneRenderer.GetBounds(scene, level));
        var expected = P8SceneRenderer.Render(scene, level, view).Composite;
        foreach (var selection in new[] { loose[0], packed[0] })
        {
            var image = selection.Render(Level2DLayer.Art, token);
            Assert.NotNull(image);
            Assert.Equal((view.Width, view.Height), (image.Value.Width, image.Value.Height));
            Assert.Equal(expected, image.Value.Rgba);
        }
    }

    [Fact]
    public void MixedInstallRetainsEachJarAndOnlyHidesByteIdenticalLooseLevels()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-p8-folder-levels-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var first = Path.Combine(directory.FullName, "first.jar");
            var second = Path.Combine(directory.FullName, "second.jar");
            var resources = P8SceneFileTests.Fixture();
            P8SceneFileTests.WriteJar(first, resources);
            resources[94][0]++;
            P8SceneFileTests.WriteJar(second, resources);
            var contents = Path.Combine(directory.FullName, "Contents");
            ZipFile.ExtractToDirectory(first, contents);

            var levels = new P8J2MeFolderLevels();
            levels.AddExtracted(Path.Combine(contents, "a.class"), token);
            Assert.Equal(5, levels.UnmatchedExtracted.Count());
            using var secondJar = ArchiveFileSystem.TryOpen(second);
            Assert.NotNull(secondJar);
            var secondBackend = ArchiveAssetBackend.TryBorrowLegacy(secondJar);
            Assert.NotNull(secondBackend);
            Assert.Equal(5, levels.ReadPacked(secondBackend, token).Count);
            Assert.Equal(5, levels.UnmatchedExtracted.Count());

            using var firstJar = ArchiveFileSystem.TryOpen(first);
            Assert.NotNull(firstJar);
            var firstBackend = ArchiveAssetBackend.TryBorrowLegacy(firstJar);
            Assert.NotNull(firstBackend);
            Assert.True(HandsetLevelArchiveCatalog.HasSceneInputs(first, token));
            var originalRows = levels.ReadPacked(firstBackend, token);
            Assert.Equal(5, originalRows.Count);
            Assert.All(originalRows, row => Assert.Same(firstBackend, Assert.IsType<ArchiveAssetSource>(row.Member).Backend));
            Assert.Empty(levels.UnmatchedExtracted);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void DiscoveryDefersImageDecodingAndDoesNotBorrowTheNextFoldersScene()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-p8-level-index-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var catalog = new P8J2MeLevelCatalog();
            var validJar = Path.Combine(directory.FullName, "valid.jar");
            P8SceneFileTests.WriteJar(validJar, P8SceneFileTests.Fixture());
            var firstRoot = Path.Combine(directory.FullName, "first");
            ZipFile.ExtractToDirectory(validJar, firstRoot);
            var first = catalog.ReadFolder(firstRoot, token);
            Assert.Equal(5, first.Count);
            Assert.NotNull(first[0].Render(Level2DLayer.Art, token));

            var secondJar = Path.Combine(directory.FullName, "broken.jar");
            var bad = P8SceneFileTests.Fixture();
            bad[96] = [0, 1, 255];
            P8SceneFileTests.WriteJar(secondJar, bad);
            var secondRoot = Path.Combine(directory.FullName, "second");
            ZipFile.ExtractToDirectory(secondJar, secondRoot);
            var second = catalog.ReadFolder(secondRoot, token);
            Assert.Equal(5, second.Count);
            Assert.Throws<InvalidDataException>(() => second[0].Render(Level2DLayer.Art, token));
            Assert.NotNull(first[1].Render(Level2DLayer.Art, token));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
