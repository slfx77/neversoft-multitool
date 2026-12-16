using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2Ps2LevelCompositionTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";
    private const string TextureSuffix = ".tex.ps2";

    [CorpusFact]
    public void Corpus_AllThirtyShippingVariantsComposeInAuthoredOrder()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG2 PS2 shipping levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest);
        var allScenes = FindScenes(levelsRoot);
        var mains = allScenes
            .Select(path => (
                Path: path,
                Success: Thug2Ps2LevelManifest.TryResolve(
                    path,
                    out var composition,
                    TestContext.Current.CancellationToken),
                Composition: composition))
            .Where(static candidate => candidate.Success)
            .OrderBy(static candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(90, allScenes.Length);
        Assert.Equal(30, mains.Length);

        var parser = new MeshModelParser();
        long triangleCount = 0;
        long emittedTextureCount = 0;
        long paintedCount = 0;
        long boundMaterialCount = 0;
        long skyBoundMaterialCount = 0;
        long levelBoundMaterialCount = 0;
        var networkCount = 0;
        foreach (var main in mains)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var document = Parse(parser, main.Path);
            var ownership = Assert.Single(
                document.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
            Assert.Equal(main.Composition!.ManifestEntry.StructureName, ownership.StructureName);
            Assert.Equal(Path.GetFileName(main.Path), ownership.LevelSceneName, true);
            Assert.Equal(main.Composition.IsNetworkVariant, ownership.IsNetworkVariant);
            Assert.Equal(
                Path.GetFileName(main.Composition.SkyScenePath),
                ownership.SkySceneName,
                true);
            Assert.DoesNotContain("_net.geom.ps2", ownership.SkySceneName,
                StringComparison.OrdinalIgnoreCase);

            var skyMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                .ToArray();
            var levelMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(skyMeshes);
            Assert.NotEmpty(levelMeshes);
            Assert.Equal(document.Meshes.Count, skyMeshes.Length + levelMeshes.Length);
            AssertLayerOrder(document.Meshes);

            Assert.All(skyMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(levelMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(document.Meshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.InRange(primitive.MaterialIndex, 0, document.Materials.Count - 1));
            Assert.All(document.Materials, static material =>
                Assert.True(material.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || material.Name.StartsWith("level__", StringComparison.Ordinal)));
            Assert.All(document.Textures, static texture =>
                Assert.True(texture.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || texture.Name.StartsWith("level__", StringComparison.Ordinal)));

            foreach (var mesh in document.Meshes)
            {
                var expectedPrefix = mesh.Name.StartsWith("sky__", StringComparison.Ordinal)
                    ? "sky__"
                    : "level__";
                foreach (var primitive in mesh.Primitives)
                {
                    var material = document.Materials[primitive.MaterialIndex];
                    Assert.StartsWith(expectedPrefix, material.Name, StringComparison.Ordinal);
                    if (material.TextureIndex is not { } textureIndex)
                    {
                        continue;
                    }

                    var texture = document.Textures[textureIndex];
                    Assert.StartsWith(expectedPrefix, texture.Name, StringComparison.Ordinal);
                }
            }

            var painted = PaintedGround.Count(document);
            paintedCount += painted;
            emittedTextureCount += document.Textures.Count - painted;
            var documentSkyBoundMaterialCount = 0;
            var documentLevelBoundMaterialCount = 0;
            foreach (var material in document.Materials.Where(static material =>
                         material.TextureIndex != null))
            {
                Assert.InRange(material.TextureIndex!.Value, 0, document.Textures.Count - 1);
                boundMaterialCount++;
                if (material.Name.StartsWith("sky__", StringComparison.Ordinal))
                {
                    skyBoundMaterialCount++;
                    documentSkyBoundMaterialCount++;
                }
                else if (material.Name.StartsWith("level__", StringComparison.Ordinal))
                {
                    levelBoundMaterialCount++;
                    documentLevelBoundMaterialCount++;
                }
            }

            Assert.True(documentSkyBoundMaterialCount > 0);
            Assert.True(documentLevelBoundMaterialCount > 0);

            if (ownership.IsNetworkVariant)
            {
                networkCount++;
            }

            triangleCount += document.TriangleCount;
        }

        Assert.Equal(15, networkCount);
        Assert.Equal(1_323_958, triangleCount);
        Assert.Equal(13_012, emittedTextureCount);
        Assert.Equal(487, paintedCount);
        Assert.Equal(74_927, boundMaterialCount);
        Assert.Equal(138, skyBoundMaterialCount);
        Assert.Equal(74_789, levelBoundMaterialCount);
    }

    [CorpusFact]
    public void Corpus_DatapWadAllThirtyShippingVariantsMatchLooseCompositionTotals()
    {
        var buildRoot = FindBuildRoot();
        Assert.SkipWhen(buildRoot == null, "THUG2 PS2 final build is not available");
        var wadPath = Path.Combine(buildRoot, "DATAP.WAD");
        Assert.SkipWhen(!File.Exists(wadPath), "THUG2 PS2 DATAP.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var candidates = backend.Entries
                .Where(static entry => IsDirectLevelScene(entry.FullName))
                .Select(entry =>
                {
                    var source = new ArchiveAssetSource(backend, entry);
                    var success = Thug2Ps2LevelManifest.TryResolve(
                        source,
                        out var composition,
                        TestContext.Current.CancellationToken);
                    return (Source: source, Success: success, Composition: composition);
                })
                .ToArray();
            Assert.Equal(90, candidates.Length);
            var mains = candidates.Where(static candidate => candidate.Success).ToArray();
            Assert.Equal(30, mains.Length);

            var parser = new MeshModelParser();
            long triangleCount = 0;
            long emittedTextureCount = 0;
            long paintedCount = 0;
            long boundMaterialCount = 0;
            long skyBoundMaterialCount = 0;
            long levelBoundMaterialCount = 0;
            var networkCount = 0;
            foreach (var main in mains)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var document = Parse(parser, main.Source);
                var ownership = Assert.Single(
                    document.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
                Assert.Equal(
                    main.Composition!.ManifestEntry.StructureName,
                    ownership.StructureName);
                Assert.Equal(
                    Path.GetFileName(main.Composition.LevelScenePath),
                    ownership.LevelSceneName,
                    true);
                Assert.Equal(
                    Path.GetFileName(main.Composition.SkyScenePath),
                    ownership.SkySceneName,
                    true);
                Assert.Equal(main.Composition.IsNetworkVariant, ownership.IsNetworkVariant);

                var skyMeshes = document.Meshes
                    .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                    .ToArray();
                var levelMeshes = document.Meshes
                    .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                    .ToArray();
                Assert.NotEmpty(skyMeshes);
                Assert.NotEmpty(levelMeshes);
                Assert.Equal(document.Meshes.Count, skyMeshes.Length + levelMeshes.Length);
                AssertLayerOrder(document.Meshes);
                Assert.All(skyMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                    Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
                Assert.All(levelMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                    Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));

                foreach (var material in document.Materials.Where(static material =>
                             material.TextureIndex != null))
                {
                    Assert.InRange(material.TextureIndex!.Value, 0, document.Textures.Count - 1);
                    boundMaterialCount++;
                    if (material.Name.StartsWith("sky__", StringComparison.Ordinal))
                    {
                        skyBoundMaterialCount++;
                    }
                    else
                    {
                        levelBoundMaterialCount++;
                    }
                }

                if (ownership.IsNetworkVariant)
                {
                    networkCount++;
                }

                triangleCount += document.TriangleCount;
                var painted = PaintedGround.Count(document);
                paintedCount += painted;
                emittedTextureCount += document.Textures.Count - painted;
            }

            Assert.Equal(15, networkCount);
            Assert.Equal(1_323_958, triangleCount);
            Assert.Equal(13_012, emittedTextureCount);
            Assert.Equal(487, paintedCount);
            Assert.Equal(74_927, boundMaterialCount);
            Assert.Equal(138, skyBoundMaterialCount);
            Assert.Equal(74_789, levelBoundMaterialCount);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void Corpus_NormalAndNetworkVariantsExportWithOneUnsuffixedSkyOwner()
    {
        var normalPath = FindLevelScene("tr");
        var networkPath = FindLevelScene("tr", true);
        Assert.SkipWhen(normalPath == null || networkPath == null,
            "THUG2 PS2 training normal and network GEOMs are not both available");

        var parser = new MeshModelParser();
        var normal = Parse(parser, normalPath);
        var network = Parse(parser, networkPath);
        var normalOwnership = Assert.Single(
            normal.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        var networkOwnership = Assert.Single(
            network.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        Assert.False(normalOwnership.IsNetworkVariant);
        Assert.True(networkOwnership.IsNetworkVariant);
        Assert.Equal("tr_sky.geom.ps2", normalOwnership.SkySceneName, true);
        Assert.Equal(normalOwnership.SkySceneName, networkOwnership.SkySceneName, true);

        var (normalGlb, normalTriangles) = ModelExportService.BuildGlbBytes(normal);
        var (networkGlb, networkTriangles) = ModelExportService.BuildGlbBytes(network);
        Assert.NotNull(normalGlb);
        Assert.NotNull(networkGlb);
        Assert.Equal(normal.TriangleCount, normalTriangles);
        Assert.Equal(network.TriangleCount, networkTriangles);
        Assert.True(normalGlb.Length > 1_000_000);
        Assert.True(networkGlb.Length > 1_000_000);
    }

    [CorpusTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Corpus_MissingOrMalformedSkyFailsOpenToExactStandaloneMain(
        bool materializeMalformedSky,
        bool parseableButEmpty)
    {
        var manifest = FindShippingManifest();
        var menuManifest = FindShippingMenuManifest();
        var sourceMain = FindLevelScene("tr");
        var sourceMainTexture = FindLevelTexture("tr");
        Assert.SkipWhen(
            manifest == null || menuManifest == null || sourceMain == null
            || sourceMainTexture == null,
            "THUG2 PS2 manifests and training main are not available");

        using var temp = new TempDirectory();
        var canonicalMain = Path.Combine(
            temp.Path, "DATAP", "levels", "tr", "tr.geom.ps2");
        var canonicalMainTexture = Path.Combine(
            temp.Path, "DATAP", "levels", "tr", "tr.tex.ps2");
        var copiedManifest = Path.Combine(
            temp.Path, "DATAP", "scripts", "game", "levels.qb");
        var copiedMenuManifest = Path.Combine(
            temp.Path,
            "DATAP",
            "scripts",
            "game",
            "menu",
            "gamemenu_levelselect.qb");
        var contextFreeMain = Path.Combine(
            temp.Path, "standalone", "tr.geom.ps2");
        var contextFreeTexture = Path.Combine(
            temp.Path, "standalone", "tr.tex.ps2");
        CopyFile(manifest, copiedManifest);
        CopyFile(menuManifest, copiedMenuManifest);
        CopyFile(sourceMain, canonicalMain);
        CopyFile(sourceMainTexture, canonicalMainTexture);
        CopyFile(sourceMain, contextFreeMain);
        CopyFile(sourceMainTexture, contextFreeTexture);

        if (materializeMalformedSky)
        {
            var malformedSky = Path.Combine(
                temp.Path,
                "DATAP",
                "levels",
                "tr_sky",
                "tr_sky.geom.ps2");
            Directory.CreateDirectory(Path.GetDirectoryName(malformedSky)!);
            File.WriteAllBytes(
                malformedSky,
                parseableButEmpty ? new byte[80] : [0x0B, 0x00, 0x00, 0x00]);
        }

        Assert.Equal(materializeMalformedSky, Thug2Ps2LevelManifest.TryResolve(
            canonicalMain,
            out _,
            TestContext.Current.CancellationToken));

        var parser = new MeshModelParser();
        var fallback = Parse(parser, canonicalMain);
        var standalone = Parse(parser, contextFreeMain);
        Assert.Empty(fallback.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        Assert.Equal(standalone.TriangleCount, fallback.TriangleCount);
        Assert.Equal(
            standalone.Materials.Select(static material => material.Name),
            fallback.Materials.Select(static material => material.Name));
        Assert.Equal(
            standalone.Meshes.Select(static mesh => mesh.Name),
            fallback.Meshes.Select(static mesh => mesh.Name));

        var (fallbackGlb, fallbackTriangles) = ModelExportService.BuildGlbBytes(fallback);
        var (standaloneGlb, standaloneTriangles) = ModelExportService.BuildGlbBytes(standalone);
        Assert.NotNull(fallbackGlb);
        Assert.NotNull(standaloneGlb);
        Assert.Equal(standaloneTriangles, fallbackTriangles);
        Assert.Equal(standaloneGlb, fallbackGlb);
    }

    [CorpusFact]
    public void Corpus_CompositionDoesNotReuseStandaloneBuildTreeTextureFallback()
    {
        var manifest = FindShippingManifest();
        var menuManifest = FindShippingMenuManifest();
        var sourceMain = FindLevelScene("tr");
        var sourceMainTexture = FindLevelTexture("tr");
        var sourceSky = FindLevelScene("tr_sky");
        var sourceSkyTexture = FindLevelTexture("tr_sky");
        Assert.SkipWhen(
            manifest == null || menuManifest == null || sourceMain == null
            || sourceMainTexture == null || sourceSky == null || sourceSkyTexture == null,
            "THUG2 PS2 manifests and training main/sky companions are not available");

        using var temp = new TempDirectory();
        var canonicalMain = Path.Combine(
            temp.Path, "DATAP", "levels", "tr", "tr.geom.ps2");
        var canonicalSky = Path.Combine(
            temp.Path, "DATAP", "levels", "tr_sky", "tr_sky.geom.ps2");
        var canonicalSkyTexture = Path.Combine(
            temp.Path, "DATAP", "levels", "tr_sky", "tr_sky.tex.ps2");
        CopyFile(manifest, Path.Combine(
            temp.Path, "DATAP", "scripts", "game", "levels.qb"));
        CopyFile(menuManifest, Path.Combine(
            temp.Path,
            "DATAP",
            "scripts",
            "game",
            "menu",
            "gamemenu_levelselect.qb"));
        CopyFile(sourceMain, canonicalMain);
        CopyFile(sourceSky, canonicalSky);
        CopyFile(sourceSkyTexture, canonicalSkyTexture);

        // The ordinary standalone path can discover this PRE-shaped fallback.
        // The authored composition must use only the selected GEOM's directory.
        CopyFile(sourceMainTexture, Path.Combine(
            temp.Path,
            "pre",
            "trScn",
            "Levels",
            "tr",
            "tr.tex.ps2"));

        var document = Parse(new MeshModelParser(), canonicalMain);
        Assert.Single(document.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        Assert.Contains(document.Meshes, static mesh =>
            mesh.Name.StartsWith("level__", StringComparison.Ordinal));
        Assert.DoesNotContain(document.Textures, static texture =>
            texture.Name.StartsWith("level__", StringComparison.Ordinal));
    }

    [CorpusFact]
    public void Corpus_PreCancelledImportPropagatesWithoutFallback()
    {
        var main = FindLevelScene("tr");
        Assert.SkipWhen(main == null, "THUG2 PS2 training main is not available");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            Parse(new MeshModelParser(), main, cancelled.Token));
    }

    private string? FindBuildRoot()
    {
        if (paths.SampleBuildsDir == null)
        {
            return null;
        }

        var root = Path.Combine(paths.SampleBuildsDir, Build);
        return Directory.Exists(root) ? root : null;
    }

    private string? FindShippingManifest()
    {
        return FindUniqueCanonicalFile(
            "levels.qb", "/DATAP/scripts/game/levels.qb");
    }

    private string? FindShippingMenuManifest()
    {
        return FindUniqueCanonicalFile(
            "gamemenu_levelselect.qb",
            "/DATAP/scripts/game/menu/gamemenu_levelselect.qb");
    }

    private string? FindUniqueCanonicalFile(string fileName, string canonicalSuffix)
    {
        var candidates = paths.FindSampleFiles(Build, fileName)
            .Where(path => path.Replace('\\', '/').EndsWith(
                canonicalSuffix, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private string? FindLevelScene(string stem, bool isNetworkVariant = false)
    {
        return FindLevelAsset(stem, isNetworkVariant, SceneSuffix);
    }

    private string? FindLevelTexture(string stem, bool isNetworkVariant = false)
    {
        return FindLevelAsset(stem, isNetworkVariant, TextureSuffix);
    }

    private string? FindLevelAsset(
        string stem,
        bool isNetworkVariant,
        string suffix)
    {
        var fileName = stem + (isNetworkVariant ? "_net" : string.Empty) + suffix;
        var candidates = paths.FindSampleFiles(Build, fileName)
            .Where(path => path.Replace('\\', '/').EndsWith(
                $"/DATAP/levels/{stem}/{fileName}",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static string GetLevelsRoot(string manifest)
    {
        var gameDirectory = Directory.GetParent(manifest)!;
        var scriptsDirectory = gameDirectory.Parent!;
        var datapRoot = scriptsDirectory.Parent!;
        return Path.Combine(datapRoot.FullName, "levels");
    }

    private static string[] FindScenes(string levelsRoot)
    {
        return Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsDirectLevelScene(string path)
    {
        var parts = path.Replace('\\', '/').Trim('/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[1].Length > 0
               && parts[2].Length > SceneSuffix.Length
               && parts[2].EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        ArchiveAssetSource source)
    {
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(source.EntryName)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        string path,
        CancellationToken cancellationToken = default)
    {
        var source = new FileSystemAssetSource(path);
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(path)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            CancellationToken = cancellationToken == CancellationToken.None
                ? TestContext.Current.CancellationToken
                : cancellationToken
        });
    }

    private static void AssertLayerOrder(IReadOnlyList<ModelMesh> meshes)
    {
        var reachedLevel = false;
        foreach (var mesh in meshes)
        {
            if (mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            {
                Assert.False(reachedLevel);
            }
            else
            {
                Assert.StartsWith("level__", mesh.Name, StringComparison.Ordinal);
                reachedLevel = true;
            }
        }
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
            Path = Directory.CreateTempSubdirectory("nmt-thug2-ps2-").FullName;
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