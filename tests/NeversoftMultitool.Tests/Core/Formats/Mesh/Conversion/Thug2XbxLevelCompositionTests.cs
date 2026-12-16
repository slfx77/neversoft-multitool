using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2XbxLevelCompositionTests(TestPaths paths)
{
    private const string XboxBuild =
        "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";

    private const string WindowsBuild =
        "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";

    [Fact]
    public void UniqueOwnerSelectionRejectsCaseFoldedAmbiguity()
    {
        Assert.Null(Thug2XbxLevelManifest.SelectUniqueOwnedPath([], "AP", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(
            Path.Combine("root", "AP"),
            Thug2XbxLevelManifest.SelectUniqueOwnedPath(
                [Path.Combine("root", "AP")], "ap", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(Thug2XbxLevelManifest.SelectUniqueOwnedPath(
            [Path.Combine("a", "AP"), Path.Combine("b", "ap")], "AP", cancellationToken: TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void Corpus_AllSixtyExactOwnersHavePinnedSceneTextureAndCollisionCensus()
    {
        var owners = FindAllOwners();
        Assert.SkipWhen(owners == null,
            "THUG2 Xbox and Windows final builds are not both available");
        Assert.Equal(60, owners.Length);
        Assert.Equal(15, owners.Count(static owner =>
            owner.Composition.SourceLayout ==
            Thug2XbxLevelManifest.Layout.XboxExtractedPre));
        Assert.Equal(15, owners.Count(static owner =>
            owner.Composition.SourceLayout ==
            Thug2XbxLevelManifest.Layout.WindowsExtractedPre));
        Assert.Equal(30, owners.Count(static owner =>
            owner.Composition.SourceLayout ==
            Thug2XbxLevelManifest.Layout.WindowsDirect));
        Assert.Equal(15, owners.Count(static owner =>
            owner.Composition.IsNetworkVariant));

        long mainBytes = 0;
        long skyBytes = 0;
        long mainTriangles = 0;
        long skyTriangles = 0;
        long mainVertices = 0;
        long skyVertices = 0;
        long mainMaterials = 0;
        long skyMaterials = 0;
        long textureBytes = 0;
        long textureRecords = 0;
        long collisionBytes = 0;
        long collisionObjects = 0;
        long collisionVertices = 0;
        long collisionFaces = 0;
        long matchingCollisionObjects = 0;

        foreach (var owner in owners)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var mainData = File.ReadAllBytes(owner.Path);
            var skyData = File.ReadAllBytes(owner.Composition.SkyScenePath);
            var main = XbxSceneFile.Parse(mainData);
            var sky = XbxSceneFile.Parse(skyData);
            mainBytes += mainData.Length;
            skyBytes += skyData.Length;
            mainTriangles += main.TotalTriangles;
            skyTriangles += sky.TotalTriangles;
            mainVertices += main.TotalVertices;
            skyVertices += sky.TotalVertices;
            mainMaterials += main.Materials.Length;
            skyMaterials += sky.Materials.Length;

            foreach (var texturePath in new[]
                     {
                         owner.Composition.LevelTexturePath,
                         owner.Composition.SkyTexturePath
                     })
            {
                var textureData = File.ReadAllBytes(texturePath);
                Assert.True(XbxTexFile.IsTexFile(textureData));
                textureBytes += textureData.Length;
                textureRecords += BinaryPrimitives.ReadUInt32LittleEndian(
                    textureData.AsSpan(4));
            }

            var source = new FileSystemAssetSource(owner.Path);
            Assert.True(CollisionOverlayResolver.TryReadThug2XbxCollision(
                source,
                source.EntryName,
                TestContext.Current.CancellationToken,
                out var collisionOwner,
                out var companionName,
                out var collision));
            Assert.Equal(owner.Composition, collisionOwner);
            Assert.Equal(
                Path.GetFileName(owner.Composition.CollisionPath),
                companionName,
                true);
            Assert.NotNull(collision);
            collisionBytes += new FileInfo(owner.Composition.CollisionPath!).Length;
            collisionObjects += collision.Objects.Length;
            collisionVertices += collision.TotalVertices;
            collisionFaces += collision.TotalTriangles;
            var sceneChecksums = main.Sectors
                .Select(static sector => sector.Checksum)
                .ToHashSet();
            matchingCollisionObjects += collision.Objects.Count(obj =>
                obj.Checksum != 0 && sceneChecksums.Contains(obj.Checksum));
        }

        Assert.Equal(190_491_426, mainBytes);
        Assert.Equal(384_460, skyBytes);
        Assert.Equal(2_483_548, mainTriangles);
        Assert.Equal(10_268, skyTriangles);
        Assert.Equal(3_803_661, mainVertices);
        Assert.Equal(9_240, skyVertices);
        Assert.Equal(42_117, mainMaterials);
        Assert.Equal(248, skyMaterials);
        Assert.Equal(180_388_528, textureBytes);
        Assert.Equal(27_328, textureRecords);
        Assert.Equal(43_447_812, collisionBytes);
        Assert.Equal(51_989, collisionObjects);
        Assert.Equal(1_988_889, collisionVertices);
        Assert.Equal(1_694_421, collisionFaces);
        Assert.Equal(40_981, matchingCollisionObjects);
    }

    [CorpusFact]
    public void Corpus_OwnerFamiliesRetainExactNormalNetworkAndCrossPlatformParity()
    {
        var owners = FindAllOwners();
        Assert.SkipWhen(owners == null,
            "THUG2 Xbox and Windows final builds are not both available");

        var xbox = ByLevel(owners, Thug2XbxLevelManifest.Layout.XboxExtractedPre, false);
        var windowsPre = ByLevel(
            owners, Thug2XbxLevelManifest.Layout.WindowsExtractedPre, false);
        var windowsNormal = ByLevel(
            owners, Thug2XbxLevelManifest.Layout.WindowsDirect, false);
        var windowsNetwork = ByLevel(
            owners, Thug2XbxLevelManifest.Layout.WindowsDirect, true);

        var xboxWindowsIdenticalMains = 0;
        var normalNetworkIdenticalMains = 0;
        foreach (var level in xbox.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.True(FilesEqual(
                windowsNormal[level].Path, windowsPre[level].Path));
            Assert.True(FilesEqual(
                windowsNormal[level].Composition.SkyScenePath,
                windowsPre[level].Composition.SkyScenePath));
            Assert.True(FilesEqual(
                xbox[level].Composition.SkyScenePath,
                windowsNormal[level].Composition.SkyScenePath));
            Assert.True(FilesEqual(
                xbox[level].Composition.CollisionPath!,
                windowsNormal[level].Composition.CollisionPath!));
            Assert.True(FilesEqual(
                windowsPre[level].Composition.CollisionPath!,
                windowsNormal[level].Composition.CollisionPath!));
            Assert.True(FilesEqual(
                windowsNormal[level].Composition.SkyScenePath,
                windowsNetwork[level].Composition.SkyScenePath));
            Assert.DoesNotContain(
                "_net.scn.xbx",
                windowsNetwork[level].Composition.SkyScenePath,
                StringComparison.OrdinalIgnoreCase);

            if (FilesEqual(xbox[level].Path, windowsNormal[level].Path))
            {
                xboxWindowsIdenticalMains++;
            }

            if (FilesEqual(windowsNormal[level].Path, windowsNetwork[level].Path))
            {
                normalNetworkIdenticalMains++;
            }
        }

        Assert.Equal(10, xboxWindowsIdenticalMains);
        Assert.Equal(0, normalNetworkIdenticalMains);
    }

    [CorpusFact]
    public void Corpus_AllOwnersComposeSkyAndRepresentativeOverlayIsMetadataBound()
    {
        var owners = FindAllOwners();
        Assert.SkipWhen(owners == null,
            "THUG2 Xbox and Windows final builds are not both available");
        var parser = new MeshModelParser();
        long emittedTriangles = 0;
        foreach (var owner in owners)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(owner.Path);
            var document = parser.Parse(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = owner.Composition.ManifestEntry.LevelName
                             + (owner.Composition.IsNetworkVariant ? "_net" : string.Empty),
                SourceKind = ModelSourceKind.XbxScene,
                CancellationToken = TestContext.Current.CancellationToken
            });

            var metadata = Assert.Single(
                document.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
            Assert.Equal(
                Path.GetFileName(owner.Path), metadata.LevelSceneName, true);
            Assert.Equal(owner.Composition.IsNetworkVariant, metadata.IsNetworkVariant);
            var skyMeshes = document.Meshes.Where(static mesh =>
                mesh.Name.StartsWith("sky__", StringComparison.Ordinal)).ToArray();
            var levelMeshes = document.Meshes.Where(static mesh =>
                mesh.Name.StartsWith("level__", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(skyMeshes);
            Assert.NotEmpty(levelMeshes);
            Assert.All(skyMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(levelMeshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.NotEmpty(document.Textures);
            // Further passes lie on the same triangles, and cars and people are files of their own.
            emittedTriangles += levelMeshes.Concat(skyMeshes).SelectMany(static mesh => mesh.Primitives)
                .Where(static part => !part.Name.StartsWith("pass_", StringComparison.Ordinal)).Sum(static part => part.TriangleCount);
        }

        Assert.InRange(emittedTriangles, 2_000_000, 2_493_816);

        var representative = owners.Single(owner =>
            owner.Composition is
            {
                SourceLayout: Thug2XbxLevelManifest.Layout.WindowsDirect,
                IsNetworkVariant: false,
                ManifestEntry.LevelName: "AP"
            });
        var representativeSource = new FileSystemAssetSource(representative.Path);
        var plain = parser.Parse(Request(representativeSource, false));
        Assert.False(FilesEqual(
            representative.Composition.LevelTexturePath,
            representative.Composition.SkyTexturePath));
        var withUnrelatedExplicitTexture = parser.Parse(Request(
            representativeSource,
            false,
            representative.Composition.SkyTexturePath));
        var exporter = new GltfModelExporter();
        var (plainGlb, plainGlbTriangles) = exporter.BuildGlbBytes(plain);
        var (overrideGlb, overrideGlbTriangles) =
            exporter.BuildGlbBytes(withUnrelatedExplicitTexture);
        Assert.Equal(plainGlbTriangles, overrideGlbTriangles);
        Assert.Equal(plainGlb, overrideGlb);

        var overlaid = parser.Parse(Request(representativeSource, true));
        var overlay = Assert.Single(
            overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.True(overlay.TriangleCount > 0);
        Assert.Equal(plain.TriangleCount + overlay.TriangleCount, overlaid.TriangleCount);

        const float scale = 0.25f;
        var scaled = parser.Parse(Request(
            representativeSource,
            true,
            worldzoneScale: scale));
        AssertScaledBounds(
            Bounds(overlaid, "level__"), Bounds(scaled, "level__"), scale);
        AssertScaledBounds(
            Bounds(overlaid, "sky__"), Bounds(scaled, "sky__"), scale);
        AssertScaledBounds(
            Bounds(overlaid, "collision_overlay"),
            Bounds(scaled, "collision_overlay"),
            scale);

        plain.NativeMetadata.RemoveAll(static metadata =>
            metadata is Thug2XbxLevelCompositionMetadata);
        var before = Snapshot(plain);
        Assert.False(CollisionOverlayResolver.TryPopulate(
            plain,
            representativeSource,
            representativeSource.EntryName,
            ModelSourceKind.XbxScene,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, Snapshot(plain));
    }

    [CorpusFact]
    public void CanonicalSkyAndDamagedFingerprintFailClosedWhileLoosePairStaysGeneric()
    {
        var owners = FindAllOwners();
        Assert.SkipWhen(owners == null,
            "THUG2 Xbox and Windows final builds are not both available");
        var owner = owners.Single(candidate =>
            candidate.Composition is
            {
                SourceLayout: Thug2XbxLevelManifest.Layout.WindowsDirect,
                IsNetworkVariant: false,
                ManifestEntry.LevelName: "AP"
            });

        var skySource = new FileSystemAssetSource(owner.Composition.SkyScenePath);
        Assert.True(Thug2XbxLevelManifest.IsCanonicalSceneCandidate(
            skySource, TestContext.Current.CancellationToken));
        Assert.False(Thug2XbxLevelManifest.TryResolve(
            skySource.FileSystemPath, out _, TestContext.Current.CancellationToken));
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            skySource,
            skySource.EntryName,
            ModelSourceKind.XbxScene,
            cancellationToken: TestContext.Current.CancellationToken));

        using var temp = new TempDirectory();
        var copiedMain = Path.Combine(temp.Path, "Data", "levels", "AP", "AP.scn.xbx");
        var copiedSky = Path.Combine(
            temp.Path, "Data", "levels", "AP_Sky", "AP_Sky.scn.xbx");
        var copiedLevels = Path.Combine(
            temp.Path, "Data", "scripts", "game", "Levels.qb");
        Copy(owner.Path, copiedMain);
        Copy(owner.Composition.LevelTexturePath, Path.Combine(
            temp.Path, "Data", "levels", "AP", "AP.tex.xbx"));
        Copy(owner.Composition.CollisionPath!, Path.Combine(
            temp.Path, "Data", "levels", "AP", "AP.col.xbx"));
        Copy(owner.Composition.SkyScenePath, copiedSky);
        Copy(owner.Composition.SkyTexturePath, Path.Combine(
            temp.Path, "Data", "levels", "AP_Sky", "AP_Sky.tex.xbx"));
        Copy(owner.Composition.LevelsManifestPath, copiedLevels);
        Copy(owner.Composition.MenuManifestPath, Path.Combine(
            temp.Path,
            "Data",
            "scripts",
            "game",
            "menu",
            "gamemenu_levelselect.qb"));

        var copiedSource = new FileSystemAssetSource(copiedMain);
        Assert.True(Thug2XbxLevelManifest.TryResolve(
            copiedMain, out _, TestContext.Current.CancellationToken));
        var originalManifestBytes = File.ReadAllBytes(copiedLevels);
        var manifestBytes = (byte[])originalManifestBytes.Clone();
        manifestBytes[0] ^= 0x80;
        File.WriteAllBytes(copiedLevels, manifestBytes);
        Assert.True(Thug2XbxLevelManifest.IsCanonicalSceneCandidate(
            copiedSource, TestContext.Current.CancellationToken));
        Assert.False(Thug2XbxLevelManifest.TryResolve(
            copiedMain, out _, TestContext.Current.CancellationToken));
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            copiedSource,
            copiedSource.EntryName,
            ModelSourceKind.XbxScene,
            cancellationToken: TestContext.Current.CancellationToken));

        File.WriteAllBytes(copiedLevels, originalManifestBytes);
        File.WriteAllBytes(copiedSky, [0]);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            copiedSource,
            copiedSource.EntryName,
            ModelSourceKind.XbxScene,
            cancellationToken: TestContext.Current.CancellationToken));
        var fallback = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = copiedSource,
            FileName = copiedSource.EntryName,
            OutputStem = "AP",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = true,
            CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.Empty(fallback.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>());
        Assert.Empty(fallback.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.DoesNotContain(fallback.Meshes, static mesh =>
            mesh.Name.StartsWith("sky__", StringComparison.Ordinal));

        var looseScene = Path.Combine(temp.Path, "loose", "AP_Sky.scn.xbx");
        var looseCollision = Path.Combine(temp.Path, "loose", "AP_Sky.col.xbx");
        Copy(owner.Composition.SkyScenePath, looseScene);
        Copy(Path.ChangeExtension(
                owner.Composition.SkyScenePath[..^".scn.xbx".Length], ".col.xbx"),
            looseCollision);
        var looseSource = new FileSystemAssetSource(looseScene);
        Assert.False(Thug2XbxLevelManifest.IsCanonicalSceneCandidate(looseSource));
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            looseSource, looseSource.EntryName, ModelSourceKind.XbxScene));
    }

    private Owner[]? FindAllOwners()
    {
        if (paths.SampleBuildsDir == null)
        {
            return null;
        }

        var roots = new[]
        {
            Path.Combine(paths.SampleBuildsDir, XboxBuild),
            Path.Combine(paths.SampleBuildsDir, WindowsBuild)
        };
        if (roots.Any(static root => !Directory.Exists(root)))
        {
            return null;
        }

        return roots.SelectMany(root =>
                Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(static path => path.EndsWith(
                ".scn.xbx", StringComparison.OrdinalIgnoreCase))
            .Select(path => new
            {
                Path = path,
                Success = Thug2XbxLevelManifest.TryResolve(
                    path,
                    out var composition,
                    TestContext.Current.CancellationToken),
                Composition = composition
            })
            .Where(static candidate => candidate.Success)
            .Select(static candidate => new Owner(
                candidate.Path, candidate.Composition!))
            .OrderBy(static owner => owner.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Dictionary<string, Owner> ByLevel(
        IEnumerable<Owner> owners,
        Thug2XbxLevelManifest.Layout layout,
        bool isNetwork)
    {
        return owners.Where(owner =>
                owner.Composition.SourceLayout == layout
                && owner.Composition.IsNetworkVariant == isNetwork)
            .ToDictionary(
                static owner => owner.Composition.ManifestEntry.LevelName,
                StringComparer.OrdinalIgnoreCase);
    }

    private static bool FilesEqual(string left, string right)
    {
        return File.ReadAllBytes(left).AsSpan().SequenceEqual(File.ReadAllBytes(right));
    }

    private static MeshImportRequest Request(
        FileSystemAssetSource source,
        bool includeCollision,
        string? texturePath = null,
        float worldzoneScale = 1f)
    {
        return new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "AP",
            SourceKind = ModelSourceKind.XbxScene,
            TexturePath = texturePath,
            IncludeCollisionOverlay = includeCollision,
            WorldzoneScale = worldzoneScale,
            CancellationToken = TestContext.Current.CancellationToken
        };
    }

    private static (Vector3 Min, Vector3 Max) Bounds(
        ModelDocument document,
        string meshPrefix)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var count = 0;
        foreach (var vertex in document.Meshes
                     .Where(mesh => mesh.Name.StartsWith(
                         meshPrefix, StringComparison.Ordinal))
                     .SelectMany(static mesh => mesh.Primitives)
                     .SelectMany(static primitive => primitive.Vertices))
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
            count++;
        }

        Assert.True(count > 0, $"No vertices were emitted for '{meshPrefix}'.");
        return (min, max);
    }

    private static void AssertScaledBounds(
        (Vector3 Min, Vector3 Max) unscaled,
        (Vector3 Min, Vector3 Max) scaled,
        float scale)
    {
        AssertScaled(unscaled.Min, scaled.Min, scale);
        AssertScaled(unscaled.Max, scaled.Max, scale);

        static void AssertScaled(Vector3 source, Vector3 actual, float factor)
        {
            AssertComponent(source.X * factor, actual.X);
            AssertComponent(source.Y * factor, actual.Y);
            AssertComponent(source.Z * factor, actual.Z);
        }

        static void AssertComponent(float expected, float actual)
        {
            var tolerance = Math.Max(0.0001f, Math.Abs(expected) * 0.00001f);
            Assert.InRange(actual, expected - tolerance, expected + tolerance);
        }
    }

    private static (int Materials, int Meshes, int Nodes, int Metadata, int Triangles)
        Snapshot(ModelDocument document)
    {
        return (
            document.Materials.Count,
            document.Meshes.Count,
            document.Nodes.Count,
            document.NativeMetadata.Count,
            document.TriangleCount
        );
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private sealed record Owner(
        string Path,
        Thug2XbxLevelManifest.Resolved Composition);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nsm-thug2-xbx-level-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch
            {
                // Best-effort test cleanup.
            }
        }
    }
}