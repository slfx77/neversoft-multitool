using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLevelSkyCompositionTests(TestPaths paths)
{
    private const string MainName = "Level_Rio_Visual";
    private const string SkyName = "Level_Rio_Sky_Visual";
    private static readonly uint MainId = NdsSetNames.Hash(MainName);
    private static readonly uint SkyId = NdsSetNames.Hash(SkyName);
    private static readonly uint[] MainPieceIds = [0x75F3581D, 0x7614B27F];
    private static readonly uint[] SkyPieceIds = [0x1CC1EA9F, 0x6BC6DA09, 0x85C8BB25];

    [Fact]
    public void ExactRecoveredSkyComposesBeforeMainAndTagsEverySkyPrimitive()
    {
        using var container = CreateContainer(true, null);
        var result = NdsLevelComposer.Compose(container, MainId, "Level_Rio", NdsTextureLookup.Build(container, cancellationToken: TestContext.Current.CancellationToken), Names(true), false, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(2, result.Pieces);
        Assert.Equal(3, result.SkyPieces);
        Assert.Equal(5, result.Document.TriangleCount);
        Assert.Equal(
            [
                "sky__1cc1ea9f_mesh_000",
                "sky__6bc6da09_mesh_000",
                "sky__85c8bb25_mesh_000",
                "level__75f3581d_mesh_000",
                "level__7614b27f_mesh_000"
            ],
            result.Document.Meshes.Select(static mesh => mesh.Name));

        var skyPrimitives = result.Document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives)
            .ToArray();
        Assert.Equal(3, skyPrimitives.Length);
        Assert.All(skyPrimitives, static primitive =>
            Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
        Assert.All(result.Document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                .SelectMany(static mesh => mesh.Primitives),
            static primitive =>
                Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
        Assert.All(result.Document.Materials, static material =>
            Assert.True(material.Name.StartsWith("sky__", StringComparison.Ordinal)
                        || material.Name.StartsWith("level__", StringComparison.Ordinal)));
    }

    [Fact]
    public void TextureCatalogAndCompositionHonorCancellation()
    {
        using var container = CreateContainer(true, null);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            NdsTextureLookup.Build(container, cancelled.Token));

        var textures = NdsTextureLookup.Build(container, TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => NdsLevelComposer.Compose(
            container,
            MainId,
            "cancelled",
            textures,
            Names(true),
            false,
            cancelled.Token));
    }

    [Fact]
    public void ResolverRejectsARecoveredLevelNameStoredUnderTheWrongOwnerId()
    {
        var names = new Dictionary<uint, string>
        {
            [0x12345678] = MainName,
            [SkyId] = SkyName
        };

        Assert.Null(NdsLevelComposer.ResolveSkySetId(
            0x12345678, names, new HashSet<uint> { SkyId }));
    }

    [Fact]
    public void MissingAmbiguousOrMalformedOptionalSkyFallsBackToTheSameMain()
    {
        var results = new List<NdsCompositeResult>();

        using (var missingSet = CreateContainer(false, null))
        {
            results.Add(NdsLevelComposer.Compose(missingSet, MainId, "missing-set", NdsTextureLookup.Build(missingSet, cancellationToken: TestContext.Current.CancellationToken), Names(true), false, TestContext.Current.CancellationToken)!);
        }

        using (var missingName = CreateContainer(true, null))
        {
            results.Add(NdsLevelComposer.Compose(missingName, MainId, "missing-name", NdsTextureLookup.Build(missingName, cancellationToken: TestContext.Current.CancellationToken), Names(false), false, TestContext.Current.CancellationToken)!);
        }

        using (var ambiguousName = CreateContainer(true, null))
        {
            results.Add(NdsLevelComposer.Compose(ambiguousName, MainId, "ambiguous-name", NdsTextureLookup.Build(ambiguousName, cancellationToken: TestContext.Current.CancellationToken), Names(true, true), false, TestContext.Current.CancellationToken)!);
        }

        // The first sky piece validates, the second is malformed, and the third is
        // valid. The optional set must be all-or-nothing rather than partly drawn.
        using (var malformed = CreateContainer(true, 1))
        {
            results.Add(NdsLevelComposer.Compose(malformed, MainId, "malformed", NdsTextureLookup.Build(malformed, cancellationToken: TestContext.Current.CancellationToken), Names(true), false, TestContext.Current.CancellationToken)!);
        }

        // This one passes the strict file/display-list parse. Its middle piece is
        // geometrically empty, so the writer notices only after the first piece
        // has mutated a document; fallback must discard that partial sky too.
        using (var nonRenderable = CreateContainer(
                   true, null, 1))
        {
            results.Add(NdsLevelComposer.Compose(nonRenderable, MainId, "non-renderable", NdsTextureLookup.Build(nonRenderable, cancellationToken: TestContext.Current.CancellationToken), Names(true), false, TestContext.Current.CancellationToken)!);
        }

        Assert.All(results, static result =>
        {
            Assert.NotNull(result);
            Assert.Equal(0, result.SkyPieces);
            Assert.Equal(2, result.Pieces);
            Assert.Equal(2, result.Document.TriangleCount);
            Assert.All(result.Document.Meshes, static mesh =>
                Assert.StartsWith("level__", mesh.Name, StringComparison.Ordinal));
            Assert.Empty(result.Document.Meshes
                .SelectMany(static mesh => mesh.Primitives)
                .SelectMany(static primitive => primitive.NativeMetadata)
                .OfType<PsxSkyRenderMetadata>());
        });
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's American Sk8land (2005-11-15, DS - Final)",
        "Tony Hawk's American Sk8land (USA).nds", "vvobj/generated/gob/main.gob",
        8, 7, 7, 426, 196)]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)",
        "Tony Hawk's Downhill Jam (USA).nds", "vvobj/generated/gob/main.gob",
        7, 6, 19, 992, 500)]
    [InlineData("Tony Hawk's Proving Ground (2007-10-15, DS - Final)",
        "Tony Hawk's Proving Ground (USA).nds", "gob/mainUS.gob",
        8, 7, 19, 1024, 500)]
    public void RealCart_ExactNamedSkyCensusAndComposition(
        string build,
        string rom,
        string gobPath,
        int expectedLevels,
        int expectedSkies,
        int expectedSkyPieces,
        int expectedSkyVertices,
        int expectedSkyTriangles)
    {
        var romPath = paths.FindSampleFile(build, rom);
        Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");

        using var cart = ArchiveFileSystem.TryOpen(romPath);
        Assert.NotNull(cart);
        using var container = cart.TryOpenNested(cart.FindByPath(gobPath)!);
        Assert.NotNull(container);

        var naming = NdsModelNaming.For(container);
        var sets = NdsLevelComposer.GroupSets(container);
        var textures = NdsTextureLookup.Build(container);
        var levels = naming.Sets
            .Where(static pair => NdsSetNames.IsLevel(pair.Value))
            .OrderBy(static pair => pair.Value, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedLevels, levels.Length);

        var skies = 0;
        var skyPieces = 0;
        var skyVertices = 0;
        var sourceSkyTriangles = 0;
        var renderedSkyTriangles = 0;
        var noSky = new List<string>();
        var sawSkyTexture = false;
        var sawMainTexture = false;
        foreach (var (levelId, levelName) in levels)
        {
            var composed = NdsLevelComposer.Compose(
                container, levelId, NdsSetNames.DisplayName(levelName),
                textures, naming, false);
            Assert.NotNull(composed);

            var skyId = NdsLevelComposer.ResolveSkySetId(levelId, naming.Sets, sets.Keys);
            if (!skyId.HasValue)
            {
                noSky.Add(levelName);
                Assert.Equal(0, composed.SkyPieces);
                Assert.DoesNotContain(composed.Document.Meshes, static mesh =>
                    mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
                continue;
            }

            skies++;
            var members = sets[skyId.Value];
            Assert.Equal(members.Count, composed.SkyPieces);
            skyPieces += composed.SkyPieces;

            foreach (var (_, entry) in members)
            {
                var data = container.ReadEntry(entry);
                Assert.True(NdsGeometryFile.TryParseValidated(data, out var geometry));
                var groups = NdsGxInterpreter.Run(data, geometry);
                skyVertices += groups.Sum(static group => group.Vertices.Count);
                sourceSkyTriangles += groups.Sum(static group => group.Indices.Count / 3);
            }

            var skyMeshes = composed.Document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                .ToArray();
            var mainMeshes = composed.Document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(skyMeshes);
            Assert.NotEmpty(mainMeshes);
            var meshNames = composed.Document.Meshes.Select(static mesh => mesh.Name).ToArray();
            Assert.True(
                Array.FindLastIndex(meshNames,
                    static name => name.StartsWith("sky__", StringComparison.Ordinal))
                < Array.FindIndex(meshNames,
                    static name => name.StartsWith("level__", StringComparison.Ordinal)));

            var skyPrimitives = skyMeshes.SelectMany(static mesh => mesh.Primitives).ToArray();
            Assert.All(skyPrimitives, static primitive =>
                Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            Assert.All(mainMeshes.SelectMany(static mesh => mesh.Primitives), static primitive =>
                Assert.Empty(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
            renderedSkyTriangles += skyPrimitives.Sum(static primitive => primitive.TriangleCount);

            Assert.All(composed.Document.Materials, static material =>
                Assert.True(material.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || material.Name.StartsWith("level__", StringComparison.Ordinal)));
            Assert.All(composed.Document.Textures, static texture =>
                Assert.True(texture.Name.StartsWith("sky__", StringComparison.Ordinal)
                            || texture.Name.StartsWith("level__", StringComparison.Ordinal)));
            sawSkyTexture |= composed.Document.Textures.Any(static texture =>
                texture.Name.StartsWith("sky__", StringComparison.Ordinal));
            sawMainTexture |= composed.Document.Textures.Any(static texture =>
                texture.Name.StartsWith("level__", StringComparison.Ordinal));
        }

        Assert.Equal(expectedSkies, skies);
        Assert.Equal(expectedSkyPieces, skyPieces);
        Assert.Equal(expectedSkyVertices, skyVertices);
        Assert.Equal(expectedSkyTriangles, sourceSkyTriangles);
        Assert.Equal(expectedSkyTriangles, renderedSkyTriangles);
        Assert.Equal(["Frontend_Visual"], noSky);
        Assert.True(sawSkyTexture);
        Assert.True(sawMainTexture);
    }

    private static NdsModelNames Names(bool includeSky, bool ambiguousSkyName = false)
    {
        var sets = new Dictionary<uint, string>
        {
            [MainId] = MainName
        };
        if (includeSky)
        {
            sets[SkyId] = SkyName;
        }

        if (ambiguousSkyName)
        {
            sets[0x12345678] = SkyName;
        }

        return new NdsModelNames(
            sets,
            new Dictionary<(uint, uint), string>(),
            new Dictionary<(uint, uint), uint>());
    }

    private static MemoryArchiveFileSystem CreateContainer(
        bool includeSky,
        int? malformedSkyIndex,
        int? nonRenderableSkyIndex = null)
    {
        var container = new MemoryArchiveFileSystem();
        var geometry = BuildTriangleGeometry();
        var nonRenderableGeometry = BuildTriangleGeometry(true);
        foreach (var idB in MainPieceIds)
        {
            container.AddGeometry(MainId, idB, geometry);
        }

        if (includeSky)
        {
            for (var index = 0; index < SkyPieceIds.Length; index++)
            {
                byte[] skyGeometry = index switch
                {
                    _ when index == malformedSkyIndex => [0x04],
                    _ when index == nonRenderableSkyIndex => nonRenderableGeometry,
                    _ => geometry
                };
                container.AddGeometry(SkyId, SkyPieceIds[index], skyGeometry);
            }
        }

        return container;
    }

    private static byte[] BuildTriangleGeometry(bool degenerate = false)
    {
        uint Pack(byte a, byte b, byte c, byte d)
        {
            return a | ((uint)b << 8) | ((uint)c << 16) | ((uint)d << 24);
        }

        uint[] displayList =
        [
            Pack(NdsGxCommand.BeginVertices, NdsGxCommand.Vertex16,
                NdsGxCommand.Vertex16, NdsGxCommand.Vertex16),
            0u,
            0u, 0u,
            0x00001000u, 0u,
            degenerate ? 0x00001000u : 0x10000000u, 0u
        ];
        const int start = 84 + 8;
        var end = start + displayList.Length * sizeof(uint);
        var file = new byte[end + sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(60), 84);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(64), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(68), start);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(72), (uint)end);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(76), start - 76);
        for (var index = 0; index < displayList.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                file.AsSpan(start + index * sizeof(uint)), displayList[index]);
        }

        return file;
    }

    private sealed class MemoryArchiveFileSystem : IArchiveFileSystem
    {
        private readonly Dictionary<ArchiveEntry, byte[]> _bytes = [];
        private readonly List<ArchiveEntry> _entries = [];

        public string DisplayPath => "memory::nds-level-sky";
        public string ContainerPath => "memory";
        public ArchiveAssetType Type => ArchiveAssetType.Gob;
        public int NestingDepth => 0;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries => _entries;

        public byte[] ReadEntry(ArchiveEntry entry)
        {
            return _bytes[entry];
        }

        public ArchiveEntry? FindByPath(string relativePath)
        {
            return _entries.FirstOrDefault(entry => string.Equals(
                entry.FullName, relativePath.Replace('\\', '/').TrimStart('/'),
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

        public void AddGeometry(uint idA, uint idB, byte[] data)
        {
            var fullName = NdsModelSet.GeometryName(idA, idB);
            var entry = new ArchiveEntry
            {
                Name = fullName[2..],
                Size = data.Length,
                Crc = GobNames.Hash(fullName)
            };
            _entries.Add(entry);
            _bytes.Add(entry, data);
        }
    }
}