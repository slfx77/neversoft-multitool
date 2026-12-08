// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Spider-Man final's effect files, whose regions SLUS_008.75 names in its code or never passes, are admitted for an
///     interactive native view, each carrying the streams of the effects the game runs on it: ring and expgrnd their
///     wibbles, firering and firedome both, items its pulses, and expscorp nothing, so that it is drawn still.
/// </summary>
public sealed class PsxSpiderManEffectFileAdmissionTests(TestPaths paths)
{
    private const string SpiderManFinal = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>
    ///     The file parses with SLUS_008.75's facts and is admitted as a packet scene of its revision for an
    ///     interactive view; some corner carries a pulse channel exactly when the game pulses the file, some corner a
    ///     wibble record exactly when the game wibbles it, and the scene carries a surface table exactly when either
    ///     does.
    /// </summary>
    /// <param name="file">The file in the build's CD folder.</param>
    /// <param name="pulses">Whether the game runs the file's pulses.</param>
    /// <param name="wibbles">Whether the game runs the file's wibbles.</param>
    [CorpusTheory]
    [InlineData("ring.psx", false, true)]
    [InlineData("firering.psx", true, true)]
    [InlineData("firedome.psx", true, true)]
    [InlineData("expgrnd.psx", false, true)]
    [InlineData("items.psx", true, false)]
    [InlineData("expscorp.psx", false, false)]
    public void EachEffectFileCarriesTheEffectsTheGameRuns(string file, bool pulses, bool wibbles)
    {
        var path = paths.SampleBuildsDir is null ? null : Path.Combine(paths.SampleBuildsDir, SpiderManFinal, "CD", file);
        Assert.SkipWhen(path is null || !File.Exists(path), $"{SpiderManFinal} CD/{file} is not available.");
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path!),
            FileName = file,
            OutputStem = Path.GetFileNameWithoutExtension(file),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = false,
            CancellationToken = token
        });

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.Equal(PsxSurfaceEffectVariant.GateSix, native.EngineProfile.SurfaceEffectVariant);
        SharedModelDocument? scene;
        string? reason;
        var admitted = native.File.Version == 3
            ? PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out scene, out reason, token)
            : PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out scene, out reason, token);

        Assert.True(admitted, reason);
        var corners = scene!.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(static primitive => PsxPacketSurfaceEffects.IsDeclared(primitive))
            .SelectMany(static primitive => Enumerable.Range(0, primitive.Attributes[^1].Count)
                .Select(index => PsxPacketSurfaceCorner.Read(primitive.Attributes[^1].GetTupleBytes(index))))
            .ToArray();
        Assert.Equal(pulses, corners.Any(static corner => corner.Channel != 0));
        Assert.Equal(wibbles, corners.Any(static corner => corner.Wibble is not null));
        Assert.Equal(pulses || wibbles, PsxPacketSurfaceEffects.ReadScene(scene, token) is not null);
    }
}
