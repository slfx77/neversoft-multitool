// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-12-3, J2ME - Final; 1.53)")]
    [InlineData("Tony Hawk's Underground (2004-2-15, J2ME - Final; 1.68.0)")]
    public void OriginalJarAndExtractedInstallExposeTheSameSevenSpawnViews(string build)
    {
        var token = TestContext.Current.CancellationToken;
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var jar = MobileCorpus.PackageIn(install);
        Assert.SkipWhen(!Directory.Exists(install) || !File.Exists(jar), "Original Underground handset build unavailable.");
        Assert.True(HandsetLevelArchiveCatalog.HasSceneInputs(jar, token));
        var directoryLevels = ThugGameMidletLevelCatalog.ReadFolder(install, token);
        Assert.Equal(["l0", "l1", "l2", "l3", "l4", "l5", "l6"], directoryLevels.Select(level => level.DisplayName));
        Assert.Throws<InvalidDataException>(() => directoryLevels[0].ExportPng(
            Path.Combine(install, "Contents", "s.seq"), Level2DLayer.Art, token));

        IReadOnlyList<HandsetLevel2DSource> archiveLevels;
        using (var fileSystem = ArchiveFileSystem.TryOpen(jar))
        {
            Assert.NotNull(fileSystem);
            var archive = ArchiveAssetBackend.TryBorrowLegacy(fileSystem);
            Assert.NotNull(archive);
            archiveLevels = HandsetLevelArchiveCatalog.ReadEarlyLevels(archive, token).ToArray();
            Assert.Equal(directoryLevels.Count, archiveLevels.Count);
        }

        for (var index = 0; index < archiveLevels.Count; index++)
        {
            var level = archiveLevels[index];
            Assert.Equal(directoryLevels[index].DisplayName, level.DisplayName);
            Assert.Equal(level.DisplayName + ".bin", level.Member.EntryName);
            var art = level.Render(Level2DLayer.Art);
            Assert.NotNull(art);
            Assert.Equal((128, 80), (art.Value.Width, art.Value.Height));
            Assert.Equal(directoryLevels[index].Render(Level2DLayer.Art)!.Value.Rgba, art.Value.Rgba);
            Assert.Null(level.Render(Level2DLayer.CollisionHeightfield));
        }

        var park = archiveLevels[0];
        Assert.Throws<InvalidDataException>(() => park.ExportPng(jar, Level2DLayer.Art, token));
        var directory = Directory.CreateTempSubdirectory("nmt-thug-level-");
        try
        {
            var target = Path.Combine(directory.FullName, "l0.png");
            Assert.Equal((128, 80), park.ExportPng(target, Level2DLayer.Art, token));
            var png = StandardImageFile.Parse(File.ReadAllBytes(target));
            Assert.Equal(park.Render(Level2DLayer.Art)!.Value.Rgba, Assert.Single(png.Textures).Pixels);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
