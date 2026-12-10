// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The PS1 tiles the December 9, 2026 census refused for a packet corner, taken as the census takes them (the
///     tile's observed source, a still frame, a level through its native subset). Each refused corner was a textured
///     face whose image no file the resolver read held. A bank a later trigger node selects, and a two-player bank an
///     extracted tree names by its hash, now find the libraries the game loads. A file no game script loads, whose
///     images are on no library its level loads, keeps a refusal that says so.
/// </summary>
public sealed class PsxPacketCornerTileTests(TestPaths paths)
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string SpiderMan2 = "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
    private const string Thps4 = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";

    private const string MissingImage =
        "A textured PS1 face's image is in neither its file nor a texture library its level loads.";

    /// <summary>The banks, and the levels whose tile places them, that now draw natively.</summary>
    /// <param name="build">The PS1 final.</param>
    /// <param name="fileName">The tile's file.</param>
    /// <param name="levelObjects">Whether the tile is the level tile, with its placed objects.</param>
    [CorpusTheory]
    [InlineData(Apocalypse, "int_obj.psx", false)]
    [InlineData(Apocalypse, "wh_obj.psx", false)]
    [InlineData(Apocalypse, "wh_1.psx", true)]
    [InlineData(Thps3, "aaair_2.psx", true)]
    [InlineData(Thps3, "aafoun_2.psx", true)]
    [InlineData(Thps3, "aala_2.psx", true)]
    [InlineData(Thps3, "aaskil_2.psx", true)]
    public void TheTileFindsTheLibrariesTheGameLoads(string build, string fileName, bool levelObjects)
    {
        var (admitted, reason) = Take(build, fileName, levelObjects);
        Assert.True(admitted, reason);
    }

    /// <summary>
    ///     Files no game script loads: Apocalypse roof_8 (roof_t spools roof_1 to roof_7; eight of its 42 checksums are
    ///     on no file of the disc), Spider-Man 2's copy of Spider-Man's dem4_g (its trigger loads L5A5_L, which this
    ///     disc does not ship), THPS2 skven_o2 (skven_t's two-player boot script sets no bank; three of its checksums
    ///     are only in skmar_l), and THPS2 skhan as shipped again on THPS3 and THPS4 (no skhan_l on those discs).
    /// </summary>
    /// <param name="build">The PS1 final.</param>
    /// <param name="fileName">The tile's file.</param>
    [CorpusTheory]
    [InlineData(Apocalypse, "roof_8.psx")]
    [InlineData(SpiderMan2, "dem4_g.psx")]
    [InlineData(Thps2, "skven_o2.psx")]
    [InlineData(Thps3, "skhan.psx")]
    [InlineData(Thps4, "skhan.psx")]
    public void AFileNoScriptLoadsSaysItsImagesAreMissing(string build, string fileName)
    {
        var (admitted, reason) = Take(build, fileName, false);
        Assert.False(admitted);
        Assert.Equal(MissingImage, reason);
    }

    /// <summary>Parses the file as its tile does and adapts it as MeshNativePreviewPreparation does.</summary>
    private (bool Admitted, string? Reason) Take(string build, string fileName, bool levelObjects)
    {
        var found = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(found is null, $"{fileName} from {build} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var fileSource = new FileSystemAssetSource(found!);
        using var observed = new MeshThumbnailIdentitySource(fileSource, token);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = observed,
            FileName = fileName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            PsxEngineProfile = PsxEngineProfileResolver.Resolve(fileSource, token),
            IncludeLevelObjects = levelObjects,
            CancellationToken = token
        });
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        var level = MeshCompanionResolver.TryResolvePsxLevelCompanions(fileSource, fileName, out _);
        var drawn = level ? PsxNativeSceneSubset.Create(document, token).Document : document;
        string? reason;
        var admitted = native.File.Version == 4
            ? PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(drawn, "tile", out _, out reason, token, true)
            : PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(drawn, "tile", out _, out reason, token, true);
        return (admitted, reason);
    }
}
