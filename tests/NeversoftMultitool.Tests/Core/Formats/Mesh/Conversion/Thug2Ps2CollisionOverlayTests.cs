using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2Ps2CollisionOverlayTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";

    [CorpusFact]
    public void Corpus_CanonicalTreeExposesExactlyThirtyManifestOwnedOverlays()
    {
        var buildRoot = FindBuildRoot();
        Assert.SkipWhen(buildRoot == null, "THUG2 PS2 final build is not available");
        var levelsRoot = Path.Combine(buildRoot, "DATAP", "levels");
        var scenes = FindFiles(levelsRoot, ".geom.ps2");
        var collisionPaths = FindFiles(levelsRoot, ".col.ps2");
        var texturePaths = FindFiles(levelsRoot, ".tex.ps2");
        Assert.Equal(90, scenes.Length);
        Assert.Equal(90, collisionPaths.Length);
        Assert.Equal(90, texturePaths.Length);

        var accepted = new List<(
            string Path,
            Thug2Ps2LevelManifest.Resolved Composition,
            ColScene Collision)>();
        var rejected = new List<string>();
        foreach (var scenePath in scenes)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(scenePath);
            if (CollisionOverlayResolver.TryReadThug2Ps2Collision(
                    source,
                    source.EntryName,
                    TestContext.Current.CancellationToken,
                    out var composition,
                    out var companionName,
                    out var collision))
            {
                Assert.NotNull(composition);
                Assert.NotNull(collision);
                Assert.Equal(
                    Path.GetFileName(scenePath)[..^SceneSuffix.Length] + ".col.ps2",
                    companionName,
                    true);
                accepted.Add((scenePath, composition, collision));
            }
            else
            {
                rejected.Add(scenePath);
            }
        }

        Assert.Equal(30, accepted.Count);
        Assert.Equal(60, rejected.Count);
        Assert.Equal(15, accepted.Count(static item => item.Composition.IsNetworkVariant));
        Assert.Equal(15, accepted.Count(static item => !item.Composition.IsNetworkVariant));
        Assert.All(rejected, scenePath =>
        {
            var source = new FileSystemAssetSource(scenePath);
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                cancellationToken: TestContext.Current.CancellationToken));
        });

        long ownerObjects = 0;
        long ownerVertices = 0;
        long ownerDeclaredFaces = 0;
        long ownerLargeFaces = 0;
        long ownerSmallFaces = 0;
        long ownerLargeVertices = 0;
        long ownerSmallVertices = 0;
        long ownerBytes = 0;
        long ownerEmittedTriangles = 0;
        foreach (var item in accepted)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var companionPath = item.Path[..^SceneSuffix.Length] + ".col.ps2";
            var data = File.ReadAllBytes(companionPath);
            ownerBytes += data.Length;
            ownerObjects += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            ownerVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
            ownerLargeFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
            ownerSmallFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
            ownerLargeVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20));
            ownerSmallVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24));
            ownerDeclaredFaces += item.Collision.TotalTriangles;
            ownerEmittedTriangles += CountEmittedTriangles(item.Collision);
        }

        Assert.Equal(25_531, ownerObjects);
        Assert.Equal(983_413, ownerVertices);
        Assert.Equal(837_417, ownerDeclaredFaces);
        Assert.Equal(162_505, ownerLargeFaces);
        Assert.Equal(674_912, ownerSmallFaces);
        Assert.Equal(24_488, ownerLargeVertices);
        Assert.Equal(958_925, ownerSmallVertices);
        Assert.Equal(21_473_824, ownerBytes);
        Assert.Equal(835_100, ownerEmittedTriangles);

        long allCollisionTriangles = 0;
        foreach (var collisionPath in collisionPaths)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            allCollisionTriangles += CountEmittedTriangles(ColFile.Parse(collisionPath));
        }

        Assert.Equal(903_326, allCollisionTriangles);
        Assert.Equal(2_159_058, 1_323_958 + ownerEmittedTriangles);
    }

    [CorpusFact]
    public void RepresentativeOverlay_IsOptInTransactionalAndMetadataBound()
    {
        var main = FindLevelScene("TR");
        Assert.SkipWhen(main == null, "THUG2 PS2 TR main is not available");
        var parser = new MeshModelParser();
        var plain = Parse(parser, main, false);
        var overlaid = Parse(parser, main, true);

        Assert.Single(plain.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        var overlay = Assert.Single(
            overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal("TR.col.ps2", overlay.CompanionName, true);
        Assert.True(overlay.TriangleCount > 0);
        Assert.Equal(plain.TriangleCount + overlay.TriangleCount, overlaid.TriangleCount);

        var missingOwner = Parse(parser, main, false);
        missingOwner.NativeMetadata.RemoveAll(static metadata => metadata is Thug2Ps2LevelCompositionMetadata);
        AssertNoMutationOnRejectedPopulate(missingOwner, main);

        var duplicateOwner = Parse(parser, main, false);
        var owner = Assert.Single(
            duplicateOwner.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
        duplicateOwner.NativeMetadata.Add(owner with { });
        AssertNoMutationOnRejectedPopulate(duplicateOwner, main);
    }

    [CorpusFact]
    public void CanonicalSkyIsTerminalButContextFreePairKeepsGenericBehavior()
    {
        var sky = FindLevelScene("TR_Sky");
        Assert.SkipWhen(sky == null, "THUG2 PS2 TR sky is not available");
        var canonicalSource = new FileSystemAssetSource(sky);
        Assert.True(File.Exists(sky[..^SceneSuffix.Length] + ".col.ps2"));
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            canonicalSource,
            canonicalSource.EntryName,
            ModelSourceKind.Ps2Geom,
            cancellationToken: TestContext.Current.CancellationToken));

        using var temp = new TempDirectory();
        var looseScene = Path.Combine(temp.Path, "TR_Sky.geom.ps2");
        var looseCollision = Path.Combine(temp.Path, "TR_Sky.col.ps2");
        File.Copy(sky, looseScene);
        File.Copy(sky[..^SceneSuffix.Length] + ".col.ps2", looseCollision);
        var looseSource = new FileSystemAssetSource(looseScene);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            looseSource,
            looseSource.EntryName,
            ModelSourceKind.Ps2Geom,
            cancellationToken: TestContext.Current.CancellationToken));

        var customScene = Path.Combine(
            temp.Path, "custom", "DATAP", "levels", "TR", "TR.geom.ps2");
        var customCollision = Path.Combine(
            temp.Path, "custom", "DATAP", "levels", "TR", "TR.col.ps2");
        CopyFile(sky, customScene);
        CopyFile(sky[..^SceneSuffix.Length] + ".col.ps2", customCollision);
        var customSource = new FileSystemAssetSource(customScene);
        Assert.False(Thug2Ps2LevelManifest.HasCanonicalManifestAnchor(customScene));
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            customSource,
            customSource.EntryName,
            ModelSourceKind.Ps2Geom,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void VersionAggregateIndexAndDegenerateDamageFailClosed()
    {
        var main = FindLevelScene("TR");
        var sky = FindLevelScene("TR_Sky");
        var manifests = FindManifestPaths();
        Assert.SkipWhen(main == null || sky == null || manifests == null,
            "THUG2 PS2 TR ownership inputs are not available");

        var sourceCollision = main[..^SceneSuffix.Length] + ".col.ps2";
        var original = File.ReadAllBytes(sourceCollision);
        using var temp = new TempDirectory();
        var copiedMain = Path.Combine(temp.Path, "DATAP", "levels", "TR", "TR.geom.ps2");
        var copiedCollision = Path.Combine(temp.Path, "DATAP", "levels", "TR", "TR.col.ps2");
        CopyFile(main, copiedMain);
        CopyFile(sky, Path.Combine(
            temp.Path, "DATAP", "levels", "TR_Sky", "TR_Sky.geom.ps2"));
        CopyFile(manifests.Value.Levels, Path.Combine(
            temp.Path, "DATAP", "scripts", "game", "levels.qb"));
        CopyFile(manifests.Value.Menu, Path.Combine(
            temp.Path,
            "DATAP",
            "scripts",
            "game",
            "menu",
            "gamemenu_levelselect.qb"));
        WriteFile(copiedCollision, original);
        var source = new FileSystemAssetSource(copiedMain);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source,
            source.EntryName,
            ModelSourceKind.Ps2Geom,
            cancellationToken: TestContext.Current.CancellationToken));

        var mutations = new[]
        {
            static data => BinaryPrimitives.WriteInt32LittleEndian(data, 9),
            static data => BinaryPrimitives.WriteInt32LittleEndian(
                data.AsSpan(12),
                checked(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)) + 1)),
            CorruptFirstFaceIndex,
            CollapseEveryFace
        };
        foreach (var mutate in mutations)
        {
            var damaged = (byte[])original.Clone();
            mutate(damaged);
            WriteFile(copiedCollision, damaged);
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                cancellationToken: TestContext.Current.CancellationToken));

            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = "TR",
                SourceKind = ModelSourceKind.Ps2Geom,
                CancellationToken = TestContext.Current.CancellationToken
            });
            var before = (
                document.Materials.Count,
                document.Meshes.Count,
                document.Nodes.Count,
                document.NativeMetadata.Count,
                document.TriangleCount);
            Assert.False(CollisionOverlayResolver.TryPopulate(
                document,
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(before, (
                document.Materials.Count,
                document.Meshes.Count,
                document.Nodes.Count,
                document.NativeMetadata.Count,
                document.TriangleCount));
        }

        WriteFile(copiedCollision, original);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CollisionOverlayResolver.HasSupportedCompanion(
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                cancelled.Token));
    }

    [CorpusFact]
    public void DatapWadLevelEntryComposesAndOverlaysWithoutExtraction()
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
            var scene = backend.FindByPath("levels/TR/TR.geom.ps2");
            var collision = backend.FindByPath("levels/TR/TR.col.ps2");
            Assert.NotNull(scene);
            Assert.NotNull(collision);
            var source = new ArchiveAssetSource(backend, scene);

            Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                cancellationToken: TestContext.Current.CancellationToken));

            var parser = new MeshModelParser();
            var plain = Parse(parser, source, false);
            var overlaid = Parse(parser, source, true);
            var owner = Assert.Single(
                plain.NativeMetadata.OfType<Thug2Ps2LevelCompositionMetadata>());
            Assert.Equal("Level_TR", owner.StructureName, true);
            Assert.Equal("TR.geom.ps2", owner.LevelSceneName, true);
            Assert.Equal("TR_Sky.geom.ps2", owner.SkySceneName, true);
            Assert.False(owner.IsNetworkVariant);
            var overlay = Assert.Single(
                overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal("TR.col.ps2", overlay.CompanionName, true);
            Assert.True(overlay.TriangleCount > 0);
            Assert.Equal(plain.TriangleCount + overlay.TriangleCount, overlaid.TriangleCount);

            var loosePath = Path.Combine(
                buildRoot, "DATAP", "levels", "TR", "TR.geom.ps2");
            var loose = Parse(parser, loosePath, false);
            var (archiveGlb, archiveTriangles) = ModelExportService.BuildGlbBytes(plain);
            var (looseGlb, looseTriangles) = ModelExportService.BuildGlbBytes(loose);
            Assert.Equal(looseTriangles, archiveTriangles);
            Assert.Equal(looseGlb, archiveGlb);

            var sky = backend.FindByPath("levels/TR_Sky/TR_Sky.geom.ps2");
            Assert.NotNull(sky);
            var skySource = new ArchiveAssetSource(backend, sky);
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                skySource,
                skySource.EntryName,
                ModelSourceKind.Ps2Geom,
                cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void DatapWadExposesExactlyThirtyManifestOwnedCollisionOverlays()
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
            var scenes = backend.Entries
                .Where(static entry => IsDirectLevelAsset(entry.FullName, SceneSuffix))
                .OrderBy(static entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var collisionEntries = backend.Entries
                .Where(static entry => IsDirectLevelAsset(entry.FullName, ".col.ps2"))
                .OrderBy(static entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(90, scenes.Length);
            Assert.Equal(90, collisionEntries.Length);

            var accepted = new List<(
                ArchiveAssetSource Source,
                Thug2Ps2LevelManifest.Resolved Composition,
                ColScene Collision)>();
            var rejected = new List<ArchiveAssetSource>();
            foreach (var scene in scenes)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var source = new ArchiveAssetSource(backend, scene);
                if (CollisionOverlayResolver.TryReadThug2Ps2Collision(
                        source,
                        source.EntryName,
                        TestContext.Current.CancellationToken,
                        out var composition,
                        out var companionName,
                        out var collision))
                {
                    Assert.NotNull(composition);
                    Assert.NotNull(collision);
                    Assert.Equal(
                        source.EntryName[..^SceneSuffix.Length] + ".col.ps2",
                        companionName,
                        true);
                    accepted.Add((source, composition, collision));
                }
                else
                {
                    rejected.Add(source);
                }
            }

            Assert.Equal(30, accepted.Count);
            Assert.Equal(60, rejected.Count);
            Assert.Equal(15, accepted.Count(static item => item.Composition.IsNetworkVariant));
            Assert.Equal(15, accepted.Count(static item => !item.Composition.IsNetworkVariant));
            Assert.All(rejected, source => Assert.False(
                CollisionOverlayResolver.HasSupportedCompanion(
                    source,
                    source.EntryName,
                    ModelSourceKind.Ps2Geom,
                    cancellationToken: TestContext.Current.CancellationToken)));

            long ownerObjects = 0;
            long ownerVertices = 0;
            long ownerDeclaredFaces = 0;
            long ownerLargeFaces = 0;
            long ownerSmallFaces = 0;
            long ownerLargeVertices = 0;
            long ownerSmallVertices = 0;
            long ownerBytes = 0;
            long ownerEmittedTriangles = 0;
            foreach (var item in accepted)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var scenePath = NormalizeArchivePath(item.Source.Entry.FullName);
                var collisionPath = scenePath[..^SceneSuffix.Length] + ".col.ps2";
                var collisionEntry = backend.FindByPath(collisionPath);
                Assert.NotNull(collisionEntry);
                var data = backend.ReadEntryBytes(collisionEntry);
                ownerBytes += data.Length;
                ownerObjects += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
                ownerVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
                ownerLargeFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
                ownerSmallFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
                ownerLargeVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20));
                ownerSmallVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24));
                ownerDeclaredFaces += item.Collision.TotalTriangles;
                ownerEmittedTriangles += CountEmittedTriangles(item.Collision);
            }

            Assert.Equal(25_531, ownerObjects);
            Assert.Equal(983_413, ownerVertices);
            Assert.Equal(837_417, ownerDeclaredFaces);
            Assert.Equal(162_505, ownerLargeFaces);
            Assert.Equal(674_912, ownerSmallFaces);
            Assert.Equal(24_488, ownerLargeVertices);
            Assert.Equal(958_925, ownerSmallVertices);
            Assert.Equal(21_473_824, ownerBytes);
            Assert.Equal(835_100, ownerEmittedTriangles);

            long allCollisionTriangles = 0;
            foreach (var entry in collisionEntries)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                allCollisionTriangles += CountEmittedTriangles(
                    ColFile.Parse(backend.ReadEntryBytes(entry)));
            }

            Assert.Equal(903_326, allCollisionTriangles);
            Assert.Equal(2_159_058, 1_323_958 + ownerEmittedTriangles);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    private static long CountEmittedTriangles(ColScene collision)
    {
        var document = new ModelDocument
        {
            Name = "collision-census",
            SourceKind = ModelSourceKind.Collision
        };
        CollisionGeometryWriter.PopulateCollision(
            document,
            collision,
            cancellationToken: TestContext.Current.CancellationToken);
        return document.TriangleCount;
    }

    private static void AssertNoMutationOnRejectedPopulate(
        ModelDocument document,
        string scenePath)
    {
        var source = new FileSystemAssetSource(scenePath);
        var before = (
            document.Materials.Count,
            document.Meshes.Count,
            document.Nodes.Count,
            document.NativeMetadata.Count,
            document.TriangleCount);
        Assert.False(CollisionOverlayResolver.TryPopulate(
            document,
            source,
            source.EntryName,
            ModelSourceKind.Ps2Geom,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, (
            document.Materials.Count,
            document.Meshes.Count,
            document.Nodes.Count,
            document.NativeMetadata.Count,
            document.TriangleCount));
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        ArchiveAssetSource source,
        bool includeCollisionOverlay)
    {
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(source.EntryName)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = includeCollisionOverlay,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        string path,
        bool includeCollisionOverlay)
    {
        var source = new FileSystemAssetSource(path);
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(path)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = includeCollisionOverlay,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private string? FindBuildRoot()
    {
        if (paths.SampleBuildsDir == null)
        {
            return null;
        }

        var buildRoot = Path.Combine(paths.SampleBuildsDir, Build);
        return Directory.Exists(buildRoot) ? buildRoot : null;
    }

    private string? FindLevelScene(string stem)
    {
        var buildRoot = FindBuildRoot();
        if (buildRoot == null)
        {
            return null;
        }

        var path = Path.Combine(
            buildRoot, "DATAP", "levels", stem, stem + SceneSuffix);
        return File.Exists(path) ? path : null;
    }

    private (string Levels, string Menu)? FindManifestPaths()
    {
        var buildRoot = FindBuildRoot();
        if (buildRoot == null)
        {
            return null;
        }

        var levels = Path.Combine(buildRoot, "DATAP", "scripts", "game", "levels.qb");
        var menu = Path.Combine(
            buildRoot,
            "DATAP",
            "scripts",
            "game",
            "menu",
            "gamemenu_levelselect.qb");
        return File.Exists(levels) && File.Exists(menu) ? (levels, menu) : null;
    }

    private static string[] FindFiles(string root, string suffix)
    {
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsDirectLevelAsset(string path, string suffix)
    {
        var parts = NormalizeArchivePath(path)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[1].Length > 0
               && parts[2].Length > suffix.Length
               && parts[2].EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchivePath(string path)
    {
        return path.Replace('\\', '/').Trim('/');
    }

    private static void CorruptFirstFaceIndex(byte[] data)
    {
        var layout = ReadLayout(data);
        for (var index = 0; index < layout.ObjectCount; index++)
        {
            var header = 32 + index * 64;
            var vertexCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(header + 6));
            var faceCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(header + 8));
            var small = data[header + 10] != 0;
            if (faceCount == 0 || vertexCount == 0 || (small && vertexCount > byte.MaxValue))
            {
                continue;
            }

            var face = checked(layout.FaceBase
                               + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(header + 12)));
            if (small)
            {
                data[face + 4] = (byte)vertexCount;
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(
                    data.AsSpan(face + 4), vertexCount);
            }

            return;
        }

        throw new InvalidDataException("Fixture has no face suitable for index corruption");
    }

    private static void CollapseEveryFace(byte[] data)
    {
        var layout = ReadLayout(data);
        for (var index = 0; index < layout.ObjectCount; index++)
        {
            var header = 32 + index * 64;
            var faceCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(header + 8));
            var small = data[header + 10] != 0;
            var stride = small ? 8 : 10;
            var faceStart = checked(layout.FaceBase
                                    + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(header + 12)));
            for (var faceIndex = 0; faceIndex < faceCount; faceIndex++)
            {
                var face = checked(faceStart + faceIndex * stride);
                data.AsSpan(face + 4, small ? 3 : 6).Clear();
            }
        }
    }

    private static (int ObjectCount, int FaceBase) ReadLayout(byte[] data)
    {
        var objects = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        var vertices = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var largeVertices = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20));
        var smallVertices = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24));
        var vertexBase = Align16(checked(32 + objects * 64));
        var intensityBase = checked(vertexBase + largeVertices * 12 + smallVertices * 6);
        return (objects, Align4(checked(intensityBase + vertices)));
    }

    private static int Align16(int value)
    {
        return checked((value + 15) & ~15);
    }

    private static int Align4(int value)
    {
        return checked((value + 3) & ~3);
    }

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static void WriteFile(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = Directory.CreateTempSubdirectory("nmt-thug2-ps2-col-").FullName;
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