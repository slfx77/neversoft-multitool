// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thug2XbxParkCatalogTests(TestPaths paths)
{
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private const string Windows = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
    private static readonly (string Stem, string Title, string Image)[] RetailMenu =
    [
        ("TR", "Training", "training"), ("BO", "Boston", "boston"), ("BA", "Barcelona", "barcelona"),
        ("BE", "Berlin", "berlin"), ("AU", "Australia", "australia"), ("NO", "New Orleans", "new_orleans"),
        ("ST", "Skatopia", "skatopia"), ("SE", "Pro Skater", "secret_1"), ("SE2", "The Triangle", "secret_2"),
        ("SC", "School 1", "school"), ("PH", "Philly", "philly"), ("DJ", "Downhill Jam", "downhill"),
        ("LA", "Los Angeles", "los_angeles"), ("CA", "Canada", "canada"), ("AP", "Airport", "airport")
    ];

    [CorpusTheory]
    [InlineData(Xbox, true)]
    [InlineData(Windows, true)]
    [InlineData(Windows, false)]
    public void ShippingMenuOwnsAllPlayableScenesSkiesAndDefaultPictures(string release, bool extracted)
    {
        var (game, data) = GetInstall(release);
        var prefix = extracted ? "pre/qb_scripts/" : "";
        var manifest = FileSystemAssetSource.FindRelativeFile(data, prefix + "scripts/game/levels.qb");
        Assert.SkipWhen(manifest == null, "The selected THUG2 script layout is unavailable.");
        var input = extracted ? new FileInfo(manifest).Directory!.Parent!.Parent!.FullName : game;
        Assert.Equal(manifest, Thug2XbxParkCatalog.FindManifest(input));
        Assert.Equal(data, Thug2XbxParkCatalog.FindDataDirectory(manifest));
        var parks = Thug2XbxParkCatalog.Read(input, TestContext.Current.CancellationToken);
        var variants = extracted ? 1 : 2;
        Assert.Equal(variants * RetailMenu.Length, parks.Count);
        for (var i = 0; i < RetailMenu.Length; i++)
        {
            var (stem, title, image) = RetailMenu[i];
            var sceneRoot = extracted ? $"pre/{stem}scn/" : "";
            for (var variant = 0; variant < variants; variant++)
            {
                var network = variant == 1;
                var selector = network ? stem + "_net" : stem;
                var row = parks[variants * i + variant];
                Assert.Equal((i, selector, title, network), (row.MenuIndex, row.LevelStem, row.Name, row.IsNetworkVariant));
                Assert.Equal($"{sceneRoot}levels/{stem}/{selector}.scn.xbx", Relative(row.ScenePath), ignoreCase: true);
                Assert.Equal($"{sceneRoot}levels/{stem}_sky/{stem}_sky.scn.xbx", Relative(row.SkyScenePath), ignoreCase: true);
                Assert.NotNull(row.ArtworkPath);
                Assert.Equal($"images/loadscrn_{image}.img.xbx", Relative(row.ArtworkPath), ignoreCase: true);
            }
        }
        Assert.Equal(manifest, Thug2XbxParkCatalog.FindManifest(parks[0].ScenePath));
        if (!extracted || release == Xbox)
        {
            Assert.Equal(manifest, Thug2XbxParkCatalog.FindManifest(game));
        }
        string Relative(string path) => Path.GetRelativePath(data, path).Replace('\\', '/');
    }

    [CorpusFact]
    public void CatalogRequiresSkyTextureAndIntactMenuButAllowsMissingArtworkAndCollision()
    {
        var (_, original) = GetInstall(Windows);
        var levels = FileSystemAssetSource.FindRelativeFile(original, "scripts/game/Levels.qb");
        var menu = FileSystemAssetSource.FindRelativeFile(original, "scripts/game/menu/gamemenu_levelselect.qb");
        Assert.SkipWhen(levels == null || menu == null, "Direct THUG2 Windows scripts are unavailable.");
        var token = TestContext.Current.CancellationToken;
        const string prefix = "nmt-thug2-pc-parks-";
        var temp = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var data = Path.Combine(temp.FullName, "Data");
            string Child(string relative)
            {
                var path = Path.Combine(data, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return path;
            }
            File.Copy(levels, Child("scripts/game/Levels.qb"));
            var menuPath = Child("scripts/game/menu/gamemenu_levelselect.qb");
            File.Copy(menu, menuPath);
            foreach (var member in new[] { "TR/TR.scn", "TR/TR.tex", "TR_sky/TR_sky.scn" })
            {
                File.WriteAllBytes(Child("levels/" + member + ".xbx"), [1]);
            }
            Assert.Empty(Thug2XbxParkCatalog.Read(data, token));
            File.WriteAllBytes(Child("levels/TR_sky/TR_sky.tex.xbx"), [1]);
            var training = Assert.Single(Thug2XbxParkCatalog.Read(data, token));
            Assert.Equal("Training", training.Name);
            Assert.Null(training.ArtworkPath);
            var changed = File.ReadAllBytes(menuPath);
            changed[0] ^= 1;
            File.WriteAllBytes(menuPath, changed);
            Assert.Empty(Thug2XbxParkCatalog.Read(data, token));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), prefix);
        }
    }

    private (string Game, string Data) GetInstall(string release)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "The THUG2 retail corpus is unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(release));
        var windows = release == Windows;
        var game = windows ? Path.Combine(root, "Installed", "Tony Hawk's Underground 2", "Game") : root;
        var data = Path.Combine(game, windows ? "Data" : "data");
        return (game, data);
    }
}
