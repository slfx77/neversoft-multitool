// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3PropTests(TestPaths paths)
{
    [CorpusFact]
    public void PbNatasUsesItsOriginalGeometryAndBothBoundTextures()
    {
        const uint modelKey = 0xF30E2F0Fu;
        var pak = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "PAK", "CRIB_OBJECTS.PAK.PS3");
        Assert.SkipWhen(!File.Exists(pak), "Retail Proving Ground PS3 prop archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        var backend = ArchiveAssetBackend.TryOpen(pak);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, member => member.PakFullNameChecksum == modelKey);
        var source = Assert.Single(ProvingGroundPs3PropSource.FindModels(backend, token));
        Assert.Same(entry, source.Entry);

        var route = NextGenSceneAssetRouter.TryParse(source.EntryName, source.ReadBytes(), source, cancellationToken: token);
        Assert.NotNull(route);
        Assert.Equal("PB Natas", route.ProvingGroundPs3PropName);
        Assert.False(route.IsProvingGroundPs3Park);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "PB Natas",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var nativeSource = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(nativeSource.IsProvingGroundPs3Prop);
        var layered = Assert.Single(nativeSource.Scene.Materials, material => material.Checksum == 0xA4D25AF3);
        Assert.Equal(0, layered.ProvingGroundDiffuseUv);
        Assert.Equal(1f, layered.ProvingGroundDiffuseTiling);
        Assert.Equal(0x9B78A861u, Assert.Single(layered.Passes).TextureChecksum);
        Assert.True(document.PreserveVertexNormals);
        Assert.Equal(92, document.TriangleCount);
        Assert.False(BlendPackageManifest.FromDocument(document, "prop.blend").FrameParkOnOpen);
        Assert.Contains(document.Textures, image => image.NativeChecksum == 0x9B78A861u && image.PngBytes is { Length: > 0 });
        Assert.Contains(document.Textures, image => image.NativeChecksum == 0xD83A846Cu && image.PngBytes is { Length: > 0 });
        Assert.True(ProvingGroundPs3ParkSceneAdapter.TryAdaptProp(document, source.DisplayName, out var native,
            out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(ProvingGroundPs3ParkSceneAdapter.PropSourceFormat, native.SourceFormat);
        var draws = native.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(2, draws.Length);
        Assert.Equal(92, draws.Sum(draw => draw.Indices.Count / 3));
        Assert.All(draws, draw => Assert.NotNull(native.Materials[draw.MaterialIndex!.Value].Texture));
    }
}
