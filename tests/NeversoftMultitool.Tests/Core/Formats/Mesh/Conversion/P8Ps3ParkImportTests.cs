// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkImportTests(TestPaths paths)
{
    [CorpusFact]
    public void OriginalParkSuppliesTheSameGeometryAndDiffuseImagesToPreviewAndExport()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)");
        Assert.SkipWhen(P8Ps3ParkSource.FindPrimaryPackage(install) is null, "Project 8 PS3 park package unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(install, token);
        Assert.NotNull(park);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = park.Main,
            FileName = park.Main.EntryName,
            OutputStem = "z_cretepark",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(native.IsP8Ps3Park);
        Assert.True(document.PreserveVertexNormals);
        Assert.Equal(901, native.Scene.Sectors.Sum(static sector => sector.Meshes.Length));
        Assert.Equal(30169, native.Scene.Sectors.SelectMany(s => s.Meshes).Sum(m => m.FaceIndices.Length / 3));
        // The regular geometry writer removes zero-area and near-zero-area source triangles.
        Assert.Equal(30143, document.TriangleCount);
        Assert.True(BlendPackageManifest.FromDocument(document, "park.blend").FrameParkOnOpen);
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out var preview, out var reason, token), reason);
        Assert.Equal(document.TriangleCount, preview.Meshes.Sum(m => m.Primitives.Sum(p => p.Indices.Count / 3)));
        Assert.NotEmpty(preview.Images);
        Assert.Equal(document.Textures.Count, preview.Images.Count);

        var material = document.Meshes.SelectMany(m => m.Primitives).Where(p => p.Indices.Length > 0)
            .Select(p => document.Materials[p.MaterialIndex]).First(m => m.TextureIndex.HasValue);
        material.TextureIndex = null;
        Assert.False(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out _, out _, token));
    }
}
