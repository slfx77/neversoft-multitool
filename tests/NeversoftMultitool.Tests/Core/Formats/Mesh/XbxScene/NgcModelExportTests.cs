using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcModelExportTests(TestPaths paths)
{
    private const string DownhillJamWii = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
    private const string AmericanWastelandGameCube = "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";
    private const string Pigeon = "models/Animals/Anl_Pigeon/anl_pigeon.skin.ngc";
    private const string WiiLayout = "Wii Scene (GX layout)";
    private const string GameCubeLayout = "GameCube Scene (THAW layout)";

    [Theory]
    [InlineData(DownhillJamWii, "models/Skater_Pro/pro_wild_body.skin.ngc", WiiLayout, 3318, 11)]
    [InlineData(DownhillJamWii, "models/skateboards_MDL/default_hirez.mdl.ngc", WiiLayout, 1464, 5)]
    [InlineData(DownhillJamWii, Pigeon, WiiLayout, 45, null)]
    [InlineData(AmericanWastelandGameCube, Pigeon, GameCubeLayout, 45, null)]
    public void RetailModel_ExportsGxGeometryAndBoundTextures(
        string build,
        string relativePath,
        string expectedFormat,
        int expectedTriangles,
        int? expectedTextures)
    {
        var sampleDirectory = paths.SampleBuildsDir;
        Assert.SkipWhen(sampleDirectory is null, "Sample builds not available");
        var path = Path.Combine(sampleDirectory, paths.ResolveBuildName(build), relativePath);
        Assert.SkipWhen(!File.Exists(path), $"{build}/{relativePath} not present");

        var route = MeshTypeDetector.Detect(path);
        Assert.True(route.IsSupported, route.UnsupportedReason);
        Assert.Equal(MeshFileKind.XbxScene, route.Kind);
        Assert.Equal(expectedFormat, route.DisplayFormat);

        var filename = Path.GetFileName(path);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = filename,
            OutputStem = MeshTypeDetector.GetStem(filename),
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.Equal(expectedTriangles, document.TriangleCount);
        if (expectedFormat == WiiLayout)
        {
            Assert.True(document.PreserveVertexNormals);
        }

        var (glb, triangleCount) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        Assert.Equal(expectedTriangles, triangleCount);
        using var stream = new MemoryStream(glb, false);
        var model = ModelRoot.ReadGLB(stream);
        var draws = model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        Assert.Equal(expectedTriangles, draws.Sum(static draw => draw.GetTriangleIndices().Count()));

        if (expectedTextures is { } textureCount)
        {
            Assert.Equal(textureCount, document.Textures.Count);
            Assert.All(draws, static draw =>
                Assert.NotNull(draw.Material?.FindChannel("BaseColor")?.Texture?.PrimaryImage));
        }
    }

    [CorpusTheory]
    [InlineData("Z_HK/z_hk.pak.ngc", 0x253D63E2u, 0x82FC67B0u, 968)]
    [InlineData("z_hk01/z_hk01.pak.ngc", 0x72CDF7DDu, 0xD50CF38Fu, 20600)]
    [InlineData("z_hk02/z_hk02.pak.ngc", 0x42F35FFDu, 0xE5325BAFu, 17195)]
    public void PackedWiiCourseGeometryUsesItsAuthoredTextureParent(
        string package, uint sceneKey, uint textureKey, int triangleCount)
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(DownhillJamWii),
            "worlds", "worldZones", package);
        Assert.SkipUnless(File.Exists(path), "The original Wii course PAK is unavailable.");
        using var original = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(original);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(original);
        Assert.NotNull(backend);
        var geometry = Assert.Single(backend.Entries, entry => entry.PakAssetChecksum == sceneKey);
        var source = new ArchiveAssetSource(backend, geometry);
        Assert.True(NintendoGeometryTextureParent.TrySelect(source, out var texture));
        Assert.NotNull(texture);
        Assert.Equal(textureKey, texture.PakAssetChecksum);
        Assert.NotEqual(MeshTypeDetector.GetStem(geometry.Name), MeshTypeDetector.GetStem(texture.Name));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "course",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.True(document.PreserveVertexNormals);
        Assert.Equal(triangleCount, document.TriangleCount);
        Assert.NotEmpty(document.Textures);
        Assert.Contains(document.Materials, static material => material.TextureIndex.HasValue);
    }
}
