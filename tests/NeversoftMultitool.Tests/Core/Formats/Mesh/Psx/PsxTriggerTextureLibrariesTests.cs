// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>Texture libraries come from the level's trigger script, in the order it loads them.</summary>
public sealed class PsxTriggerTextureLibrariesTests(TestPaths paths)
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps1Final = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2Final = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3Final = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";

    private static readonly string[] LfaLibraries =
    [
        "LFA10_L.psx", "LFA11_L.psx", "LFA12_L.psx", "LFA13_L.psx", "LFA14_L.psx",
        "LFA15_L.psx", "LFA16_L.psx", "LFA17_L.psx", "LFA18_L.psx"
    ];

    /// <summary>
    ///     dem4_t.trg loads L5A5_L ahead of DEM4_G (no dem4_l ships); lfa10_t to lfa18_t
    ///     each load their own library ahead of the shared LFA1_O (no lfa1_l ships).
    /// </summary>
    [Fact]
    public void TheTriggerScriptNamesTheLibraries()
    {
        Assert.Equal(new[] { "L5A5_L.psx" }, Find(SpiderMan, "dem4_g.psx"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(LfaLibraries, Find(SpiderMan, "lfa1_o.psx"), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every textured face of the two files resolves an image, through both texture providers and the converter.</summary>
    [Theory]
    [InlineData(SpiderMan, "dem4_g.psx")]
    [InlineData(SpiderMan, "lfa1_o.psx")]
    // skros_t's two-player boot script loads SkRos_L ahead of the reduced bank.
    [InlineData(Thps1Final, "skroso2.psx")]
    // Banks wh_t's restart and interior nodes select after its boot script loaded INT_LIB and WH_LIB.
    [InlineData(Apocalypse, "wh_obj.psx")]
    [InlineData(Apocalypse, "int_obj.psx")]
    public void EveryTexturedFaceGetsAnImage(string build, string fileName)
    {
        var source = Open(build, fileName);
        var bytes = source.ReadBytes();
        var file = PsxMeshFile.Parse(bytes);
        Assert.NotNull(file);
        var hashes = file.Meshes
            .SelectMany(static mesh => mesh.Faces)
            .Where(static face => face.IsTextured)
            .Select(static face => face.TextureHash)
            .Distinct()
            .ToArray();
        Assert.NotEmpty(hashes);

        var provider = MeshCompanionResolver.BuildPsxTextureProvider(source, fileName, bytes);
        var fromFile = PsxTextureProviderFactory.FromFile(source.FileSystemPath!);
        Assert.All(hashes, hash =>
        {
            Assert.NotNull(provider(hash));
            Assert.NotNull(fromFile(hash));
        });

        var placedMeshes = file.Objects.Select(static item => (int)item.MeshIndex).ToHashSet();
        var placedHashes = file.Meshes
            .Where((_, meshIndex) => placedMeshes.Contains(meshIndex))
            .SelectMany(static mesh => mesh.Faces)
            .Where(static face => face.IsTextured)
            .Select(static face => face.TextureHash)
            .Distinct()
            .ToArray();
        Assert.NotEmpty(placedHashes);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.All(placedHashes, hash => Assert.Contains(document.Textures, texture =>
            texture.NativeChecksum == hash && texture.PngBytes is { Length: > 0 }));
    }

    /// <summary>A bank converted with one of its levels takes that level's library first.</summary>
    [Fact]
    public void ASharedBankTakesTheConvertedLevelsLibraryFirst()
    {
        var source = Open(SpiderMan, "lfa14_g.psx");
        var libraries = PsxTriggerTextureLibraries.FindLibraryNames(source, "LFA1_O.psx");
        Assert.Equal(LfaLibraries.Length, libraries.Count);
        Assert.Equal("LFA14_L.psx", libraries[0], ignoreCase: true);
        Assert.Equal(LfaLibraries.Order(StringComparer.OrdinalIgnoreCase),
            libraries.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     wh_t.trg's boot script loads INT_LIB and WH_LIB and sets the restart Re_WH_Start, whose commands spool
    ///     WH_Obj; the interior's nodes spool out WH_LIB and spool in INT2_LIB and INT3_LIB ahead of INT_Obj.
    ///     B4C97B55, which wh_obj names, is only in int_lib; int_obj's textures span all three INT libraries.
    /// </summary>
    [Fact]
    public void ABankALaterNodeSelectsTakesTheFilesLoadedThen()
    {
        Assert.Equal(new[] { "INT_LIB.psx", "WH_LIB.psx" }, Find(Apocalypse, "wh_obj.psx"),
            StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new[] { "INT_LIB.psx", "INT2_LIB.psx", "INT3_LIB.psx" }, Find(Apocalypse, "int_obj.psx"),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     THPS3's two-player boot scripts spool &lt;base&gt;2l ahead of &lt;base&gt;2o; the extracted tree holds both
    ///     under their hash aliases (aaair2o.psx is 98CAEB0D.dat, aaair2l.psx is E4287272.dat), and every textured
    ///     face of the bank finds its image there.
    /// </summary>
    [Fact]
    public void AHashedTwoPlayerBankTakesItsHashedLibrary()
    {
        Assert.Equal("98CAEB0D.dat", PsxHedNameAlias.For("AAAir2o.psx"));
        var level = Open(Thps3Final, "aaair_2.psx");
        Assert.Equal(new[] { "E4287272.dat" }, PsxTriggerTextureLibraries.FindLibraryNames(level, "98CAEB0D.dat"),
            StringComparer.OrdinalIgnoreCase);

        var bank = Open(Thps3Final, "98CAEB0D.dat");
        var bytes = bank.ReadBytes();
        var file = PsxMeshFile.Parse(bytes);
        Assert.NotNull(file);
        var hashes = file.Meshes
            .SelectMany(static mesh => mesh.Faces)
            .Where(static face => face.IsTextured)
            .Select(static face => face.TextureHash)
            .Distinct()
            .ToArray();
        Assert.NotEmpty(hashes);
        var provider = MeshCompanionResolver.BuildPsxTextureProvider(level, "98CAEB0D.dat", bytes);
        Assert.All(hashes, hash => Assert.NotNull(provider(hash)));
    }

    /// <summary>
    ///     A character the level only loads with 0x7E SpoolIn is not a level region, and a
    ///     bank its boot script loads before any library (THPS2 skny_t loads SkNY_O first)
    ///     takes nothing from the trigger: the file-name rule stays in charge.
    /// </summary>
    [Theory]
    [InlineData(SpiderMan, "lizman.psx")]
    [InlineData(Thps2Final, "skny_o.psx")]
    public void RegionsWithoutATriggerLibraryKeepTheFileNameRule(string build, string fileName)
    {
        Assert.Empty(Find(build, fileName));
    }

    private IReadOnlyList<string> Find(string build, string fileName)
    {
        return PsxTriggerTextureLibraries.FindLibraryNames(Open(build, fileName), fileName);
    }

    private FileSystemAssetSource Open(string build, string fileName)
    {
        var found = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(found is null, $"{fileName} from {build} is unavailable.");
        return new FileSystemAssetSource(found!);
    }
}
