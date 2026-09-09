using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps4Ps2LevelCompositionTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";
    private const uint SharedTextureChecksum = 0x12345678;

    [Fact]
    public void Writer_AppendsIndependentNamespacesAndTagsOnlySkyPrimitives()
    {
        var sky = Scene(0x20000001);
        var level = Scene(0x20000002);
        var shell = Scene(0x20000003);
        var document = new ModelDocument
        {
            Name = "composed",
            SourceKind = ModelSourceKind.Ps2Geom
        };
        document.Materials.Add(new RenderMaterial { Name = "sky__material" });
        document.Materials.Add(new RenderMaterial { Name = "level__material" });
        document.Materials.Add(new RenderMaterial { Name = "shell__material" });
        var png = CreatePngBytes();

        byte[]? ResolveTexture(uint checksum)
        {
            return checksum == SharedTextureChecksum ? png : null;
        }

        Ps2SceneGeometryWriter.PopulatePs2Geom(
            document,
            sky,
            ResolveTexture,
            null,
            0,
            "sky__",
            new PsxSkyRenderMetadata(LayerIndex: 0),
            "sky__");
        Ps2SceneGeometryWriter.PopulatePs2Geom(
            document,
            level,
            ResolveTexture,
            null,
            1,
            "level__",
            textureNamePrefix: "level__");
        Ps2SceneGeometryWriter.PopulatePs2Geom(
            document,
            shell,
            ResolveTexture,
            null,
            2,
            "shell__",
            textureNamePrefix: "shell__");

        Assert.Equal(6, document.TriangleCount);
        Assert.Equal(3, document.Meshes.Count);
        Assert.StartsWith("sky__", document.Meshes[0].Name, StringComparison.Ordinal);
        Assert.StartsWith("level__", document.Meshes[1].Name, StringComparison.Ordinal);
        Assert.StartsWith("shell__", document.Meshes[2].Name, StringComparison.Ordinal);
        Assert.Equal(0, Assert.Single(document.Meshes[0].Primitives).MaterialIndex);
        Assert.Equal(1, Assert.Single(document.Meshes[1].Primitives).MaterialIndex);
        Assert.Equal(2, Assert.Single(document.Meshes[2].Primitives).MaterialIndex);
        Assert.Single(document.Meshes[0].Primitives[0].NativeMetadata
            .OfType<PsxSkyRenderMetadata>());
        Assert.Empty(document.Meshes[1].Primitives[0].NativeMetadata
            .OfType<PsxSkyRenderMetadata>());
        Assert.Empty(document.Meshes[2].Primitives[0].NativeMetadata
            .OfType<PsxSkyRenderMetadata>());

        Assert.Equal(3, document.Textures.Count);
        Assert.StartsWith("sky__", document.Textures[0].Name, StringComparison.Ordinal);
        Assert.StartsWith("level__", document.Textures[1].Name, StringComparison.Ordinal);
        Assert.StartsWith("shell__", document.Textures[2].Name, StringComparison.Ordinal);
        Assert.Equal(3, document.Materials
            .Select(static material => material.TextureIndex)
            .Distinct()
            .Count());
    }

    [CorpusFact]
    public void Corpus_AllThirteenAuthoredMainsComposeWithExactAggregate()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THPS4 PS2 shipping Levels.qb is not available");
        var skate4Root = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
        var levelsRoot = Path.Combine(skate4Root, "Levels");
        var allScenes = Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var mains = allScenes
            .Where(path => Thps4Ps2LevelManifest.TryResolve(
                path, out _, TestContext.Current.CancellationToken))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(29, allScenes.Length);
        Assert.Equal(13, mains.Length);

        long triangleCount = 0;
        var shellCount = 0;
        var parser = new MeshModelParser();
        foreach (var main in mains)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var document = Parse(parser, main);
            var composition = Assert.Single(
                document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
            Assert.Equal(Path.GetFileName(main), composition.LevelSceneName, true);
            Assert.NotNull(composition.SkySceneName);

            var skyMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                .ToArray();
            var levelMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                .ToArray();
            var shellMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("shell__", StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(skyMeshes);
            Assert.NotEmpty(levelMeshes);
            Assert.Equal(document.Meshes.Count,
                skyMeshes.Length + levelMeshes.Length + shellMeshes.Length);
            Assert.All(skyMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(levelMeshes.Concat(shellMeshes).SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(document.Meshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.InRange(primitive.MaterialIndex, 0, document.Materials.Count - 1));
            Assert.All(document.Materials, static material =>
                Assert.True(material.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || material.Name.StartsWith("level__", StringComparison.Ordinal)
                            || material.Name.StartsWith("shell__", StringComparison.Ordinal)));
            Assert.All(document.Textures, static texture =>
                Assert.True(texture.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || texture.Name.StartsWith("level__", StringComparison.Ordinal)
                            || texture.Name.StartsWith("shell__", StringComparison.Ordinal)));
            AssertLayerOrder(document.Meshes);

            if (composition.OuterShellSceneName == null)
            {
                Assert.Empty(shellMeshes);
            }
            else
            {
                Assert.NotEmpty(shellMeshes);
                shellCount++;
            }

            triangleCount += document.TriangleCount;
        }

        Assert.Equal(2, shellCount);
        Assert.Equal(837_055, triangleCount);
    }

    [CorpusFact]
    public void Corpus_MotoxUsesHofSkyAndExportsComposedGlb()
    {
        var main = FindLevelScene("motox");
        Assert.SkipWhen(main == null, "THPS4 PS2 Motox GEOM is not available");
        var document = Parse(new MeshModelParser(), main);

        var composition = Assert.Single(
            document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
        Assert.Equal("Hof_Sky.geom.ps2", composition.SkySceneName, true);
        Assert.Equal(31_944, document.TriangleCount);
        var (glb, triangles) = ModelExportService.BuildGlbBytes(document);
        Assert.NotNull(glb);
        Assert.Equal(document.TriangleCount, triangles);
        Assert.True(glb.Length > 1_000_000);
    }

    [CorpusFact]
    public void Corpus_MalformedAuthoredSkyFailsOpenToUnmodifiedStandaloneMain()
    {
        var manifest = FindShippingManifest();
        var sourceMain = FindLevelScene("motox");
        Assert.SkipWhen(manifest == null || sourceMain == null,
            "THPS4 PS2 manifest and Motox GEOM are not available");

        using var temp = new TempDirectory();
        var skate4 = Path.Combine(temp.Path, "SKATE4");
        var copiedManifest = Path.Combine(skate4, "Scripts", "Levels.qb");
        var copiedMain = Path.Combine(skate4, "Levels", "motox", "motox.geom.ps2");
        var malformedSky = Path.Combine(
            skate4, "Levels", "Hof_Sky", "Hof_Sky.geom.ps2");
        CopyFile(manifest, copiedManifest);
        CopyFile(sourceMain, copiedMain);
        Directory.CreateDirectory(Path.GetDirectoryName(malformedSky)!);
        File.WriteAllBytes(malformedSky, [0x0B, 0x00, 0x00, 0x00]);

        Assert.True(Thps4Ps2LevelManifest.TryResolve(
            copiedMain, out _, TestContext.Current.CancellationToken));
        var document = Parse(new MeshModelParser(), copiedMain);

        Assert.Equal(31_802, document.TriangleCount);
        Assert.NotEmpty(document.Meshes);
        Assert.DoesNotContain(document.Meshes,
            static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal)
                           || mesh.Name.StartsWith("level__", StringComparison.Ordinal)
                           || mesh.Name.StartsWith("shell__", StringComparison.Ordinal));
        Assert.Empty(document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
    }

    [CorpusFact]
    public void Corpus_MissingAuthoredSkyFailsOpenToUnmodifiedStandaloneMain()
    {
        var manifest = FindShippingManifest();
        var sourceMain = FindLevelScene("motox");
        Assert.SkipWhen(manifest == null || sourceMain == null,
            "THPS4 PS2 manifest and Motox GEOM are not available");

        using var temp = new TempDirectory();
        var skate4 = Path.Combine(temp.Path, "SKATE4");
        var copiedManifest = Path.Combine(skate4, "Scripts", "Levels.qb");
        var copiedMain = Path.Combine(skate4, "Levels", "motox", "motox.geom.ps2");
        CopyFile(manifest, copiedManifest);
        CopyFile(sourceMain, copiedMain);

        Assert.False(Thps4Ps2LevelManifest.TryResolve(
            copiedMain, out _, TestContext.Current.CancellationToken));
        var document = Parse(new MeshModelParser(), copiedMain);

        Assert.Equal(31_802, document.TriangleCount);
        Assert.NotEmpty(document.Meshes);
        Assert.DoesNotContain(document.Meshes,
            static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal)
                           || mesh.Name.StartsWith("level__", StringComparison.Ordinal)
                           || mesh.Name.StartsWith("shell__", StringComparison.Ordinal));
        Assert.Empty(document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
    }

    [CorpusFact]
    public void Corpus_UnreferencedResidueMatchesTheContextFreeStandaloneIrExactly()
    {
        var residue = FindLevelScene("can_sky");
        Assert.SkipWhen(residue == null, "THPS4 PS2 Can_Sky residue GEOM is not available");
        Assert.False(Thps4Ps2LevelManifest.TryResolve(
            residue, out _, TestContext.Current.CancellationToken));

        using var temp = new TempDirectory();
        var copiedResidue = Path.Combine(temp.Path, "standalone", "can_sky.geom.ps2");
        CopyFile(residue, copiedResidue);
        var parser = new MeshModelParser();
        var buildDocument = Parse(parser, residue);
        var contextFreeDocument = Parse(parser, copiedResidue);

        Assert.Equal(buildDocument.TriangleCount, contextFreeDocument.TriangleCount);
        Assert.Equal(buildDocument.Materials.Select(static material => material.Name),
            contextFreeDocument.Materials.Select(static material => material.Name));
        Assert.Equal(buildDocument.Meshes.Select(static mesh => mesh.Name),
            contextFreeDocument.Meshes.Select(static mesh => mesh.Name));
        Assert.Empty(buildDocument.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());
        Assert.Empty(contextFreeDocument.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>());

        var (buildGlb, buildTriangles) = ModelExportService.BuildGlbBytes(buildDocument);
        var (contextFreeGlb, contextFreeTriangles) =
            ModelExportService.BuildGlbBytes(contextFreeDocument);
        Assert.NotNull(buildGlb);
        Assert.NotNull(contextFreeGlb);
        Assert.Equal(buildTriangles, contextFreeTriangles);
        Assert.Equal(buildGlb, contextFreeGlb);
    }

    private static ModelDocument Parse(MeshModelParser parser, string path)
    {
        var source = new FileSystemAssetSource(path);
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(path)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static void AssertLayerOrder(IReadOnlyList<ModelMesh> meshes)
    {
        var phase = 0;
        foreach (var mesh in meshes)
        {
            if (mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            {
                Assert.Equal(0, phase);
            }
            else if (mesh.Name.StartsWith("level__", StringComparison.Ordinal))
            {
                Assert.InRange(phase, 0, 1);
                phase = 1;
            }
            else
            {
                Assert.StartsWith("shell__", mesh.Name, StringComparison.Ordinal);
                phase = 2;
            }
        }
    }

    private string? FindShippingManifest()
    {
        var candidates = paths.FindSampleFiles(Build, "Levels.qb")
            .Where(path => path.Replace('\\', '/').EndsWith(
                "/SKATE4/Scripts/Levels.qb", StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private string? FindLevelScene(string stem)
    {
        var candidates = paths.FindSampleFiles(Build, stem + SceneSuffix)
            .Where(path => path.Replace('\\', '/').EndsWith(
                $"/SKATE4/Levels/{stem}/{stem}{SceneSuffix}",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static Ps2GeomScene Scene(uint leafChecksum)
    {
        return new Ps2GeomScene
        {
            Leaves =
            [
                new Ps2GeomLeaf
                {
                    Checksum = leafChecksum,
                    TextureChecksum = SharedTextureChecksum,
                    Vertices = TriangleStrip()
                }
            ]
        };
    }

    private static Ps2Vertex[] TriangleStrip()
    {
        return
        [
            Vertex(0f, 0f),
            Vertex(1f, 0f),
            Vertex(0f, 1f),
            Vertex(1f, 1f)
        ];
    }

    private static Ps2Vertex Vertex(float x, float y)
    {
        return new Ps2Vertex(
            new Vector3(x, y, 0f),
            Vector3.UnitZ,
            128,
            128,
            128,
            128,
            x,
            y,
            true,
            true,
            true,
            false);
    }

    private static byte[] CreatePngBytes()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(32, 64, 96, 255));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = Directory.CreateTempSubdirectory("nmt-thps4-ps2-").FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}