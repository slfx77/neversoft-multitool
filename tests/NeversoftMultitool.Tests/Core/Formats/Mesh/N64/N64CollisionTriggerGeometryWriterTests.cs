using NeversoftMultitool.Tests.Helpers;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.N64;

/// <summary>
///     Pins the explicit N64 collision/trigger debug surface. Blob B's high
///     half carries the runtime face class, while its low half independently
///     carries DISC render state; only the two-bit function-class decision is
///     interpreted and the complete raw word remains attached to every group.
/// </summary>
public sealed class N64CollisionTriggerGeometryWriterTests(
    TestPaths paths,
    ITestOutputHelper output)
{
    private const string Thps1N64Build =
        "Tony Hawk's Pro Skater (2000-2-29, N64 - Final)";

    private const string Thps1N64Rom = "Tony Hawk's Pro Skater (USA).z64";

    private const string Thps1PsxBuild =
        "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    private static readonly (string Build, string Rom, int WorldBundles,
        int SupportedBundles, long PlacedTriangles, long ParticipatingTriangles,
        long RenderableTriangles)[] Corpus =
        [
            (Thps1N64Build, Thps1N64Rom, 32, 32, 111_427, 80_823, 80_526),
            ("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
                "Tony Hawk's Pro Skater 2 (USA).z64", 57, 57, 146_746, 108_120, 107_883),
            ("Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)",
                "Tony Hawk's Pro Skater 3 (USA).z64", 57, 57, 185_250, 139_126, 138_674),
            ("Spider-Man (2000-11-21, N64 - Final)",
                "Spider-Man (USA).z64", 95, 94, 190_827, 156_559, 156_489)
        ];

    [Theory]
    [InlineData(0x0100, true)]
    [InlineData(0x0101, false)]
    [InlineData(0x0102, true)]
    [InlineData(0x0103, true)]
    [InlineData(0x8005, false)]
    public void RuntimeFunctionClass_UsesOnlyTheLowTwoHighHalfBits(
        ushort collisionTriggerFlags,
        bool expected)
    {
        var triangle = CreateTriangle(
            ((uint)collisionTriggerFlags << 16) | 0x0003,
            0, 1, 2);

        Assert.Equal(
            expected,
            N64CollisionTriggerGeometryWriter.ParticipatesInCollisionTriggerSurface(triangle));
    }

    [Fact]
    public void PopulateOverlay_UsesCornerBindingAndPreservesCompleteRawGroups()
    {
        const uint visibleRaw = 0x0420_0003;
        const uint loaderHiddenRaw = 0x0002_0080;
        var shell = CreateShell(
            new PsxMeshObject { MeshIndex = 0 },
            new PsxMeshObject { MeshIndex = 99, RawX = 4096 });
        var mesh = CreateMesh(
            CreateTriangle(visibleRaw, 0, 1, 2, 0, 1, 0),
            CreateTriangle(loaderHiddenRaw, 0, 2, 3),
            // Function class one is rejected before its deliberately invalid
            // vertex is resolved.
            CreateTriangle(0x0001_0003, 999, 1, 2));
        var context = new N64ActiveGeometryContext(
            N64GeometryBindingPlan.StaticRelative(shell.Objects.Count, 1f),
            1f,
            [new N64PlacedRenderMesh(0, mesh)]);
        var document = new ModelDocument
        {
            Name = "n64_collision_trigger",
            SourceKind = ModelSourceKind.N64Model
        };

        Assert.True(N64CollisionTriggerGeometryWriter.TryAnalyze(
            shell, context, out var analysis));
        Assert.Equal(new N64CollisionTriggerAnalysis(2, 2, 2), analysis);
        Assert.Equal(2, N64CollisionTriggerGeometryWriter.PopulateOverlay(
            document, shell, context));

        Assert.Equal(2, document.TriangleCount);
        var material = Assert.Single(document.Materials);
        Assert.Equal("n64_collision_trigger_overlay", material.Name);
        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
        Assert.True(material.DoubleSided);
        Assert.True(material.Unlit);

        var collisionMesh = Assert.Single(document.Meshes);
        Assert.Equal(2, collisionMesh.Primitives.Count);
        Assert.Collection(
            collisionMesh.Primitives.OrderBy(static primitive => primitive.Name),
            primitive => Assert.Equal(
                new N64CollisionTriggerRenderMetadata(
                    loaderHiddenRaw, 0x0002, 0x0080, true),
                Assert.Single(primitive.NativeMetadata
                    .OfType<N64CollisionTriggerRenderMetadata>())),
            primitive => Assert.Equal(
                new N64CollisionTriggerRenderMetadata(
                    visibleRaw, 0x0420, 0x0003, false),
                Assert.Single(primitive.NativeMetadata
                    .OfType<N64CollisionTriggerRenderMetadata>())));

        var visible = Assert.Single(collisionMesh.Primitives, static primitive =>
            primitive.Name == "n64_collision_trigger_raw_0x04200003");
        Assert.Equal(
            [Vector3.Zero, new Vector3(2f, 0f, 0f), new Vector3(0f, -1f, 0f)],
            visible.Vertices.Select(static vertex => vertex.Position));

        // The Blend package and GLB each retain the full word plus its two
        // independently meaningful halves.
        var blend = NativeRenderMetadataJson.ToDictionary(
            Assert.Single(visible.NativeMetadata));
        Assert.Equal("n64_collision_trigger_surface", blend["kind"]);
        Assert.Equal(visibleRaw, blend["rawFlags"]);
        Assert.Equal((ushort)0x0420, blend["collisionTriggerFlags"]);
        Assert.Equal((ushort)0x0003, blend["renderFlags"]);
        Assert.False(Assert.IsType<bool>(blend["loaderInvisible"]));

        using var json = ExportJson(document, 2);
        var groups = Assert.Single(json.RootElement.GetProperty("meshes").EnumerateArray())
            .GetProperty("extras")
            .GetProperty("neversoftCollisionGroups")
            .EnumerateArray()
            .ToArray();
        Assert.Collection(
            groups,
            group => AssertGltfGroup(
                group, 0, loaderHiddenRaw, 0x0002, 0x0080, true),
            group => AssertGltfGroup(
                group, 1, visibleRaw, 0x0420, 0x0003, false));
    }

    [Fact]
    public void PopulateOverlay_AnimatedContextKeepsTheBaseGeometryJointBinding()
    {
        var shell = CreateShell(
            new PsxMeshObject { MeshIndex = 0 },
            new PsxMeshObject { MeshIndex = 99, RawX = 4096 });
        var mesh = CreateMesh(CreateTriangle(
            0x0002_0000, 0, 1, 2, 0, 1, 0));
        var context = new N64ActiveGeometryContext(
            N64GeometryBindingPlan.AnimatedGlobal(shell.Objects.Count, 1f),
            1f,
            [new N64PlacedRenderMesh(0, mesh)]);
        var document = new ModelDocument { Name = "animated_collision_trigger" };

        Assert.Equal(1, N64CollisionTriggerGeometryWriter.PopulateOverlay(
            document, shell, context));

        var skin = Assert.IsType<ModelSkinBinding>(
            Assert.Single(Assert.Single(document.Meshes).Primitives).Skin);
        Assert.Equal([0, 1, 0], skin.Influences.Select(static item => item.Joint0));
        Assert.All(skin.Influences, static item => Assert.Equal(1f, item.Weight0));
    }

    [Fact]
    public void PopulateOverlay_AmbiguousOrOutOfRangeOwnershipFailsWithoutMutation()
    {
        var shell = CreateShell(new PsxMeshObject { MeshIndex = 0 });
        var validMesh = CreateMesh(CreateTriangle(0x0002_0000, 0, 1, 2));
        var invalidMesh = CreateMesh(CreateTriangle(0x0002_0000, 0, 1, 999));
        var ambiguous = new N64ActiveGeometryContext(
            N64GeometryBindingPlan.StaticRelative(1, 1f),
            1f,
            [new N64PlacedRenderMesh(0, validMesh), new N64PlacedRenderMesh(0, validMesh)]);
        var outOfRange = new N64ActiveGeometryContext(
            N64GeometryBindingPlan.StaticRelative(1, 1f),
            1f,
            [new N64PlacedRenderMesh(0, invalidMesh)]);

        Assert.False(N64CollisionTriggerGeometryWriter.CanPopulate(shell, ambiguous));
        Assert.False(N64CollisionTriggerGeometryWriter.CanPopulate(shell, outOfRange));
        foreach (var context in new[] { ambiguous, outOfRange })
        {
            var document = new ModelDocument { Name = "sentinel", TriangleCount = 17 };
            document.Materials.Add(new RenderMaterial { Name = "sentinel" });

            Assert.Equal(0, N64CollisionTriggerGeometryWriter.PopulateOverlay(
                document, shell, context));
            Assert.Equal(17, document.TriangleCount);
            Assert.Equal("sentinel", Assert.Single(document.Materials).Name);
            Assert.Empty(document.Meshes);
            Assert.Empty(document.Nodes);
            Assert.Empty(document.Scenes);
            Assert.Empty(document.NativeMetadata);
        }
    }

    [CorpusFact]
    public void RealWorldBundle_IsOptInAndDefaultGlbRemainsByteIdentical()
    {
        var romPath = paths.FindSampleFile(Thps1N64Build, Thps1N64Rom);
        Assert.SkipWhen(romPath == null, "THPS1 N64 ROM sample not available");
        var backend = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var world = N64Bundles.OpenBundle(backend, "004");
        var actor = N64Bundles.OpenBundle(backend, "061");

        // This is the Core predicate bound by the Levels-tab checkbox: the
        // same parsed geometry qualifies a world and rejects a character/prop.
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            world, world.EntryName, ModelSourceKind.N64Model));
        Assert.False(CollisionOverlayResolver.HasSupportedCompanion(
            actor, actor.EntryName, ModelSourceKind.N64Model));

        var parser = new MeshModelParser();

        ModelDocument Parse(bool overlay)
        {
            return parser.Parse(new MeshImportRequest
            {
                Source = world,
                FileName = world.EntryName,
                OutputStem = "n64_004_skate1",
                SourceKind = ModelSourceKind.N64Model,
                IncludeCollisionOverlay = overlay
            });
        }

        var plain = Parse(false);
        var withOverlay = Parse(true);
        Assert.Equal(9_865, plain.TriangleCount);
        Assert.DoesNotContain(plain.Materials,
            static material => material.Name == "n64_collision_trigger_overlay");
        Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Contains(withOverlay.Materials,
            static material => material.Name == "n64_collision_trigger_overlay");
        var overlayMetadata = Assert.Single(
            withOverlay.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.True(overlayMetadata.TriangleCount > 0);
        Assert.Equal(plain.TriangleCount + overlayMetadata.TriangleCount,
            withOverlay.TriangleCount);

        var (plainGlb, triangles) = ModelExportService.BuildGlbBytes(plain);
        Assert.Equal(plain.TriangleCount, triangles);
        Assert.NotNull(plainGlb);

        // A different, otherwise valid world bundle must not be allowed to
        // decorate this document. The resolver revalidates shell, bank id and
        // bank bytes against the active production binding before mutation.
        var otherWorld = N64Bundles.OpenBundle(backend, "014");
        Assert.False(CollisionOverlayResolver.TryPopulate(
            plain, otherWorld, otherWorld.EntryName, ModelSourceKind.N64Model));
        var (afterRejectedGlb, afterRejectedTriangles) =
            ModelExportService.BuildGlbBytes(plain);
        Assert.Equal(triangles, afterRejectedTriangles);
        Assert.Equal(plainGlb, afterRejectedGlb);

        Assert.Equal(
            "1D85828C3BE638DBCBDCD7CC78BCC7E16323F5942B0671C415A0494733F06FAE",
            Convert.ToHexString(SHA256.HashData(plainGlb)));
    }

    [CorpusFact]
    public void SchoolRosetta_ProvesEveryMatchedFunctionClass()
    {
        var romPath = paths.FindSampleFile(Thps1N64Build, Thps1N64Rom);
        var psxPath = paths.FindSampleFile(Thps1PsxBuild, "skschl.psx");
        Assert.SkipWhen(
            romPath == null || psxPath == null,
            "THPS1 N64/PSX School Rosetta fixtures not available");

        var backend = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var source = N64Bundles.OpenBundle(backend, "014");
        var shellData = source.ReadBytes();
        var shell = PsxN64ShellFile.Parse(shellData);
        var psx = PsxMeshFile.Parse(psxPath);
        var bank = N64ModelCompanions.TryReadRenderBank(source);
        Assert.NotNull(shell);
        Assert.NotNull(psx);
        Assert.NotNull(bank);

        var native = new N64ModelNativeSource(
            shellData, shell, bank, N64ModelCompanions.TryReadRenderBankId(source),
            static _ => null);
        Assert.True(N64CollisionTriggerGeometryWriter.TryCreateStaticContext(
            native, out var context));
        Assert.NotNull(context);

        var psxFlags = BuildPsxRosetta(psx);
        var n64Flags = BuildN64Rosetta(shell, context);
        var uniqueMatches = 0;
        var exactWords = 0;
        var exactClasses = 0;
        foreach (var (key, n64Candidates) in n64Flags)
        {
            if (n64Candidates.Count != 1
                || !psxFlags.TryGetValue(key, out var psxCandidates)
                || psxCandidates.Count != 1)
            {
                continue;
            }

            var triangle = n64Candidates[0];
            if (!N64CollisionTriggerGeometryWriter
                    .ParticipatesInCollisionTriggerSurface(triangle))
            {
                continue;
            }

            uniqueMatches++;
            var psxFlagsWord = psxCandidates[0];
            if (psxFlagsWord == triangle.CollisionTriggerFlags)
            {
                exactWords++;
            }

            if ((psxFlagsWord & 3) == (triangle.CollisionTriggerFlags & 3))
            {
                exactClasses++;
            }
        }

        // The oracle is deliberately narrower than the earlier informal
        // count. The PSX catalog contains Faces plus InvisibleFaces, splitting
        // quads with the production writer's two-triangle topology. The N64
        // catalog contains every placed render-bank triangle positioned with
        // the production corner binding. Each catalog must own exactly one
        // triangle at the sorted world-position key, after which the N64
        // candidate must pass the production high-word participation gate.
        // This reproducible 1:1 subset rejects duplicate/copied surfaces and
        // is independent of object order, which differs between these ports.
        Assert.Equal(7_031, uniqueMatches);
        Assert.Equal(6_985, exactWords);
        Assert.Equal(7_031, exactClasses);
    }

    public static IEnumerable<object[]> CorpusRows()
    {
        return Corpus.Select(static row => new object[]
        {
            row.Build,
            row.Rom,
            row.WorldBundles,
            row.SupportedBundles,
            row.PlacedTriangles,
            row.ParticipatingTriangles,
            row.RenderableTriangles
        });
    }

    [CorpusTheory]
    [MemberData(nameof(CorpusRows))]
    public void EveryWorldBundle_HasStrictOwnedCollisionTriggerGeometry(
        string build,
        string rom,
        int expectedWorldBundles,
        int expectedSupportedBundles,
        long expectedPlacedTriangles,
        long expectedParticipatingTriangles,
        long expectedRenderableTriangles)
    {
        var romPath = paths.FindSampleFile(build, rom);
        Assert.SkipWhen(romPath == null, $"{build} ROM sample not available");
        var backend = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;

        var worldBundles = 0;
        var supportedBundles = 0;
        long placedTriangles = 0;
        long participatingTriangles = 0;
        long renderableTriangles = 0;
        var rejected = new List<string>();
        foreach (var entry in backend.Entries.Where(static entry =>
                     entry.Name.EndsWith(".psx.n64", StringComparison.OrdinalIgnoreCase)))
        {
            var source = new ArchiveAssetSource(backend, entry);
            var shellData = source.ReadBytes();
            var shell = PsxN64ShellFile.Parse(shellData);
            var radius = N64ModelCompanions.TryReadMaxBoundsRadius(source);
            if (shell == null || radius == null
                              || !N64BundleClassifier.IsWorldScale(radius.Value))
            {
                continue;
            }

            worldBundles++;
            var bank = N64ModelCompanions.TryReadRenderBank(source);
            var id = N64ModelCompanions.TryReadRenderBankId(source);
            if (bank == null || id == null)
            {
                rejected.Add($"{entry.Directory}/{entry.Name}: missing render bank");
                continue;
            }

            var native = new N64ModelNativeSource(
                shellData, shell, bank, id, static _ => null);
            if (!N64CollisionTriggerGeometryWriter.TryCreateStaticContext(
                    native, out var context)
                || context == null)
            {
                rejected.Add($"{entry.Directory}/{entry.Name}: ambiguous static ownership");
                continue;
            }

            placedTriangles += context.Placements.Sum(static placement =>
                placement.Mesh.Triangles.Count);
            var supported = N64CollisionTriggerGeometryWriter.TryAnalyze(
                shell, context, out var analysis);
            participatingTriangles += analysis.ParticipatingTriangles;
            renderableTriangles += analysis.RenderableTriangles;
            if (supported)
            {
                supportedBundles++;
            }
            else
            {
                rejected.Add($"{entry.Directory}/{entry.Name}: no renderable participating surface");
            }
        }

        output.WriteLine(
            $"{build}: world={worldBundles}, supported={supportedBundles}, "
            + $"placed={placedTriangles}, participating={participatingTriangles}, "
            + $"renderable={renderableTriangles}, rejected=[{string.Join(", ", rejected)}]");
        Assert.Equal(expectedWorldBundles, worldBundles);
        Assert.Equal(expectedSupportedBundles, supportedBundles);
        Assert.Equal(expectedPlacedTriangles, placedTriangles);
        Assert.Equal(expectedParticipatingTriangles, participatingTriangles);
        Assert.Equal(expectedRenderableTriangles, renderableTriangles);
        Assert.Equal(expectedWorldBundles - expectedSupportedBundles, rejected.Count);
    }

    private static PsxMeshFile CreateShell(params PsxMeshObject[] objects)
    {
        return new PsxMeshFile
        {
            Version = 4,
            Objects = objects.ToList(),
            Meshes = [],
            MeshNameHashes = [],
            TextureHashes = [],
            HasHierarchy = false,
            IsSuperModel = false,
            ScaleDivisor = 1f,
            TranslationDivisor = 1f
        };
    }

    private static N64RenderBankFile.N64RenderMesh CreateMesh(
        params N64RenderBankFile.N64Triangle[] triangles)
    {
        return new N64RenderBankFile.N64RenderMesh(
            [
                new N64RenderBankFile.N64Vertex(0, 0, 0, 0, 0, 255, 255, 255, 255),
                new N64RenderBankFile.N64Vertex(1, 0, 0, 0, 0, 255, 255, 255, 255),
                new N64RenderBankFile.N64Vertex(0, 1, 0, 0, 0, 255, 255, 255, 255),
                new N64RenderBankFile.N64Vertex(0, 0, 1, 0, 0, 255, 255, 255, 255)
            ],
            triangles,
            [0f, 0f, 0f, 1f, 1f, 1f],
            false,
            0);
    }

    private static N64RenderBankFile.N64Triangle CreateTriangle(
        uint flags,
        int vertex0,
        int vertex1,
        int vertex2,
        int matrix0 = 0,
        int matrix1 = 0,
        int matrix2 = 0)
    {
        return new N64RenderBankFile.N64Triangle(
            new N64RenderBankFile.N64Corner(vertex0, 0, 0, matrix0),
            new N64RenderBankFile.N64Corner(vertex1, 0, 0, matrix1),
            new N64RenderBankFile.N64Corner(vertex2, 0, 0, matrix2),
            flags,
            matrix0,
            0);
    }

    private static void AssertGltfGroup(
        JsonElement group,
        int triangleStart,
        uint rawFlags,
        ushort collisionTriggerFlags,
        ushort renderFlags,
        bool loaderInvisible)
    {
        Assert.Equal(triangleStart, group.GetProperty("triangleStart").GetInt32());
        Assert.Equal(1, group.GetProperty("triangleCount").GetInt32());
        Assert.Equal(rawFlags, group.GetProperty("rawFlags").GetUInt32());
        Assert.Equal(collisionTriggerFlags,
            group.GetProperty("collisionTriggerFlags").GetUInt16());
        Assert.Equal(renderFlags, group.GetProperty("renderFlags").GetUInt16());
        Assert.Equal(loaderInvisible,
            group.GetProperty("loaderInvisible").GetBoolean());
        Assert.False(group.TryGetProperty("collisionFlags", out _));
    }

    private static JsonDocument ExportJson(ModelDocument document, int expectedTriangles)
    {
        var (glbBytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(expectedTriangles, triangles);
        Assert.NotNull(glbBytes);
        using var stream = new MemoryStream(glbBytes, false);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        Assert.Equal(2u, reader.ReadUInt32());
        Assert.Equal(checked((uint)glbBytes.Length), reader.ReadUInt32());
        var jsonLength = reader.ReadUInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        return JsonDocument.Parse(reader.ReadBytes(checked((int)jsonLength)));
    }

    private static Dictionary<RosettaTriangleKey, List<ushort>> BuildPsxRosetta(
        PsxMeshFile file)
    {
        var result = new Dictionary<RosettaTriangleKey, List<ushort>>();
        foreach (var obj in file.Objects)
        {
            if (obj.MeshIndex >= file.Meshes.Count)
            {
                continue;
            }

            var mesh = file.Meshes[obj.MeshIndex];
            foreach (var face in mesh.Faces.Concat(mesh.InvisibleFaces))
            {
                var indices = face.IsQuad ? new[]
                {
                    face.Index0,
                    face.Index1,
                    face.Index2,
                    face.Index3
                }

                : new[]
                {
                    face.Index0,
                    face.Index1,
                    face.Index2
                };
                if (indices.Any(index => index >= mesh.Vertices.Count))
                {
                    continue;
                }

                if (face.IsQuad)
                {
                    Add(indices[0], indices[1], indices[2]);
                    Add(indices[1], indices[2], indices[3]);
                }
                else
                {
                    Add(indices[0], indices[1], indices[2]);
                }

                void Add(uint index0, uint index1, uint index2)
                {
                    var key = CreateRosettaKey(Position(index0), Position(index1), Position(index2));
                    if (!result.TryGetValue(key, out var flags))
                    {
                        flags = [];
                        result.Add(key, flags);
                    }

                    flags.Add(face.CollisionFlags);
                }

                Vector3 Position(uint index)
                {
                    var vertex = mesh.Vertices[(int)index];
                    return new Vector3(vertex.X, vertex.Y, vertex.Z) + PsxMeshSemantics.GetObjectOffset(file, obj);
                }
            }
        }

        return result;
    }

    private static Dictionary<RosettaTriangleKey,
        List<N64RenderBankFile.N64Triangle>> BuildN64Rosetta(
        PsxMeshFile shell,
        N64ActiveGeometryContext context)
    {
        var result = new Dictionary<RosettaTriangleKey,
            List<N64RenderBankFile.N64Triangle>>();
        foreach (var placement in context.Placements)
        {
            foreach (var triangle in placement.Mesh.Triangles)
            {
                var key = N64RosettaKey(
                    shell, context, placement.ObjectIndex,
                    placement.Mesh, triangle);
                if (!result.TryGetValue(key, out var triangles))
                {
                    triangles = [];
                    result.Add(key, triangles);
                }

                triangles.Add(triangle);
            }
        }

        return result;
    }

    private static RosettaTriangleKey N64RosettaKey(
        PsxMeshFile shell,
        N64ActiveGeometryContext context,
        int objectIndex,
        N64RenderBankFile.N64RenderMesh mesh,
        N64RenderBankFile.N64Triangle triangle)
    {
        return CreateRosettaKey(
            Position(triangle.C0),
            Position(triangle.C1),
            Position(triangle.C2));

        Vector3 Position(N64RenderBankFile.N64Corner corner)
        {
            Assert.True(context.Binding.TryResolveOffsetObjectIndex(
                objectIndex, corner.MatrixIndex, out var offsetObjectIndex));
            var vertex = mesh.Vertices[corner.Vertex];
            return new Vector3(vertex.X, vertex.Y, vertex.Z) * context.Scale
                   + PsxMeshSemantics.GetObjectOffset(
                       shell, shell.Objects[offsetObjectIndex]);
        }
    }

    private static RosettaTriangleKey CreateRosettaKey(
        Vector3 a,
        Vector3 b,
        Vector3 c)
    {
        var sorted = ModelDocumentGeometryAdapter.SortedTriangleKey(a, b, c);
        return new RosettaTriangleKey(
            sorted.Item1, sorted.Item2, sorted.Item3);
    }

    private readonly record struct RosettaTriangleKey(
        Vector3 A,
        Vector3 B,
        Vector3 C);
}