using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps3Ps2PackagedLevelTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private const string Main = "Levels/Tut/Tut.bsp";
    private const string Sky = "Levels/Sk3Ed_Bch_Sky/Sk3Ed_Bch_Sky.bsp";

    [CorpusFact]
    public void OriginalWadParsesTutorialsWithTheBeachSkyAndSeparateDictionaries()
    {
        var wad = ArchiveAssetBackend.TryOpen(RetailPath("SKATE3.WAD"));
        Assert.NotNull(wad);
        using var wadOwner = wad.FileSystem;
        var package = Assert.Single(wad.FindAllByName("TutBSP.pre"));
        var main = wad.TryOpenNested(package, TestContext.Current.CancellationToken);
        Assert.NotNull(main);
        using var mainOwner = main.FileSystem;
        var source = new ArchiveAssetSource(main, Assert.Single(main.FindAllByName("Tut.bsp")));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "Tut", SourceKind = ModelSourceKind.RenderWareBsp,
            CancellationToken = TestContext.Current.CancellationToken
        });
        var entry = Assert.Single(document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>());
        Assert.Equal("Tutorials", entry.DisplayName);
        Assert.Equal(Sky, entry.SkyAssetPath, ignoreCase: true);
        Assert.Equal(0x808080u, Assert.Single(document.NativeMetadata.OfType<PsxSkyBackdropMetadata>()).SkyColor);
        Assert.Contains(document.Textures, texture => texture.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Contains(document.Textures, texture => texture.Name.StartsWith("level__", StringComparison.Ordinal));
        Assert.Contains(document.Meshes.SelectMany(mesh => mesh.Primitives),
            primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());
    }

    [CorpusFact]
    public void LevelPreUsesItsSiblingQbAndRejectsADuplicateSky()
    {
        var manifest = File.ReadAllBytes(RetailPath(Path.Combine("SKATE3", "Scripts", "levels.qb")));
        var directory = Directory.CreateTempSubdirectory("nmt-thps3-level-");
        try
        {
            var pre = directory.CreateSubdirectory(Path.Combine("SKATE3", "pre")).FullName;
            WritePackage("qb.pre", "Scripts/levels.qb", manifest);
            var mainPath = WritePackage("scene.pre", Main, [1]);
            WritePackage("other.pre", Sky, [2]);
            var main = ArchiveAssetBackend.TryOpen(mainPath);
            Assert.NotNull(main);
            using var owner = main.FileSystem;
            var source = new ArchiveAssetSource(main, Assert.Single(main.Entries));
            var entry = Thps3Ps2LevelPackages.Read(source, sky => Assert.Equal(new byte[] { 2 }, sky.ReadBytes()),
                TestContext.Current.CancellationToken);
            Assert.NotNull(entry);
            Assert.Equal("Tutorials", entry.DisplayName);
            WritePackage("duplicate.pre", Sky, [3]);
            Assert.Null(Thps3Ps2LevelPackages.Read(source, _ => Assert.Fail("The sky is ambiguous."),
                TestContext.Current.CancellationToken));

            string WritePackage(string name, string member, byte[] contents)
            {
                var path = Path.Combine(pre, name);
                File.WriteAllBytes(path, ScriptSourceScannerFixture.BuildPre((member, contents)));
                return path;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StandalonePreKeepsTheSelectedLevelAvailableWithoutLookingOutsideItsOwner()
    {
        using var files = new ScriptSourceScannerFixture();
        var token = TestContext.Current.CancellationToken;
        var path = await files.WriteFileAsync("TutBSP.pre", ScriptSourceScannerFixture.BuildPre((Main, [1])), token);
        var archive = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var source = new ArchiveAssetSource(archive, Assert.Single(archive.Entries));
        Assert.Null(Thps3Ps2LevelPackages.Read(source, _ => Assert.Fail("A standalone PRE has no sky owner."), token));
        Assert.Equal(new byte[] { 1 }, source.ReadBytes());
    }

    private string RetailPath(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail disc is unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), relative);
        Assert.SkipUnless(File.Exists(file), $"The retail source {relative} is unavailable.");
        return file;
    }
}
