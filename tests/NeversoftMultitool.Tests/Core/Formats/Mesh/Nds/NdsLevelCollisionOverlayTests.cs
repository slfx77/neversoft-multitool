using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLevelCollisionOverlayTests(TestPaths paths)
{
    private const string LevelName = "Level_Rio_Visual";
    private const string GeometryName = "1fe16a93.75f3581d.geometry.bin";
    private const string CollisionName = "Level_Rio_Collision.lwc";
    private static readonly uint LevelId = NdsSetNames.Hash(LevelName);

    private static readonly (string Build, string Rom, string Gob)[] Carts =
    [
        ("Tony Hawk's American Sk8land (2005-11-15, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds", "vvobj/generated/gob/main.gob"),
        ("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)",
            "Tony Hawk's Downhill Jam (USA).nds", "vvobj/generated/gob/main.gob"),
        ("Tony Hawk's Proving Ground (2007-10-15, DS - Final)",
            "Tony Hawk's Proving Ground (USA).nds", "gob/mainUS.gob")
    ];

    [Fact]
    public void ExactRecoveredOwner_AddsTranslucentOverlayAndSourceMetadata()
    {
        using var container = TestGob.Create(CreateCollisionWorld());
        var document = CreateLevelDocument();

        Assert.True(CollisionOverlayResolver.HasSupportedNdsLevelCompanion(
            container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(CollisionOverlayResolver.TryPopulateNdsLevel(
            document, container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(2, document.TriangleCount);
        var material = Assert.Single(document.Materials,
            static material => material.Name.StartsWith(
                "collision_overlay_", StringComparison.Ordinal));
        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
        Assert.True(material.DoubleSided);
        Assert.True(material.Unlit);
        Assert.InRange(material.BaseColor.W, 0.3f, 0.5f);

        var common = Assert.Single(
            document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(CollisionName, common.CompanionName);
        Assert.Equal(1, common.ObjectCount);
        Assert.Equal(1, common.TriangleCount);
        var native = Assert.Single(
            document.NativeMetadata.OfType<NdsCollisionOverlayRenderMetadata>());
        Assert.Equal((1, 3, 1, 0),
            (native.Version, native.VertexCount, native.FaceCount, native.EdgeCount));

        var populated = Fingerprint(document);
        Assert.False(CollisionOverlayResolver.TryPopulateNdsLevel(
            document, container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(populated, Fingerprint(document));
    }

    [Fact]
    public void StandaloneWriterRemainsOpaqueAndKeepsSourceAuthoredDegenerates()
    {
        Assert.True(NdsCollisionFile.TryParse(
            CreateCollisionWorld(includeDegenerateFace: true), out var collision));

        var standalone = new ModelDocument
        {
            Name = "collision",
            SourceKind = ModelSourceKind.NdsCollision
        };
        NdsCollisionWriter.Populate(standalone, collision);
        Assert.Equal(2, standalone.TriangleCount);
        var standaloneMaterial = Assert.Single(standalone.Materials);
        Assert.Equal("surface_0005", standaloneMaterial.Name);
        Assert.Equal(ModelAlphaMode.Opaque, standaloneMaterial.AlphaMode);

        var overlay = new ModelDocument
        {
            Name = "level",
            SourceKind = ModelSourceKind.NdsLevel
        };
        Assert.Equal(1, NdsCollisionWriter.PopulateOverlay(overlay, collision, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, overlay.TriangleCount);
        Assert.All(overlay.Materials, static material =>
        {
            Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
            Assert.True(material.DoubleSided);
            Assert.True(material.Unlit);
        });
    }

    [Fact]
    public void OverlayDeltaDoesNotTrustAStaleCachedTriangleCount()
    {
        using var container = TestGob.Create(CreateCollisionWorld());
        var document = CreateLevelDocument();
        document.TriangleCount = 10_000;

        Assert.True(CollisionOverlayResolver.TryPopulateNdsLevel(
            document, container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(
            1,
            Assert.Single(document.NativeMetadata
                .OfType<CollisionOverlayRenderMetadata>()).TriangleCount);
    }

    [Fact]
    public void MissingAmbiguousMalformedOrUnprovenCompanionLeavesEveryListUntouched()
    {
        var cases = new List<(TestGob Container, NdsModelNames Names)>
        {
            (TestGob.Create(null), Names()),
            (TestGob.Create(CreateCollisionWorld(), true), Names()),
            (TestGob.Create("not an LWC"u8.ToArray()), Names()),
            (TestGob.Create(CreateCollisionWorld(true)), Names()),
            (TestGob.Create(CreateCollisionWorld(), collisionName: "level_Rio_Collision.lwc"), Names()),
            (TestGob.Create(CreateCollisionWorld(), collisionCrc: 0x12345678), Names()),
            (TestGob.Create(CreateCollisionWorld(), geometryCrc: 0x12345678), Names()),
            (TestGob.Create(CreateCollisionWorld(), collisionDirectory: "remote"), Names()),
            (TestGob.Create(CreateCollisionWorld()), NdsModelNames.Empty),
            (TestGob.Create(CreateCollisionWorld()), Names("Level_RIO_Visual"))
        };

        try
        {
            foreach (var (container, naming) in cases)
            {
                var document = CreateLevelDocument();
                var before = Fingerprint(document);

                Assert.False(CollisionOverlayResolver.HasSupportedNdsLevelCompanion(
                    container, container.GeometryEntry, LevelId, naming, cancellationToken: TestContext.Current.CancellationToken));
                Assert.False(CollisionOverlayResolver.TryPopulateNdsLevel(
                    document, container, container.GeometryEntry, LevelId, naming, cancellationToken: TestContext.Current.CancellationToken));
                Assert.Equal(before, Fingerprint(document));
            }
        }
        finally
        {
            foreach (var (container, _) in cases)
            {
                container.Dispose();
            }
        }
    }

    [Fact]
    public void ExactCompanionCannotAttachToAnythingButAnNdsLevelDocument()
    {
        using var container = TestGob.Create(CreateCollisionWorld());
        var document = CreateLevelDocument(ModelSourceKind.NdsModel);
        var before = Fingerprint(document);

        Assert.False(CollisionOverlayResolver.TryPopulateNdsLevel(
            document, container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, Fingerprint(document));
    }

    [Fact]
    public void ExactCompanionCannotAttachToADifferentCompositedLevel()
    {
        using var container = TestGob.Create(CreateCollisionWorld());
        var document = CreateLevelDocument(
            ownerSetId: NdsSetNames.Hash("Level_Warehouse_Visual"));
        var before = Fingerprint(document);

        Assert.False(CollisionOverlayResolver.TryPopulateNdsLevel(
            document, container, container.GeometryEntry, LevelId, Names(), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, Fingerprint(document));
    }

    [Fact]
    public void CancellationPropagatesAndLeavesTheLevelDocumentUntouched()
    {
        using var container = TestGob.Create(CreateCollisionWorld());
        var document = CreateLevelDocument();
        var before = Fingerprint(document);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            CollisionOverlayResolver.HasSupportedNdsLevelCompanion(
                container,
                container.GeometryEntry,
                LevelId,
                Names(),
                cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            CollisionOverlayResolver.TryPopulateNdsLevel(
                document,
                container,
                container.GeometryEntry,
                LevelId,
                Names(),
                cancelled.Token));
        Assert.Equal(before, Fingerprint(document));
    }

    [CorpusFact]
    public void RealCarts_AllTwentyThreeNamedLevelsHaveExactAlignedRenderableCompanions()
    {
        var levels = 0;
        var faces = 0;
        var repeatedIndexFaces = 0;
        var degenerateFaces = 0;
        var emittedTriangles = 0;
        var edges = 0;
        var volumeFaces = 0;
        var versions = new HashSet<int>();

        foreach (var (build, rom, gobPath) in Carts)
        {
            var romPath = paths.FindSampleFile(build, rom);
            Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");

            var root = ArchiveAssetBackend.TryOpen(romPath);
            Assert.NotNull(root);
            ArchiveAssetBackend? gob = null;
            try
            {
                var gobEntry = root.FindByPath(gobPath);
                Assert.NotNull(gobEntry);
                gob = root.TryOpenNested(gobEntry);
                Assert.NotNull(gob);

                var container = gob.FileSystem;
                var naming = NdsModelNaming.For(container);
                var cancellationToken = TestContext.Current.CancellationToken;
                var sets = NdsLevelComposer.GroupSets(container, cancellationToken);
                var textures = NdsTextureLookup.Build(container, cancellationToken);
                foreach (var (idA, levelName) in naming.Sets
                             .Where(static pair => NdsSetNames.IsLevel(pair.Value))
                             .OrderBy(static pair => pair.Value, StringComparer.Ordinal))
                {
                    Assert.True(sets.TryGetValue(idA, out var members), levelName);
                    var selected = members.OrderBy(static member => member.IdB).First().Entry;
                    var source = new ArchiveAssetSource(gob, selected);
                    var expectedCompanion = NdsSetNames.CollisionNameFor(levelName);
                    Assert.NotNull(expectedCompanion);

                    // This is the exact hook used by the Levels tab's synthetic row.
                    Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
                            source,
                            NdsSetNames.DisplayName(levelName),
                            ModelSourceKind.NdsLevel,
                            cancellationToken: cancellationToken),
                        levelName);

                    var collisionEntry = container.FindByPath(expectedCompanion);
                    Assert.NotNull(collisionEntry);
                    Assert.Equal(
                        @".\" + expectedCompanion,
                        GobNames.TryResolve(collisionEntry.Crc));
                    Assert.True(NdsCollisionFile.TryParse(
                        container.ReadEntry(collisionEntry), out var collision));

                    var composed = NdsLevelComposer.Compose(
                        container,
                        idA,
                        NdsSetNames.ToStem(NdsSetNames.DisplayName(levelName)),
                        textures,
                        naming,
                        false,
                        cancellationToken);
                    Assert.NotNull(composed);
                    var document = composed.Document;
                    Assert.Equal(
                        idA,
                        Assert.Single(document.NativeMetadata
                            .OfType<NdsLevelCompositionMetadata>()).SetId);
                    Assert.Empty(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());

                    AssertCoordinateOverlap(document, collision, levelName);

                    var beforeMaterials = document.Materials.Count;
                    Assert.True(CollisionOverlayResolver.TryPopulate(
                            document,
                            source,
                            NdsSetNames.DisplayName(levelName),
                            ModelSourceKind.NdsLevel,
                            cancellationToken: cancellationToken),
                        levelName);
                    var metadata = Assert.Single(
                        document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
                    Assert.Equal(expectedCompanion, metadata.CompanionName);
                    Assert.True(metadata.TriangleCount > 0);
                    Assert.All(document.Materials.Skip(beforeMaterials), static material =>
                    {
                        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
                        Assert.True(material.DoubleSided);
                        Assert.True(material.Unlit);
                    });

                    levels++;
                    faces += collision.Faces.Count;
                    edges += collision.Edges.Count;
                    volumeFaces += collision.Faces.Count(static face => face.IsVolume);
                    versions.Add(collision.Version);
                    foreach (var face in collision.Faces)
                    {
                        if (face.V0 == face.V1 || face.V1 == face.V2 || face.V0 == face.V2)
                        {
                            repeatedIndexFaces++;
                        }

                        if (ModelDocumentGeometryAdapter.IsDegenerate(
                                ToGltf(collision.Vertices[face.V0]),
                                ToGltf(collision.Vertices[face.V1]),
                                ToGltf(collision.Vertices[face.V2])))
                        {
                            degenerateFaces++;
                        }
                    }

                    emittedTriangles += metadata.TriangleCount;
                }
            }
            finally
            {
                gob?.FileSystem.Dispose();
                root.FileSystem.Dispose();
            }
        }

        Assert.Equal(23, levels);
        Assert.Equal(138_507, faces);
        Assert.Equal(21_177, edges);
        Assert.Equal(4_194, volumeFaces);
        Assert.Equal(151, repeatedIndexFaces);
        Assert.Equal(421, degenerateFaces);
        Assert.Equal(faces - degenerateFaces, emittedTriangles);
        Assert.Equal([1, 3, 4], versions.Order());
    }

    private static void AssertCoordinateOverlap(
        ModelDocument document,
        NdsCollisionFile collision,
        string levelName)
    {
        var render = document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices)
            .Select(static vertex => vertex.Position)
            .ToArray();
        Assert.NotEmpty(render);
        var collisionPositions = collision.Vertices.Select(ToGltf).ToArray();
        Assert.NotEmpty(collisionPositions);

        var renderMin = render.Aggregate(Vector3.Min);
        var renderMax = render.Aggregate(Vector3.Max);
        var collisionMin = collisionPositions.Aggregate(Vector3.Min);
        var collisionMax = collisionPositions.Aggregate(Vector3.Max);
        Assert.True(Overlaps(renderMin.X, renderMax.X, collisionMin.X, collisionMax.X),
            $"{levelName}: X boxes do not overlap");
        Assert.True(Overlaps(renderMin.Y, renderMax.Y, collisionMin.Y, collisionMax.Y),
            $"{levelName}: Y boxes do not overlap");
        Assert.True(Overlaps(renderMin.Z, renderMax.Z, collisionMin.Z, collisionMax.Z),
            $"{levelName}: Z boxes do not overlap");

        // One collision vertex must lie in the render world's box on every axis,
        // with a one-unit tolerance for authored hulls sitting just outside a wall.
        Assert.Contains(collisionPositions, position =>
            position.X >= renderMin.X - 1f && position.X <= renderMax.X + 1f
                                           && position.Y >= renderMin.Y - 1f && position.Y <= renderMax.Y + 1f
                                           && position.Z >= renderMin.Z - 1f && position.Z <= renderMax.Z + 1f);
    }

    private static bool Overlaps(float aMin, float aMax, float bMin, float bMax)
    {
        return aMin <= bMax && bMin <= aMax;
    }

    private static Vector3 ToGltf(Vector3 value)
    {
        return new Vector3(value.X, value.Z, -value.Y);
    }

    private static NdsModelNames Names(string levelName = LevelName)
    {
        return new NdsModelNames(
            new Dictionary<uint, string> { [LevelId] = levelName },
            new Dictionary<(uint, uint), string>(),
            new Dictionary<(uint, uint), uint>());
    }

    private static ModelDocument CreateLevelDocument(
        ModelSourceKind sourceKind = ModelSourceKind.NdsLevel,
        uint? ownerSetId = null)
    {
        var document = new ModelDocument
        {
            Name = "Level_Rio",
            SourceKind = sourceKind
        };
        document.NativeMetadata.Add(new NdsLevelCompositionMetadata(
            ownerSetId ?? LevelId));
        document.Materials.Add(new RenderMaterial { Name = "level" });
        var mesh = new ModelMesh { Name = "level__main" };
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        ModelDocumentGeometryAdapter.AddTriangle(
            vertices,
            indices,
            new ModelVertex(Vector3.Zero, Vector3.UnitY, Vector4.One, Vector2.Zero),
            new ModelVertex(Vector3.UnitX, Vector3.UnitY, Vector4.One, Vector2.Zero),
            new ModelVertex(Vector3.UnitZ, Vector3.UnitY, Vector4.One, Vector2.Zero));
        ModelDocumentGeometryAdapter.AddPrimitive(mesh, "level", 0, vertices, indices);
        ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return document;
    }

    private static string Fingerprint(ModelDocument document)
    {
        return string.Join('|',
            document.Materials.Count,
            document.Meshes.Count,
            document.Nodes.Count,
            document.Scenes.Count,
            document.NativeMetadata.Count,
            document.TriangleCount,
            string.Join(',', document.Materials.Select(static material => material.Name)),
            string.Join(',', document.Meshes.Select(static mesh => mesh.Name)),
            string.Join(',', document.Nodes.Select(static node => node.Name)),
            string.Join(',', document.Scenes.SelectMany(static scene => scene.RootNodeIndices)));
    }

    private static byte[] CreateCollisionWorld(
        bool degenerate = false,
        bool includeDegenerateFace = false)
    {
        const int vertexOffset = 0x1C;
        const int vertexCount = 3;
        const int faceOffset = 0x30;
        var faceCount = includeDegenerateFace ? 2 : 1;
        var edgeOffset = (faceOffset + faceCount * 10 + 3) & ~3;
        var data = new byte[edgeOffset];
        "LWC"u8.CopyTo(data);
        data[3] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), vertexCount);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), vertexOffset);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), faceCount);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), faceOffset);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24), edgeOffset);

        WriteVertex(data, vertexOffset, 0, 0, 0);
        WriteVertex(data, vertexOffset + 6, 32, 0, 0);
        WriteVertex(data, vertexOffset + 12, 0, (short)(degenerate ? 0 : 32), 0);
        WriteFace(data, faceOffset, 0, 1, (ushort)(degenerate ? 1 : 2));
        if (includeDegenerateFace)
        {
            WriteFace(data, faceOffset + 10, 0, 1, 1);
        }

        return data;

        static void WriteVertex(byte[] bytes, int offset, short x, short y, short z)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), x);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 2), y);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset + 4), z);
        }

        static void WriteFace(byte[] bytes, int offset, ushort v0, ushort v1, ushort v2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), v0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 2), v1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 4), v2);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 6), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 8), 5);
        }
    }

    private sealed class TestGob : IArchiveFileSystem
    {
        private readonly Dictionary<ArchiveEntry, byte[]> _data = [];
        private readonly List<ArchiveEntry> _entries = [];

        private TestGob()
        {
            GeometryEntry = null!;
        }

        public ArchiveEntry GeometryEntry { get; private set; }
        public string DisplayPath => "memory::nds-collision-overlay";
        public string ContainerPath => "memory";
        public ArchiveAssetType Type => ArchiveAssetType.Gob;
        public int NestingDepth => 1;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries => _entries;

        public byte[] ReadEntry(ArchiveEntry entry)
        {
            return _data[entry];
        }

        public ArchiveEntry? FindByPath(string relativePath)
        {
            return _entries.FirstOrDefault(entry => string.Equals(
                entry.FullName,
                relativePath.Replace('\\', '/').TrimStart('/'),
                StringComparison.OrdinalIgnoreCase));
        }

        public ArchiveEntry? FindByName(string basename)
        {
            var matches = FindAllByName(basename);
            return matches.Count == 0 ? null : matches[0];
        }

        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
        {
            return _entries.Where(entry => string.Equals(
                    Path.GetFileName(entry.Name), basename, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry)
        {
            return null;
        }

        public void Dispose()
        {
        }

        public static TestGob Create(
            byte[]? collision,
            bool duplicateCollision = false,
            string collisionName = CollisionName,
            uint? collisionCrc = null,
            uint? geometryCrc = null,
            string collisionDirectory = "")
        {
            var container = new TestGob();
            container.GeometryEntry = container.Add(
                GeometryName,
                [0],
                geometryCrc ?? GobNames.Hash(@".\" + GeometryName));
            if (collision != null)
            {
                container.Add(
                    collisionName,
                    collision,
                    collisionCrc ?? GobNames.Hash(@".\" + CollisionName),
                    collisionDirectory);
                if (duplicateCollision)
                {
                    container.Add(
                        collisionName,
                        collision,
                        collisionCrc ?? GobNames.Hash(@".\" + CollisionName),
                        collisionDirectory);
                }
            }

            return container;
        }

        private ArchiveEntry Add(string name, byte[] data, uint crc, string directory = "")
        {
            var entry = new ArchiveEntry
            {
                Name = name,
                Directory = directory,
                Size = data.Length,
                Crc = crc
            };
            _entries.Add(entry);
            _data.Add(entry, data);
            return entry;
        }
    }
}