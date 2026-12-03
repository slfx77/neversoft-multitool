// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugScreenLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-11-14, J2ME - Final; 1.1.7)", "THUG", 2560)]
    [InlineData("Tony Hawk's Underground Level Pack (2004-6-6, J2ME - Final; 1.1.5)", "THUG_LevelPack", 1600)]
    public void EveryAuthoredLevelHasItsOwnSelectionInTheRetailJarAndFolder(string build, string package, int firstWidth)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var jar = MobileCorpus.PackageIn(path);
        Assert.SkipWhen(!Directory.Exists(path) || !File.Exists(jar), "Original Underground Screen package unavailable.");
        Assert.True(HandsetLevelArchiveCatalog.HasSceneInputs(jar, token));
        var loose = ThugScreenLevelCatalog.ReadFolder(path, token);
        Assert.Equal(["level_00", "level_01", "level_02", "level_03", "level_04"],
            loose.Select(level => level.MemberSelection));

        IReadOnlyList<HandsetLevel2DSource> packed;
        using (var fileSystem = ArchiveFileSystem.TryOpen(jar))
        {
            Assert.NotNull(fileSystem);
            var archive = ArchiveAssetBackend.TryBorrowLegacy(fileSystem);
            Assert.NotNull(archive);
            packed = HandsetLevelArchiveCatalog.ReadEarlyLevels(archive, token).ToArray();
            Assert.Equal(loose.Select(level => level.MemberSelection), packed.Select(level => level.MemberSelection));
            Assert.All(packed, level => Assert.Equal(package + "/levels.lvl",
                Assert.IsType<ArchiveAssetSource>(level.Member).Entry.FullName));
        }

        var first = packed[0].Render(Level2DLayer.Art);
        Assert.NotNull(first);
        Assert.Equal((firstWidth, 320), (first.Value.Width, first.Value.Height));
        Assert.Equal(loose[0].Render(Level2DLayer.Art)!.Value.Rgba, first.Value.Rgba);
        Assert.Contains(first.Value.Rgba, value => value != 0);
    }
}
