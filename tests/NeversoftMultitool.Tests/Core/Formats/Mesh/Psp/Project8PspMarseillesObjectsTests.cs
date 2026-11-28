using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class Project8PspMarseillesObjectsTests(TestPaths paths)
{
    private const string Final = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const string Revision = "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";
    private const uint ObjectId = 0xF1898436;

    [CorpusTheory]
    [InlineData(Final, false)]
    [InlineData(Revision, true)]
    public void OrdinaryParkTogglePlacesTheRetailGeometryFromItsOwnVariant(string build, bool network)
    {
        var scene = network ? "z_ms_net" : "z_ms";
        var path = ZonePath(build, scene + ".psp_level");
        var source = new FileSystemAssetSource(path);
        Assert.True(PspRemixLevelObjectsSource.IsCandidate(source));
        var package = PspProject8LevelObjectsSource.Locate(source)?.ZonePackage;
        Assert.Equal(Path.ChangeExtension(path, "pak.psp"), package?.FileSystemPath);

        var withObjects = Parse(source, true);
        var terrainOnly = Parse(source, false);
        var composition = Assert.Single(withObjects.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Equal("project_8", composition.Game);
        Assert.Equal(network, composition.IsNetworkVariant);
        Assert.Equal(source.EntryName, composition.LevelSceneName);
        Assert.Equal(composition, Assert.Single(terrainOnly.NativeMetadata.OfType<PspLevelCompositionMetadata>()));
        Assert.Equal(106, withObjects.TriangleCount - terrainOnly.TriangleCount);

        var sector = Assert.Single(Assert.IsType<XbxSceneNativeSource>(withObjects.NativeSource).Scene.Sectors,
            item => item.Checksum == ObjectId);
        Assert.DoesNotContain(Assert.IsType<XbxSceneNativeSource>(terrainOnly.NativeSource).Scene.Sectors,
            item => item.Checksum == ObjectId);
        var expectedNode = "level__" + sector.Name;
        var node = Assert.Single(withObjects.Nodes, item => item.Name == expectedNode);
        Assert.DoesNotContain(terrainOnly.Nodes, item => item.Name == expectedNode);

        // The node QB stores zero rotation. Its position is applied once to the local GE vertex pool.
        var position = new Vector3(-2237.9272f, 52.880432f, -7642.567f);
        Assert.InRange(Vector3.Distance(node.Transform.Translation, position), 0f, .001f);
        var orientation = node.Transform;
        orientation.Translation = Vector3.Zero;
        Assert.Equal(Matrix4x4.Identity, orientation);
        var mesh = withObjects.Meshes[node.MeshIndex!.Value];
        var vertices = mesh.Primitives.SelectMany(primitive => primitive.Vertices).Select(v => v.Position).ToArray();
        Assert.Equal(new Vector3(-130.5f, -6, -135.25f), vertices.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(154.75f, 398.5f, 134.25f), vertices.Aggregate(Vector3.Max));

        // Independent counts from the original two GE material sublists (29, 37), before world placement.
        var triangleCounts = new Dictionary<uint, int>();
        foreach (var primitive in mesh.Primitives)
        {
            var material = withObjects.Materials[primitive.MaterialIndex];
            Assert.True(material.TextureIndex.HasValue);
            var texture = withObjects.Textures[material.TextureIndex.Value];
            Assert.StartsWith("level__", texture.Name, StringComparison.Ordinal);
            Assert.NotEmpty(texture.PngBytes!);
            Assert.True(texture.NativeChecksum.HasValue);
            var id = texture.NativeChecksum.Value;
            triangleCounts[id] = triangleCounts.GetValueOrDefault(id) + primitive.TriangleCount;
        }
        Assert.Equal(2, triangleCounts.Count);
        Assert.Equal(52, triangleCounts[0xF600001E]);
        Assert.Equal(54, triangleCounts[0xF6000026]);
    }

    [CorpusFact]
    public void OriginalWadKeepsEachSceneWithItsOwnZonePackage()
    {
        var scene = ZonePath(Final, "z_ms.psp_level");
        var usrdir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scene)!, "..", "..", "..", ".."));
        var wad = Path.Combine(usrdir, "datap.wad");
        Assert.SkipWhen(!File.Exists(wad), "Project 8 PSP DATAP.WAD unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        foreach (var stem in new[] { "z_ms", "z_ms_net" })
        {
            var memberPath = "worlds/worldzones/z_ms/" + stem;
            var entry = Assert.Single(backend.Entries, e => string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'),
                memberPath + ".psp_level", StringComparison.OrdinalIgnoreCase));
            var source = new ArchiveAssetSource(backend, entry);
            Assert.True(PspRemixLevelObjectsSource.IsCandidate(source));
            var package = Assert.IsType<ArchiveAssetSource>(PspProject8LevelObjectsSource.Locate(source)?.ZonePackage);
            Assert.Same(backend, package.Backend);
            if (stem == "z_ms")
            {
                var token = TestContext.Current.CancellationToken;
                var composition = PspRemixParkCatalog.TryResolveScene(source, token);
                Assert.NotNull(composition);
                var placements = PspProject8LevelObjectsSource.ReadPlacements(composition, token);
                Assert.NotNull(placements);
                Assert.True(placements.TryGetValue(ObjectId, out var placement));
                Assert.NotNull(placement);
                Assert.InRange(Vector3.Distance(placement.LocalToWorld.Translation,
                    new Vector3(-2237.9272f, 52.880432f, -7642.567f)), 0f, .001f);
            }
            Assert.Equal(memberPath + ".pak.psp", package.Entry.FullName.Replace('\\', '/').TrimStart('/'), true);
        }
    }

    [CorpusTheory]
    [InlineData(Final, false)]
    [InlineData(Revision, true)]
    public void OriginalWadAndLooseParkKeepTheSameTexturedSkyWithStartupObjectsOff(string build, bool network)
    {
        var mainName = network ? "z_ms_net.psp_level" : "z_ms.psp_level";
        const string skyName = "testlevel_sky.psp_level";
        var mainPath = ZonePath(build, mainName);
        var datap = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mainPath)!, "..", "..", ".."));
        var skyPath = Path.Combine(datap, "skies", "testlevel_sky", skyName);
        var wad = Path.Combine(Path.GetDirectoryName(datap)!, "datap.wad");
        Assert.SkipWhen(!File.Exists(wad), "Original Project 8 PSP DATAP.WAD unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var main = Member("worlds/worldzones/z_ms/" + mainName);
        var sky = Member("skies/testlevel_sky/" + skyName);
        Assert.True(File.ReadAllBytes(mainPath).AsSpan().SequenceEqual(main.ReadBytes()), mainName);
        var skyBytes = sky.ReadBytes();
        Assert.True(File.ReadAllBytes(skyPath).AsSpan().SequenceEqual(skyBytes), skyName);

        var loose = Parse(new FileSystemAssetSource(mainPath), false);
        var archived = Parse(main, false);
        var metadata = Assert.Single(archived.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Equal(Assert.Single(loose.NativeMetadata.OfType<PspLevelCompositionMetadata>()), metadata);
        Assert.Equal(mainName, metadata.LevelSceneName, true);
        Assert.Equal(skyName, metadata.SkySceneName, true);
        Assert.Equal(network, metadata.IsNetworkVariant);
        Assert.DoesNotContain(Assert.IsType<XbxSceneNativeSource>(archived.NativeSource).Scene.Sectors,
            item => item.Checksum == ObjectId);

        Assert.Contains(archived.Meshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Contains(archived.Meshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
        Assert.Equal(loose.Meshes.Select(mesh => mesh.Name), archived.Meshes.Select(mesh => mesh.Name));
        foreach (var (expectedMesh, mesh) in loose.Meshes.Zip(archived.Meshes))
        {
            var isSky = mesh.Name.StartsWith("sky__", StringComparison.Ordinal);
            Assert.Equal(expectedMesh.Primitives.Count, mesh.Primitives.Count);
            foreach (var (expected, actual) in expectedMesh.Primitives.Zip(mesh.Primitives))
            {
                Assert.True(expected.Vertices.AsSpan().SequenceEqual(actual.Vertices), mesh.Name);
                Assert.True(expected.Indices.AsSpan().SequenceEqual(actual.Indices), mesh.Name);
                Assert.Equal(isSky, actual.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());
                var material = archived.Materials[actual.MaterialIndex];
                var expectedMaterial = loose.Materials[expected.MaterialIndex];
                Assert.Equal(expectedMaterial.Name, material.Name);
                Assert.Equal(expectedMaterial.TextureIndex, material.TextureIndex);
                var layer = isSky ? "sky__" : "level__";
                Assert.StartsWith(layer, material.Name, StringComparison.Ordinal);
                if (material.TextureIndex is { } index)
                {
                    Assert.Equal(loose.Textures[index].Name, archived.Textures[index].Name);
                    Assert.StartsWith(layer, archived.Textures[index].Name, StringComparison.Ordinal);
                }
            }
        }

        // Both texture tables start at the same local ID. The first sky image is a single 64x64 level;
        // the first main image is 8x4 with two authored lower levels. Crossing owners corrupts that join.
        var authoredSky = PspLevelFile.Parse(skyBytes);
        Assert.Equal(4, authoredSky.Textures.Count);
        foreach (var image in authoredSky.Textures)
        {
            Assert.All(Textures(archived, "sky__", image.Checksum), retained => AssertMips(image.MipLevels, retained));
        }
        const uint first = 0xF6000001;
        var skyBase = Assert.Single(Textures(archived, "sky__", first)[0].NativePspMipLevels!);
        Assert.Equal((64, 64), (skyBase.Width, skyBase.Height));
        var mainMips = Textures(loose, "level__", first)[0].NativePspMipLevels!;
        Assert.Equal(3, mainMips.Count);
        Assert.Equal((8, 4), (mainMips[0].Width, mainMips[0].Height));
        Assert.All(Textures(archived, "level__", first), retained => AssertMips(mainMips, retained));

        ArchiveAssetSource Member(string memberPath)
        {
            var entry = Assert.Single(backend.Entries, e => string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'),
                memberPath, StringComparison.OrdinalIgnoreCase));
            return new ArchiveAssetSource(backend, entry);
        }
    }

    private static ModelTexture[] Textures(ModelDocument document, string layer, uint checksum)
    {
        var variants = document.Textures.Where(texture => texture.NativeChecksum == checksum &&
            texture.Name.StartsWith(layer, StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(variants);
        return variants;
    }

    private static void AssertMips(IReadOnlyList<PspGeMeshTextureMip> expected, ModelTexture actual)
    {
        Assert.NotNull(actual.NativePspMipLevels);
        Assert.Equal(expected.Count, actual.NativePspMipLevels.Count);
        foreach (var (source, retained) in expected.Zip(actual.NativePspMipLevels))
        {
            Assert.Equal((source.Width, source.Height), (retained.Width, retained.Height));
            Assert.NotNull(source.Rgba);
            Assert.NotNull(retained.Rgba);
            Assert.True(source.Rgba.AsSpan().SequenceEqual(retained.Rgba), actual.Name);
        }
    }

    private string ZonePath(string build, string name)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Project 8 PSP sample directory unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(build),
            "PSP_GAME", "USRDIR", "datap", "worlds", "worldzones", "z_ms", name);
        Assert.SkipWhen(!File.Exists(path), "Project 8 PSP Marseilles scene unavailable.");
        return path;
    }

    private static ModelDocument Parse(AssetSource source, bool includeObjects) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(source.EntryName),
            SourceKind = ModelSourceKind.XbxScene,
            IncludeLevelObjects = includeObjects,
            CancellationToken = TestContext.Current.CancellationToken
        });
}
