// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Game = NeversoftMultitool.Core.Formats.Mesh.Psp.PspLevelCompositionManifest.Game;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspProject8ParkCatalogTests(TestPaths paths)
{
    private const string Final = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const string Revision = "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";
    private static readonly (string Title, string Stem)[] PublicMenu =
    [
        ("TRAINING", "Z_Training"), ("SUBURBS", "Z_Houses"), ("DOWNTOWN", "Z_shops"),
        ("CITY CENTER", "Z_Center"), ("HIGH SCHOOL", "Z_InSchool"), ("CAR FACTORY", "Z_CF"),
        ("CRETE PARK", "Z_CretePark"), ("FUN PARK", "Z_FunPark"), ("Chicago", "Z_CH"),
        ("The Mall", "Z_MA"), ("Minneapolis", "Z_DN"), ("Alcatraz", "Z_Alc"),
        ("Phoenix", "Z_DJ"), ("Hawaii", "Z_HI"), ("The Ruins", "Z_SV2")
    ];

    [CorpusTheory]
    [InlineData(Final, true)]
    [InlineData(Revision, false)]
    public void CareerAndClassicMenusUseTheirOwnOriginalScenes(string build, bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The Project 8 PSP installation is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var root = Path.Combine(install, "PSP_GAME", "USRDIR");
        var wad = Path.Combine(root, "datap.wad");
        Assert.SkipUnless(packed ? File.Exists(wad) : Directory.Exists(Path.Combine(root, "datap")),
            "The Project 8 PSP data is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = packed ? ArchiveAssetBackend.TryOpen(wad) : null;
        using var lease = backend?.FileSystem;
        if (packed)
        {
            Assert.NotNull(backend);
        }
        var parks = backend is null ? PspRemixParkCatalog.ReadLoose(install, token) :
            PspRemixParkCatalog.ReadArchive(backend, token);
        Assert.Equal(PublicMenu, parks.Select(park => (park.Name, park.LevelStem)).ToArray());
        Assert.All(parks, park => Assert.Equal(Game.Project8, park.Game));
        Assert.Null(parks[0].Sky);
        Assert.Equal("Center_Sky.psp_level", parks[1].Sky?.EntryName, ignoreCase: true);
        Assert.Equal("TestLevel_Sky.psp_level", parks[8].Sky?.EntryName, ignoreCase: true);
        Assert.Equal(parks[10].MenuIndex + 2, parks[11].MenuIndex);

        if (backend is null)
        {
            return;
        }
        var main = Assert.IsType<ArchiveAssetSource>(PspRemixParkCatalog.ResolveMain(parks[1], token));
        Assert.Same(backend, main.Backend);
        Assert.Equal("worlds/worldzones/z_houses/z_houses.psp_level", main.Entry.FullName.Replace('\\', '/'), ignoreCase: true);
        var selection = PspRemixParkCatalog.TryResolveScene(main, token);
        Assert.NotNull(selection);
        Assert.Same(main, selection.Main);
        var sky = Assert.IsType<ArchiveAssetSource>(selection.Sky);
        Assert.Same(backend, sky.Backend);
        Assert.Equal("skies/center_sky/center_sky.psp_level", sky.Entry.FullName.Replace('\\', '/'), ignoreCase: true);

        var marseilles = Assert.Single(backend.FileSystem.FindAllByName("z_ms.psp_level"));
        var raw = PspRemixParkCatalog.TryResolveScene(new ArchiveAssetSource(backend, marseilles), token);
        Assert.NotNull(raw);
        Assert.Equal("Level_Z_MS", raw.StructureName, ignoreCase: true);
    }

    [Fact]
    public void MixedManifestOwnersAndForeignSceneRootsAreRejected()
    {
        var temporary = Directory.CreateTempSubdirectory("nmt-psp-menu-");
        try
        {
            var data = Path.Combine(temporary.FullName, "datap");
            var project8 = Create(PspRemixParkPaths.Project8Manifest);
            var scene = Create("worlds/worldzones/z_ch/z_ch.psp_level");
            Assert.Equal(project8, PspRemixParkCatalog.FindLooseSource(scene));
            Assert.Null(PspRemixParkPaths.DataForLevel(Create("elsewhere/worldzones/z_ch/z_ch.psp_level")));
            Create(PspRemixParkPaths.Manifest);
            Assert.Null(PspRemixParkCatalog.FindLooseSource(scene));
            Assert.Empty(PspRemixParkCatalog.ReadLoose(data, TestContext.Current.CancellationToken));

            string Create(string relative)
            {
                var file = Path.GetFullPath(relative, data);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, [0]);
                return file;
            }
        }
        finally
        {
            temporary.Delete(true);
        }
    }
}
