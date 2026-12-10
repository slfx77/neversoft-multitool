// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Figures whose texture table names a record by checksum 0, which the December 9, 2026 census refused as an
///     unresolved character texture. The engine bakes a figure's faces against its texture table as it does a level's,
///     so a face naming checksum 0 draws that record; the figure writer now binds it as the level writer does.
/// </summary>
public sealed class PsxCharacterChecksumZeroTileTests(TestPaths paths)
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string SpiderMan2 = "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>
    ///     The tile (observed source, still pose) and the view both draw the figure at rest, record 0 bound.
    /// </summary>
    /// <param name="build">The PS1 final.</param>
    /// <param name="fileName">The figure's file.</param>
    /// <param name="tile">Whether the file is taken as its tile takes it rather than as the viewer does.</param>
    [CorpusTheory]
    [InlineData(Apocalypse, "tank.psx", true)]
    [InlineData(Apocalypse, "tank.psx", false)]
    [InlineData(SpiderMan2, "xavier.psx", true)]
    [InlineData(SpiderMan2, "xavier.psx", false)]
    [InlineData(Thps2, "c_bus.psx", true)]
    [InlineData(Thps2, "c_bus.psx", false)]
    public void AFigureFaceNamingChecksumZeroDrawsThatRecord(string build, string fileName, bool tile)
    {
        var found = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(found is null, $"{fileName} from {build} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var fileSource = new FileSystemAssetSource(found!);
        using var observed = tile ? new MeshThumbnailIdentitySource(fileSource, token) : null;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = (AssetSource?)observed ?? fileSource,
            FileName = fileName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            PsxEngineProfile = PsxEngineProfileResolver.Resolve(fileSource, token),
            PsxStillPose = tile,
            IncludeLevelObjects = true,
            CancellationToken = token
        });
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.True(PsxMeshSemantics.DrawsAsSuper(native.File));
        Assert.Null(PsxSkaterSelectPose.GetBankFileName(fileName));
        Assert.Contains(native.File.Meshes.SelectMany(mesh => mesh.Faces),
            face => face.IsTextured && face.TextureId == 0);
        Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0);

        var admitted = PsxCharacterSceneAdapter.TryAdaptRest(document, "tile", fileName, out _, out var reason, token);

        Assert.True(admitted, reason);
    }
}
