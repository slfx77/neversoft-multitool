// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Shipped level files whose sprite meshes the native packet route draws once their builds' constants are read:
///     Apocalypse grav_1.psx, a v3 file, with (10485, 8, 5) from SLUS_003.73, which has no SetResolution, and THPS1
///     final skdown.psx, a v4 file, with (10485, 6553, 4096) from SLUS_008.60, whose front-end caller of
///     SetResolution loads its width nine words before the jal and passes 640x480.
/// </summary>
public sealed class PsxSpriteCornerCorpusAdmissionTests(TestPaths paths)
{
    /// <summary>
    ///     The file parses with the build's constants, holds sprite meshes, and is admitted as a packet scene of its
    ///     revision for one picture, with the constants in the scene and at least one primitive carrying the anchor
    ///     and mate streams.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="file">The level file in the build's CD folder.</param>
    /// <param name="revision">The file's revision.</param>
    /// <param name="numerator">The expected row-0 stretch numerator.</param>
    /// <param name="denominator">The expected row-0 stretch denominator.</param>
    [CorpusTheory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "grav_1.psx", 3, 8, 5)]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "skdown.psx", 4, 6553, 4096)]
    public void ALevelsSpriteMeshesAreAdmittedNatively(string build, string file, int revision, int numerator,
        int denominator)
    {
        var path = paths.SampleBuildsDir is null ? null : Path.Combine(paths.SampleBuildsDir, build, "CD", file);
        Assert.SkipWhen(path is null || !File.Exists(path), $"{build} CD/{file} is not available.");
        var token = TestContext.Current.CancellationToken;
        var expected = new PsxSpriteExpansion(10485, numerator, denominator);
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
        Assert.Equal(revision, (int)native.File.Version);
        Assert.Equal(expected, native.EngineProfile.SpriteExpansion);
        Assert.Contains(native.File.Meshes, static mesh => mesh.HasSpriteVertices);

        SharedModelDocument? scene;
        string? reason;
        var admitted = revision == 3
            ? PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out scene, out reason, token,
                stillFrame: true)
            : PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out scene, out reason, token,
                stillFrame: true);

        Assert.True(admitted, reason);
        Assert.Equal(expected, PsxSpriteCornerScene.ReadScene(scene!));
        Assert.Contains(scene!.Meshes,
            static mesh => mesh.Primitives.Any(static primitive => PsxSpriteCornerStreams.IsDeclared(primitive)));
    }
}
