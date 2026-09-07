using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThugPs2CollisionOverlayTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string SceneSuffix = ".geom.ps2";

    [Fact]
    public void ExactV9Layout_AcceptsCompleteMixedStoragePartition()
    {
        var data = CreatePartitionedCollision(9);
        var collision = ColFile.Parse(data);

        Assert.True(CollisionOverlayResolver.HasExactThugPs2V9CollisionLayout(
            data,
            collision,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ExactV9Layout_RejectsWrongVertexPoolsEvenWhenCombinedPartitionIsComplete()
    {
        var data = CreatePartitionedCollision(9);
        // Both pools are 36 bytes. Swapping their ranges preserves a complete,
        // non-overlapping combined partition, but assigns the float object to
        // fixed storage and the fixed object to float storage.
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(80), 36);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(144), 0);
        var collision = ColFile.Parse(data);

        Assert.False(CollisionOverlayResolver.HasExactThugPs2V9CollisionLayout(
            data,
            collision,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(144, 0)]  // fixed vertices alias the float range
    [InlineData(144, 37)] // misaligned fixed range crosses the declared pool end
    [InlineData(108, 0)]  // small face aliases the large face range
    [InlineData(108, 18)] // face starts in trailing data, outside the declared face pool
    [InlineData(152, 0)]  // second intensity range aliases the first
    [InlineData(152, 39)] // parser reads one trailing byte and silently truncates the rest
    public void ExactV9Layout_RejectsAliasedOutOfPoolOrTruncatedObjectRanges(
        int fieldOffset,
        int value)
    {
        var data = CreatePartitionedCollision(9);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(fieldOffset), value);
        // The generic reader deliberately accepts any individually in-file
        // geometry range and historically truncated intensity reads. The THUG
        // ownership gate must add the exact aggregate-storage contract.
        var collision = ColFile.Parse(data);

        Assert.False(CollisionOverlayResolver.HasExactThugPs2V9CollisionLayout(
            data,
            collision,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ExactV10Layout_AcceptsCompleteMixedStoragePartition()
    {
        var data = CreatePartitionedCollision(10);
        var collision = ColFile.Parse(data);

        Assert.True(CollisionOverlayResolver.HasExactV10CollisionLayout(
            data,
            collision,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]  // fixed vertices alias the float range
    [InlineData(42)] // aligned gap crosses the declared vertex-pool end
    public void ExactV10Layout_RejectsOverlappingOrGappedVertexPartitions(int offset)
    {
        var data = CreatePartitionedCollision(10);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(144), offset);
        var collision = ColFile.Parse(data);

        Assert.False(CollisionOverlayResolver.HasExactV10CollisionLayout(
            data,
            collision,
            TestContext.Current.CancellationToken));
    }

    [CorpusFact]
    public void Corpus_Skate5WadExposesExactlyThirtyEightManifestOwnedRawPreOverlays()
    {
        var wadPath = FindWadPath();
        Assert.SkipWhen(wadPath == null, "THUG PS2 SKATE5.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath!);
            Assert.NotNull(backend);
            var scenes = backend!.Entries
                .Where(static entry => IsDirectLevelScene(entry.FullName))
                .OrderBy(static entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.Equal(121, scenes.Length);

            var accepted = new List<(
                ArchiveAssetSource Source,
                ThugPs2LevelManifest.Resolved Composition,
                ColScene Collision)>();
            var rejected = new List<ArchiveAssetSource>();
            foreach (var scene in scenes)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var source = new ArchiveAssetSource(backend, scene);
                if (CollisionOverlayResolver.TryReadThugPs2Collision(
                        source,
                        source.EntryName,
                        TestContext.Current.CancellationToken,
                        out var composition,
                        out var companionName,
                        out var collision))
                {
                    Assert.NotNull(composition);
                    Assert.NotNull(companionName);
                    Assert.NotNull(collision);
                    Assert.Equal(9, collision!.Version);
                    accepted.Add((source, composition!, collision));
                }
                else
                {
                    rejected.Add(source);
                }
            }

            Assert.Equal(38, accepted.Count);
            Assert.Equal(83, rejected.Count);
            Assert.Equal(19, accepted.Count(static item =>
                item.Composition.IsNetworkVariant));
            Assert.All(accepted, item => Assert.True(
                CollisionOverlayResolver.HasSupportedCompanion(
                    item.Source,
                    item.Source.EntryName,
                    ModelSourceKind.Ps2Geom,
                    TestContext.Current.CancellationToken)));
            Assert.All(rejected, source => Assert.False(
                CollisionOverlayResolver.HasSupportedCompanion(
                    source,
                    source.EntryName,
                    ModelSourceKind.Ps2Geom,
                    TestContext.Current.CancellationToken)));

            long bytes = 0;
            long objects = 0;
            long vertices = 0;
            long largeFaces = 0;
            long smallFaces = 0;
            long largeVertices = 0;
            long smallVertices = 0;
            long emittedTriangles = 0;
            var skate5Root = Path.Combine(
                Path.GetDirectoryName(wadPath!)!, "SKATE5");
            foreach (var item in accepted)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var data = ThugPs2LevelManifest.ReadRawPackagedCollision(
                    item.Composition,
                    out var companionName,
                    TestContext.Current.CancellationToken);
                Assert.NotNull(data);
                Assert.NotNull(companionName);
                var owner = item.Composition.ManifestEntry.LevelName;
                var packageDirectory = owner + "col"
                                       + (item.Composition.IsNetworkVariant
                                           ? "_NET"
                                           : string.Empty);
                Assert.Equal(
                    $"pre/{packageDirectory}.pre::levels/{owner}/{owner}"
                    + (item.Composition.IsNetworkVariant ? "_net" : string.Empty)
                    + ".col.ps2",
                    NormalizeArchivePath(companionName!),
                    ignoreCase: true);
                var expandedPath = Path.Combine(
                    skate5Root,
                    "Pre",
                    packageDirectory,
                    "Levels",
                    owner,
                    owner + (item.Composition.IsNetworkVariant ? "_net" : string.Empty)
                    + ".col.ps2");
                Assert.True(File.Exists(expandedPath));
                Assert.Equal(File.ReadAllBytes(expandedPath), data);
                bytes += data!.Length;
                objects += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
                vertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
                largeFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
                smallFaces += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
                largeVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(20));
                smallVertices += BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24));
                emittedTriangles += CountEmittedTriangles(item.Collision);
            }

            Assert.Equal(21_665_226, bytes);
            Assert.Equal(36_215, objects);
            Assert.Equal(1_010_210, vertices);
            Assert.Equal(163_728, largeFaces);
            Assert.Equal(641_955, smallFaces);
            Assert.Equal(30_445, largeVertices);
            Assert.Equal(979_765, smallVertices);
            Assert.Equal(805_683, largeFaces + smallFaces);
            Assert.Equal(803_879, emittedTriangles);
            Assert.Equal(2_285_583, 1_481_704 + emittedTriangles);
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void Corpus_NjWadOverlayIsOptInComposedAndMetadataBound()
    {
        var wadPath = FindWadPath();
        Assert.SkipWhen(wadPath == null, "THUG PS2 SKATE5.WAD is not available");

        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath!);
            Assert.NotNull(backend);
            var entry = backend!.FindByPath("levels/NJ/NJ.geom.ps2");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry!);
            var parser = new MeshModelParser();
            var plain = Parse(parser, source, includeCollisionOverlay: false);
            var overlaid = Parse(parser, source, includeCollisionOverlay: true);

            var owner = Assert.Single(
                plain.NativeMetadata.OfType<ThugPs2LevelCompositionMetadata>());
            Assert.Equal("Level_NJ", owner.StructureName, ignoreCase: true);
            Assert.Equal("NJ.geom.ps2", owner.LevelSceneName, ignoreCase: true);
            Assert.Equal("NJ_Sky.geom.ps2", owner.SkySceneName, ignoreCase: true);
            Assert.False(owner.IsNetworkVariant);
            Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal(84_550, plain.TriangleCount);
            Assert.Equal(853, plain.Textures.Count);
            Assert.Equal(5_594, plain.Materials.Count(static material =>
                material.TextureIndex != null));

            var overlay = Assert.Single(
                overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal(
                "pre/njcol.pre::levels/nj/nj.col.ps2",
                NormalizeArchivePath(overlay.CompanionName),
                ignoreCase: true);
            Assert.Equal(1_700, overlay.ObjectCount);
            Assert.Equal(38_084, overlay.TriangleCount);
            Assert.Equal(122_634, overlaid.TriangleCount);

            var loosePath = Path.Combine(
                Path.GetDirectoryName(wadPath!)!,
                "SKATE5",
                "Levels",
                "NJ",
                "NJ.geom.ps2");
            Assert.True(File.Exists(loosePath));
            var looseOverlaid = Parse(
                parser, new FileSystemAssetSource(loosePath), includeCollisionOverlay: true);
            var (archiveGlb, archiveTriangles) = ModelExportService.BuildGlbBytes(overlaid);
            var (looseGlb, looseTriangles) = ModelExportService.BuildGlbBytes(looseOverlaid);
            Assert.Equal(looseTriangles, archiveTriangles);
            Assert.Equal(looseGlb, archiveGlb);

            var wrongOwner = Parse(parser, source, includeCollisionOverlay: false);
            wrongOwner.NativeMetadata.RemoveAll(
                static metadata => metadata is ThugPs2LevelCompositionMetadata);
            var before = (
                wrongOwner.Materials.Count,
                wrongOwner.Meshes.Count,
                wrongOwner.NativeMetadata.Count,
                wrongOwner.TriangleCount);
            Assert.False(CollisionOverlayResolver.TryPopulate(
                wrongOwner,
                source,
                source.EntryName,
                ModelSourceKind.Ps2Geom,
                TestContext.Current.CancellationToken));
            Assert.Equal(before, (
                wrongOwner.Materials.Count,
                wrongOwner.Meshes.Count,
                wrongOwner.NativeMetadata.Count,
                wrongOwner.TriangleCount));

            var sky = backend.FindByPath("levels/NJ_Sky/NJ_Sky.geom.ps2");
            Assert.NotNull(sky);
            var skySource = new ArchiveAssetSource(backend, sky!);
            Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
                skySource,
                skySource.EntryName,
                ModelSourceKind.Ps2Geom,
                TestContext.Current.CancellationToken));
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    [CorpusFact]
    public void Corpus_CanonicalSceneWithoutManifestCannotFallThroughToSameStemCollision()
    {
        var wadPath = FindWadPath();
        Assert.SkipWhen(wadPath == null, "THUG PS2 final build is not available");
        var skate5Root = Path.Combine(Path.GetDirectoryName(wadPath!)!, "SKATE5");
        var main = Path.Combine(skate5Root, "Levels", "NJ", "NJ.geom.ps2");
        var collision = Path.Combine(
            skate5Root, "Pre", "NJcol", "Levels", "NJ", "NJ.col.ps2");
        Assert.SkipWhen(!File.Exists(main) || !File.Exists(collision),
            "THUG PS2 NJ loose main/collision mirrors are not available");

        using var temp = new TempDirectory();
        var canonicalMain = Path.Combine(
            temp.Path, "SKATE5", "Levels", "NJ", "NJ.geom.ps2");
        var canonicalCollision = Path.Combine(
            temp.Path, "SKATE5", "Levels", "NJ", "NJ.col.ps2");
        CopyFile(main, canonicalMain);
        CopyFile(collision, canonicalCollision);
        var canonicalSource = new FileSystemAssetSource(canonicalMain);
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            canonicalSource,
            canonicalSource.EntryName,
            ModelSourceKind.Ps2Geom,
            TestContext.Current.CancellationToken));

        var customMain = Path.Combine(temp.Path, "custom", "NJ.geom.ps2");
        var customCollision = Path.Combine(temp.Path, "custom", "NJ.col.ps2");
        CopyFile(main, customMain);
        CopyFile(collision, customCollision);
        var customSource = new FileSystemAssetSource(customMain);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            customSource,
            customSource.EntryName,
            ModelSourceKind.Ps2Geom,
            TestContext.Current.CancellationToken));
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

    private static byte[] CreatePartitionedCollision(int version)
    {
        const int firstObject = 32;
        const int secondObject = firstObject + 64;
        const int vertexBase = 160;
        const int largeVertexBytes = 3 * 12;
        const int fixedVertexBytes = 6 * 6;
        const int intensityBase = vertexBase + largeVertexBytes + fixedVertexBytes;
        const int faceBase = 244;
        const int declaredFaceBytes = 10 + 8;
        // Keep ten trailing bytes so mutations can remain readable to ColFile
        // while proving that the strict gate rejects ranges outside the declared
        // pools rather than accepting anything merely inside the physical file.
        var data = new byte[faceBase + declaredFaceBytes + 10];
        BinaryPrimitives.WriteInt32LittleEndian(data, version);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 9);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 3);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24), 6);

        WriteObject(
            data,
            firstObject,
            checksum: 0x11111111,
            vertexCount: 3,
            faceCount: 1,
            smallFaces: false,
            fixedVertices: false,
            firstFaceOffset: 0,
            firstVertexOffset: 0,
            intensityOffset: 0,
            boundsMin: new Vector3(-1),
            boundsMax: new Vector3(2));
        WriteObject(
            data,
            secondObject,
            checksum: 0x22222222,
            vertexCount: 6,
            faceCount: 1,
            smallFaces: true,
            fixedVertices: true,
            firstFaceOffset: 10,
            firstVertexOffset: largeVertexBytes,
            intensityOffset: 3,
            boundsMin: new Vector3(10),
            boundsMax: new Vector3(20));

        WriteFloatVertex(data, vertexBase, 0, 0, 0);
        WriteFloatVertex(data, vertexBase + 12, 1, 0, 0);
        WriteFloatVertex(data, vertexBase + 24, 0, 1, 0);
        var fixedBase = vertexBase + largeVertexBytes;
        WriteFixedVertex(data, fixedBase, 0, 0, 0);
        WriteFixedVertex(data, fixedBase + 6, 16, 0, 0);
        WriteFixedVertex(data, fixedBase + 12, 0, 16, 0);
        WriteFixedVertex(data, fixedBase + 18, 16, 16, 0);
        WriteFixedVertex(data, fixedBase + 24, 0, 0, 16);
        WriteFixedVertex(data, fixedBase + 30, 16, 0, 16);
        data.AsSpan(intensityBase, 9).Fill(0xFF);

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceBase + 4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceBase + 6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceBase + 8), 2);
        data[faceBase + 14] = 0;
        data[faceBase + 15] = 1;
        data[faceBase + 16] = 2;
        return data;

        static void WriteObject(
            byte[] bytes,
            int offset,
            uint checksum,
            ushort vertexCount,
            ushort faceCount,
            bool smallFaces,
            bool fixedVertices,
            int firstFaceOffset,
            int firstVertexOffset,
            int intensityOffset,
            Vector3 boundsMin,
            Vector3 boundsMax)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), checksum);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 6), vertexCount);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 8), faceCount);
            bytes[offset + 10] = smallFaces ? (byte)1 : (byte)0;
            bytes[offset + 11] = fixedVertices ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 12), firstFaceOffset);
            WriteVector3(bytes, offset + 16, boundsMin);
            WriteVector3(bytes, offset + 32, boundsMax);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 48), firstVertexOffset);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 56), intensityOffset);
        }

        static void WriteVector3(byte[] bytes, int offset, Vector3 value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8), value.Z);
        }

        static void WriteFloatVertex(byte[] bytes, int offset, float x, float y, float z)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), x);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4), y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8), z);
        }

        static void WriteFixedVertex(byte[] bytes, int offset, ushort x, ushort y, ushort z)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), x);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 2), y);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 4), z);
        }
    }

    private static ModelDocument Parse(
        MeshModelParser parser,
        ArchiveAssetSource source,
        bool includeCollisionOverlay) =>
        parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(source.EntryName)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = includeCollisionOverlay,
            CancellationToken = TestContext.Current.CancellationToken
        });

    private static ModelDocument Parse(
        MeshModelParser parser,
        FileSystemAssetSource source,
        bool includeCollisionOverlay) =>
        parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileName(source.EntryName)[..^SceneSuffix.Length],
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = includeCollisionOverlay,
            CancellationToken = TestContext.Current.CancellationToken
        });

    private string? FindWadPath()
    {
        if (paths.SampleBuildsDir == null)
            return null;
        var path = Path.Combine(paths.SampleBuildsDir, Build, "SKATE5.WAD");
        return File.Exists(path) ? path : null;
    }

    private static bool IsDirectLevelScene(string value)
    {
        var parts = NormalizeArchivePath(value)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[2].EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchivePath(string value) =>
        value.Replace('\\', '/').Trim('/');

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = Directory.CreateTempSubdirectory("nmt-thug-ps2-col-").FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}
