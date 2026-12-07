// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>Texture libraries come from the level's trigger script, in the order it loads them.</summary>
public sealed class PsxTriggerTextureLibrariesTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps1Final = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2Final = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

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
