using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThugPs2LevelCompositionTests(TestPaths paths)
{
    private static readonly string[] ExpectedSceneNames =
    [
        "mainmenu", "mainmenu_net", "nj_skateshop", "nj_skateshop_net", "SJ", "SJ_net"
    ];

    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";

    [CorpusFact]
    public void Corpus_AllThirtyEightDirectVariantsComposeInAuthoredOrder()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var levelsRoot = GetLevelsRoot(manifest);
        var allScenes = FindScenes(levelsRoot);
        var mains = allScenes
            .Select(path => (
                Path: path,
                Success: ThugPs2LevelManifest.TryResolve(
                    path,
                    out var composition,
                    TestContext.Current.CancellationToken),
                Composition: composition))
            .Where(static candidate => candidate.Success)
            .OrderBy(static candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(121, allScenes.Length);
        Assert.Equal(38, mains.Length);

        var parser = new MeshModelParser();
        long triangleCount = 0;
        long emittedTextureCount = 0;
        long paintedCount = 0;
        long boundMaterialCount = 0;
        long skyBoundMaterialCount = 0;
        long levelBoundMaterialCount = 0;
        var skyCount = 0;
        var noSky = new List<string>();
        var networkCount = 0;
        foreach (var main in mains)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var document = Parse(parser, main.Path);
            var ownership = Assert.Single(
                document.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
            Assert.Equal(Path.GetFileName(main.Path), ownership.LevelSceneName, true);
            Assert.Equal(main.Composition!.IsNetworkVariant, ownership.IsNetworkVariant);
            Assert.Null(ownership.OuterShellSceneName);

            var skyMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                .ToArray();
            var levelMeshes = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(levelMeshes);
            Assert.Equal(document.Meshes.Count, skyMeshes.Length + levelMeshes.Length);
            AssertLayerOrder(document.Meshes);

            if (main.Composition.SkyScenePath == null)
            {
                Assert.Null(ownership.SkySceneName);
                Assert.Empty(skyMeshes);
                noSky.Add(main.Composition.ManifestEntry.LevelName
                          + (main.Composition.IsNetworkVariant ? "_net" : string.Empty));
            }
            else
            {
                Assert.Equal(
                    Path.GetFileName(main.Composition.SkyScenePath),
                    ownership.SkySceneName,
                    true);
                Assert.NotEmpty(skyMeshes);
                skyCount++;
            }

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

            Assert.True(documentLevelBoundMaterialCount > 0);
            if (main.Composition.SkyScenePath == null
                || main.Composition.ManifestEntry.SkyName!.Equals(
                    "Green_Sky", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal(0, documentSkyBoundMaterialCount);
            }
            else
            {
                Assert.True(documentSkyBoundMaterialCount > 0);
            }

            if (ownership.IsNetworkVariant)
            {
                networkCount++;
            }

            triangleCount += document.TriangleCount;
        }

        Assert.Equal(32, skyCount);
        Assert.Equal(19, networkCount);
        Assert.Equal(ExpectedSceneNames.Order(StringComparer.OrdinalIgnoreCase), noSky.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(1_481_704, triangleCount);
        Assert.Equal(14_728, emittedTextureCount);
        Assert.Equal(508, paintedCount);
        Assert.Equal(94_826, boundMaterialCount);
        Assert.Equal(228, skyBoundMaterialCount);
        Assert.Equal(94_598, levelBoundMaterialCount);
    }

    [CorpusFact]
    public void Corpus_Skate5WadAllThirtyEightVariantsMatchLooseCompositionTotals()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THUG PS2 shipping Levels.qb is not available");
        var buildRoot = GetBuildRoot(manifest);
        var wadPath = Path.Combine(buildRoot, "SKATE5.WAD");
        Assert.SkipWhen(!File.Exists(wadPath), "THUG PS2 SKATE5.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            Assert.Equal(9_591, backend.Entries.Count);
            Assert.Equal(
                backend.Entries.Count,
                backend.Entries.Select(static entry => NormalizeArchivePath(entry.FullName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());

            var candidates = backend.Entries
                .Where(static entry => IsDirectLevelScene(entry.FullName))
                .Select(entry =>
                {
                    var source = new ArchiveAssetSource(backend, entry);
                    var success = ThugPs2LevelManifest.TryResolve(
                        source,
                        out var composition,
                        TestContext.Current.CancellationToken);
                    return (Source: source, Success: success, Composition: composition);
                })
                .ToArray();
            Assert.Equal(121, candidates.Length);
            var mains = candidates.Where(static candidate => candidate.Success).ToArray();
            Assert.Equal(38, mains.Length);

            var parser = new MeshModelParser();
            long triangles = 0;
            long textures = 0;
            long paintedTextures = 0;
            long boundMaterials = 0;
            long skyBoundMaterials = 0;
            long levelBoundMaterials = 0;
            var skyCount = 0;
            var networkCount = 0;
            ModelDocument? archiveNj = null;
            foreach (var main in mains)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var document = Parse(parser, main.Source);
                var ownership = Assert.Single(
                    document.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
                Assert.Equal(
                    main.Composition!.ManifestEntry.StructureName,
                    ownership.StructureName);
                Assert.Equal(main.Composition.IsNetworkVariant, ownership.IsNetworkVariant);
                Assert.Equal(
                    Path.GetFileName(main.Composition.LevelScenePath),
                    ownership.LevelSceneName,
                    true);

                if (ownership.IsNetworkVariant)
                {
                    networkCount++;
                }

                if (ownership.SkySceneName != null)
                {
                    skyCount++;
                }

                foreach (var material in document.Materials.Where(static material =>
                             material.TextureIndex != null))
                {
                    boundMaterials++;
                    if (material.Name.StartsWith("sky__", StringComparison.Ordinal))
                    {
                        skyBoundMaterials++;
                    }
                    else
                    {
                        levelBoundMaterials++;
                    }
                }

                triangles += document.TriangleCount;
                var painted = PaintedGround.Count(document);
                paintedTextures += painted;
                textures += document.Textures.Count - painted;
                if (!ownership.IsNetworkVariant
                    && main.Composition.ManifestEntry.LevelName.Equals(
                        "NJ", StringComparison.OrdinalIgnoreCase))
                {
                    archiveNj = document;
                }
            }

            Assert.Equal(19, networkCount);
            Assert.Equal(32, skyCount);
            Assert.Equal(1_481_704, triangles);
            Assert.Equal(14_728, textures);
            Assert.Equal(508, paintedTextures);
            Assert.Equal(94_826, boundMaterials);
            Assert.Equal(228, skyBoundMaterials);
            Assert.Equal(94_598, levelBoundMaterials);

            Assert.NotNull(archiveNj);
            var looseNjPath = FindLevelScene("NJ");
            Assert.NotNull(looseNjPath);
            var looseNj = Parse(parser, looseNjPath);
            var (archiveGlb, archiveTriangles) = ModelExportService.BuildGlbBytes(archiveNj);
            var (looseGlb, looseTriangles) = ModelExportService.BuildGlbBytes(looseNj);
            Assert.Equal(looseTriangles, archiveTriangles);
            Assert.Equal(looseGlb, archiveGlb);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void Corpus_NormalAndNetworkVariantsExportWithOneUnsuffixedSkyOwner()
    {
        var normalPath = FindLevelScene("NJ");
        var networkPath = FindLevelScene("NJ", true);
        Assert.SkipWhen(normalPath == null || networkPath == null,
            "THUG PS2 NJ normal and network GEOMs are not both available");

        var parser = new MeshModelParser();
        var normal = Parse(parser, normalPath);
        var network = Parse(parser, networkPath);
        var normalOwnership = Assert.Single(
            normal.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
        var networkOwnership = Assert.Single(
            network.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
        Assert.False(normalOwnership.IsNetworkVariant);
        Assert.True(networkOwnership.IsNetworkVariant);
        Assert.Equal("NJ_Sky.geom.ps2", normalOwnership.SkySceneName, true);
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
    [InlineData(false)]
    [InlineData(true)]
    public void Corpus_MissingOrMalformedSkyFailsOpenToExactStandaloneMain(
        bool materializeMalformedSky)
    {
        var manifest = FindShippingManifest();
        var sourceMain = FindLevelScene("NJ");
        Assert.SkipWhen(manifest == null || sourceMain == null,
            "THUG PS2 manifest and NJ main are not available");

        using var temp = new TempDirectory();
        var canonicalMain = Path.Combine(
            temp.Path, "SKATE5", "Levels", "NJ", "NJ.geom.ps2");
        var copiedManifest = Path.Combine(
            temp.Path, "SKATE5", "Scripts", "game", "Levels.qb");
        var contextFreeMain = Path.Combine(
            temp.Path, "standalone", "NJ.geom.ps2");
        CopyFile(manifest, copiedManifest);
        CopyFile(sourceMain, canonicalMain);
        CopyFile(sourceMain, contextFreeMain);

        if (materializeMalformedSky)
        {
            var malformedSky = Path.Combine(
                temp.Path,
                "SKATE5",
                "Levels",
                "NJ_Sky",
                "NJ_Sky.geom.ps2");
            Directory.CreateDirectory(Path.GetDirectoryName(malformedSky)!);
            File.WriteAllBytes(malformedSky, [0x0B, 0x00, 0x00, 0x00]);
        }

        Assert.Equal(materializeMalformedSky, ThugPs2LevelManifest.TryResolve(
            canonicalMain,
            out _,
            TestContext.Current.CancellationToken));

        var parser = new MeshModelParser();
        var fallback = Parse(parser, canonicalMain);
        var standalone = Parse(parser, contextFreeMain);
        Assert.Empty(fallback.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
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

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Corpus_MissingOrMalformedPackagedSkyTextureKeepsBothGeometryLayers(
        bool materializeMalformedTexture)
    {
        var manifest = FindShippingManifest();
        var sourceMain = FindLevelScene("NJ");
        Assert.SkipWhen(manifest == null || sourceMain == null,
            "THUG PS2 manifest and NJ main are not available");
        Assert.True(ThugPs2LevelManifest.TryResolve(
            sourceMain,
            out var sourceComposition,
            TestContext.Current.CancellationToken));
        Assert.NotNull(sourceComposition);
        Assert.NotNull(sourceComposition.SkyScenePath);
        Assert.NotNull(sourceComposition.LevelTexturePath);
        Assert.NotNull(sourceComposition.SkyTexturePath);

        using var temp = new TempDirectory();
        var sourceSkate5Root = Directory.GetParent(GetLevelsRoot(manifest))!.FullName;
        var copiedSkate5Root = Path.Combine(temp.Path, "SKATE5");

        string CopyOwned(string source)
        {
            var destination = Path.Combine(
                copiedSkate5Root,
                Path.GetRelativePath(sourceSkate5Root, source));
            CopyFile(source, destination);
            return destination;
        }

        CopyOwned(manifest);
        var copiedMain = CopyOwned(sourceComposition.LevelScenePath);
        CopyOwned(sourceComposition.SkyScenePath!);
        CopyOwned(sourceComposition.LevelTexturePath!);
        var copiedSkyTexture = Path.Combine(
            copiedSkate5Root,
            Path.GetRelativePath(sourceSkate5Root, sourceComposition.SkyTexturePath!));
        if (materializeMalformedTexture)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copiedSkyTexture)!);
            File.WriteAllBytes(copiedSkyTexture, [0x0B, 0x00, 0x00, 0x00]);
        }

        Assert.True(ThugPs2LevelManifest.TryResolve(
            copiedMain,
            out var copiedComposition,
            TestContext.Current.CancellationToken));
        Assert.Equal(materializeMalformedTexture, copiedComposition!.SkyTexturePath != null);

        var document = Parse(new MeshModelParser(), copiedMain);
        Assert.Single(document.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
        var skyMeshes = document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .ToArray();
        var levelMeshes = document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(skyMeshes);
        Assert.NotEmpty(levelMeshes);
        Assert.All(
            document.Materials.Where(static material =>
                material.Name.StartsWith("sky__", StringComparison.Ordinal)),
            static material => Assert.Null(material.TextureIndex));
        Assert.Contains(
            document.Materials.Where(static material =>
                material.Name.StartsWith("level__", StringComparison.Ordinal)),
            static material => material.TextureIndex != null);
    }

    [CorpusFact]
    public void Corpus_RawScenePreOnlyMatchesExtractedAndConflictingMirrorFailsClosed()
    {
        var manifest = FindShippingManifest();
        var sourceMain = FindLevelScene("NJ");
        Assert.SkipWhen(manifest == null || sourceMain == null,
            "THUG PS2 manifest and NJ main are not available");
        Assert.True(ThugPs2LevelManifest.TryResolve(
            sourceMain,
            out var sourceComposition,
            TestContext.Current.CancellationToken));
        Assert.NotNull(sourceComposition!.SkyScenePath);

        var sourceSkate5Root = Directory.GetParent(GetLevelsRoot(manifest))!.FullName;
        var rawPre = Path.Combine(sourceSkate5Root, "Pre", "NJscn.pre");
        Assert.SkipWhen(!File.Exists(rawPre), "THUG PS2 raw NJscn.pre is not available");
        using var temp = new TempDirectory();
        var copiedRoot = Path.Combine(temp.Path, "SKATE5");

        string CopyRelative(string source)
        {
            var destination = Path.Combine(
                copiedRoot,
                Path.GetRelativePath(sourceSkate5Root, source));
            CopyFile(source, destination);
            return destination;
        }

        CopyRelative(manifest);
        var copiedMain = CopyRelative(sourceComposition.LevelScenePath);
        CopyRelative(sourceComposition.SkyScenePath!);
        CopyRelative(rawPre);

        Assert.True(ThugPs2LevelManifest.TryResolve(
            copiedMain,
            out var rawOnlyComposition,
            TestContext.Current.CancellationToken));
        Assert.Null(rawOnlyComposition!.LevelTexturePath);
        Assert.Null(rawOnlyComposition.SkyTexturePath);

        var parser = new MeshModelParser();
        var rawOnly = Parse(parser, copiedMain);
        var extracted = Parse(parser, sourceMain);
        var painted = PaintedGround.Count(rawOnly);
        Assert.Equal(65, painted);
        Assert.Equal(847, rawOnly.Textures.Count - painted);
        Assert.Equal(5_594, rawOnly.Materials.Count(static material =>
            material.TextureIndex != null));
        var (rawGlb, rawTriangles) = ModelExportService.BuildGlbBytes(rawOnly);
        var (extractedGlb, extractedTriangles) = ModelExportService.BuildGlbBytes(extracted);
        Assert.Equal(extractedTriangles, rawTriangles);
        Assert.Equal(extractedGlb, rawGlb);

        Assert.NotNull(sourceComposition.LevelTexturePath);
        var conflictingTexturePath = Path.Combine(
            copiedRoot,
            Path.GetRelativePath(sourceSkate5Root, sourceComposition.LevelTexturePath!));
        var conflictingTexture = File.ReadAllBytes(sourceComposition.LevelTexturePath!);
        Assert.NotEmpty(conflictingTexture);
        conflictingTexture[^1] ^= 0xFF;
        Directory.CreateDirectory(Path.GetDirectoryName(conflictingTexturePath)!);
        File.WriteAllBytes(conflictingTexturePath, conflictingTexture);

        Assert.True(ThugPs2LevelManifest.TryResolve(
            copiedMain,
            out var conflictingComposition,
            TestContext.Current.CancellationToken));
        Assert.NotNull(conflictingComposition!.LevelTexturePath);
        var conflicting = Parse(parser, copiedMain);
        Assert.Single(conflicting.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
        Assert.Equal(rawOnly.TriangleCount, conflicting.TriangleCount);
        Assert.Equal(
            rawOnly.Meshes.Select(static mesh => mesh.Name),
            conflicting.Meshes.Select(static mesh => mesh.Name));
        Assert.All(
            conflicting.Materials.Where(static material =>
                material.Name.StartsWith("level__", StringComparison.Ordinal)),
            static material => Assert.Null(material.TextureIndex));
        Assert.Contains(
            conflicting.Materials.Where(static material =>
                material.Name.StartsWith("sky__", StringComparison.Ordinal)),
            static material => material.TextureIndex != null);
    }

    [CorpusFact]
    public void Corpus_CancelledCompositionPropagatesInsteadOfFallingBack()
    {
        var main = FindLevelScene("NJ");
        Assert.SkipWhen(main == null, "THUG PS2 NJ main is not available");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            Parse(new MeshModelParser(), main, cancelled.Token));
    }

    private string? FindShippingManifest()
    {
        var candidates = paths.FindSampleFiles(Build, "Levels.qb")
            .Where(static path =>
            {
                var normalized = path.Replace('\\', '/');
                return normalized.EndsWith(
                           "/SKATE5/Scripts/game/Levels.qb",
                           StringComparison.OrdinalIgnoreCase)
                       && !normalized.Contains("/MTX/", StringComparison.OrdinalIgnoreCase);
            })
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private string? FindLevelScene(string stem, bool isNetworkVariant = false)
    {
        var fileName = stem
                       + (isNetworkVariant ? "_net" : string.Empty)
                       + SceneSuffix;
        var candidates = paths.FindSampleFiles(Build, fileName)
            .Where(path => path.Replace('\\', '/').EndsWith(
                $"/SKATE5/Levels/{stem}/{fileName}",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static string GetLevelsRoot(string manifest)
    {
        var gameDirectory = Directory.GetParent(manifest)!;
        var scriptsDirectory = gameDirectory.Parent!;
        var skate5Root = scriptsDirectory.Parent!;
        return Path.Combine(skate5Root.FullName, "Levels");
    }

    private static string GetBuildRoot(string manifest)
    {
        return Directory.GetParent(manifest)!.Parent!.Parent!.Parent!.FullName;
    }

    private static bool IsDirectLevelScene(string value)
    {
        var parts = NormalizeArchivePath(value)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[2].EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchivePath(string value)
    {
        return value.Replace('\\', '/').Trim('/');
    }

    private static string[] FindScenes(string levelsRoot)
    {
        return Directory.EnumerateFiles(levelsRoot, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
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

    private static ModelDocument Parse(
        MeshModelParser parser,
        ArchiveAssetSource source)
    {
        var fileName = Path.GetFileName(source.EntryName);
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = fileName,
            OutputStem = fileName[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            CancellationToken = TestContext.Current.CancellationToken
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
            Path = Directory.CreateTempSubdirectory("nmt-thug-ps2-").FullName;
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