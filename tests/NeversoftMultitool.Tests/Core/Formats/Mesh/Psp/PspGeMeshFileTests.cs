using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspGeMeshFileTests(TestPaths paths)
{
    private const string RemixBuild =
        "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    private const string Project8FinalBuild =
        "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";

    private const string Project8Rev1Build =
        "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";

    [Fact]
    public void Parse_TriangleList_DecodesTheProvenVertexLayoutAndPortableBasis()
    {
        var data = CreateTrianglePayload();

        var parsed = PspGeMeshFile.Parse(data);

        Assert.Equal(0, parsed.Summary.PayloadOffset);
        Assert.Equal(data.Length, parsed.Summary.PayloadSize);
        Assert.Equal(1, parsed.Summary.PrimitiveCount);
        Assert.Equal(3, parsed.Summary.VertexCount);
        Assert.Equal(0, parsed.Summary.WeightedVertexCount);
        Assert.Equal(1, parsed.Summary.TheoreticalTriangleCount);
        Assert.Equal(XbxNativeSkinProfile.Psp, parsed.Scene.NativeSkinProfile);

        var sector = Assert.Single(parsed.Scene.Sectors);
        var mesh = Assert.Single(sector.Meshes);
        Assert.True(mesh.IsPreTriangulated);
        Assert.Equal([0, 1, 2], mesh.FaceIndices);
        Assert.Equal(Vector3.Zero, mesh.Vertices[0].Position);
        Assert.Equal(new Vector3(1, 0, 0), mesh.Vertices[1].Position);
        // PSP source Z is portable Y; source Y becomes -portable Z.
        Assert.Equal(new Vector3(0, 1, 0), mesh.Vertices[2].Position);
        Assert.Equal(Vector3.UnitY, mesh.Vertices[0].Normal);
        Assert.Equal(Vector4.One, mesh.Vertices[0].Color);
        Assert.False(mesh.Vertices[0].HasSkinData);
    }

    [Fact]
    public void Parse_EightWeightTriangle_PreservesPaletteAndEveryNormalizedLane()
    {
        var data = CreateEightWeightTrianglePayload();

        var parsed = PspGeMeshFile.Parse(data);

        Assert.Equal(3, parsed.Summary.WeightedVertexCount);
        var sector = Assert.Single(parsed.Scene.Sectors);
        Assert.True(sector.IsSkinned);
        var vertex = Assert.Single(sector.Meshes).Vertices[0];
        Assert.True(vertex.HasSkinData);
        Assert.Equal(2, vertex.BoneIndex0);
        Assert.Equal(3, vertex.BoneIndex1);
        Assert.Equal(4, vertex.BoneIndex2);
        Assert.Equal(5, vertex.BoneIndex3);
        Assert.Equal(6, vertex.BoneIndex4);
        Assert.Equal(15, vertex.BoneIndex5);
        Assert.Equal(27, vertex.BoneIndex6);
        Assert.Equal(34, vertex.BoneIndex7);
        Assert.Equal(24 / 248f, vertex.BoneWeight0, 6);
        Assert.Equal(26 / 248f, vertex.BoneWeight1, 6);
        Assert.Equal(198 / 248f, vertex.BoneWeight7, 6);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Parse_EveryDeclaredWeightWidth_UsesItsExactAlignedStride(int weightCount)
    {
        var joints = Enumerable.Range(2, weightCount).ToArray();
        var rawWeights = new byte[weightCount];
        rawWeights[0] = 248;
        var data = CreateWeightedTrianglePayload(joints, rawWeights);

        var parsed = PspGeMeshFile.Parse(data);

        Assert.Equal(3, parsed.Summary.WeightedVertexCount);
        Assert.Equal(3, parsed.Summary.WeightStatistics.GetDeclaredWidthCount(weightCount));
        Assert.Equal(3, parsed.Summary.WeightStatistics.GetPositiveCount(1));
        Assert.Equal(1, parsed.Summary.WeightStatistics.MaxPositiveCount);
        var mesh = Assert.Single(Assert.Single(parsed.Scene.Sectors).Meshes);
        Assert.Equal(new Vector3(1f, 0f, 0f), mesh.Vertices[1].Position);
        Assert.Equal(2, mesh.Vertices[1].BoneIndex0);
        Assert.Equal(1f, mesh.Vertices[1].BoneWeight0);
    }

    [Fact]
    public void Inspect_WeightedVertexWithWrongSerializedTotal_IsRejected()
    {
        var data = CreateEightWeightTrianglePayload();
        var vertexBufferOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x20)));
        data[vertexBufferOffset + 7]--;

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("weights sum to 247", error.Message);
        Assert.False(PspGeMeshFile.TryInspect(data, out _, out var inspectError));
        Assert.Contains("weights sum to 247", inspectError);
    }

    [Fact]
    public void Parse_WeightedPrimitiveWithoutItsCompletePalette_IsRejected()
    {
        var data = CreateEightWeightTrianglePayload();
        // Replace the eighth palette CALL with an otherwise ignored command.
        WriteCommand(data, 0x60 + 8 * sizeof(uint), 0x00, 0);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("declares 8 weights", error.Message);
        Assert.Contains("palette has 7 entries", error.Message);
    }

    [Fact]
    public void Parse_UnrelatedCallsOutsideTheBonePaletteRun_AreIgnored()
    {
        var data = CreateWeightedTrianglePayload(
            [2, 3, 4],
            [24, 26, 198],
            true);

        var parsed = PspGeMeshFile.Parse(data);

        Assert.Equal(3, parsed.Summary.WeightedVertexCount);
        var vertex = Assert.Single(Assert.Single(parsed.Scene.Sectors).Meshes).Vertices[0];
        Assert.Equal(4, vertex.BoneIndex2);
        Assert.Equal(198 / 248f, vertex.BoneWeight2, 6);
    }

    [Fact]
    public void MeshModelParser_ExportsTheRigidSceneThroughTheSharedPipeline()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nmt-psp-ge-{Guid.NewGuid():N}.skin.psp");
        try
        {
            File.WriteAllBytes(path, CreateTrianglePayload());
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = new FileSystemAssetSource(path),
                FileName = Path.GetFileName(path),
                OutputStem = "psp_triangle",
                SourceKind = ModelSourceKind.XbxScene
            });

            Assert.Equal(ModelSourceKind.XbxScene, document.SourceKind);
            Assert.Equal(1, document.TriangleCount);
            Assert.Single(document.Meshes);
            Assert.Empty(document.Skeletons);
            Assert.Single(document.Materials);

            var (glbBytes, triangleCount) = new GltfModelExporter().BuildGlbBytes(document);

            Assert.NotNull(glbBytes);
            Assert.Equal(1, triangleCount);
            Assert.True(glbBytes.Length > 12);
            Assert.Equal("glTF", Encoding.ASCII.GetString(glbBytes, 0, 4));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MeshModelParser_ExplicitPspRig_StablyCompactsAPositiveEighthSourceLane()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nmt-psp-ge-{Guid.NewGuid():N}.skin.psp");
        try
        {
            File.WriteAllBytes(path, CreateEightWeightTrianglePayload());
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = new FileSystemAssetSource(path),
                FileName = Path.GetFileName(path),
                OutputStem = "psp_weighted_triangle",
                SourceKind = ModelSourceKind.XbxScene,
                PreparedSkeleton = CreateIdentitySkeleton(35),
                PreparedSkeletonSourceName = "caller_selected.ske"
            });

            Assert.Single(document.Skeletons);
            var skin = Assert.Single(Assert.Single(document.Meshes).Primitives).Skin;
            Assert.NotNull(skin);
            var influence = skin.Influences[0];
            Assert.Equal(2, influence.Joint0);
            Assert.Equal(3, influence.Joint1);
            Assert.Equal(34, influence.Joint2);
            Assert.Equal(0, influence.Joint3);
            Assert.Equal(24 / 248f, influence.Weight0, 6);
            Assert.Equal(26 / 248f, influence.Weight1, 6);
            Assert.Equal(198 / 248f, influence.Weight2, 6);
            Assert.Equal(0f, influence.Weight3);

            var (glbBytes, triangleCount) = new GltfModelExporter().BuildGlbBytes(document);

            Assert.NotNull(glbBytes);
            Assert.Equal(1, triangleCount);
            Assert.NotNull(glbBytes);
            var json = ReadGlbJson(glbBytes);
            using var gltf = JsonDocument.Parse(json);
            var attributes = gltf.RootElement.GetProperty("meshes")[0]
                .GetProperty("primitives")[0]
                .GetProperty("attributes");
            Assert.True(attributes.TryGetProperty("JOINTS_0", out _));
            Assert.True(attributes.TryGetProperty("WEIGHTS_0", out _));
            Assert.False(attributes.TryGetProperty("JOINTS_1", out _));
            Assert.False(attributes.TryGetProperty("WEIGHTS_1", out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("asset.skin.psp", false)]
    [InlineData("asset.mdl.psp", false)]
    [InlineData("asset.geom.psp", true)]
    [InlineData("asset.skin", false)]
    [InlineData("asset.mdl", true)]
    public void Detector_ContentGatesEveryProvenName(string fileName, bool wrapped)
    {
        var data = wrapped ? Wrap(CreateTrianglePayload()) : CreateTrianglePayload();

        var route = MeshTypeDetector.DetectFromBytes(fileName, data, data.Length);

        Assert.True(route.IsSupported, route.UnsupportedReason);
        Assert.Equal(MeshFileKind.XbxScene, route.Kind);
        Assert.Equal("PSP GE Mesh (native display list)", route.DisplayFormat);
        Assert.Equal("asset", MeshTypeDetector.GetStem(fileName));
        Assert.True(MeshTypeDetector.ReportsPartialSupport(route));
    }

    [Fact]
    public void Parse_OneValidatedPayloadInsideAWrapper_AllowsPrefixAndTrailer()
    {
        var wrapped = Wrap(CreateTrianglePayload());

        var parsed = PspGeMeshFile.Parse(wrapped);

        Assert.Equal(0xC0, parsed.Summary.PayloadOffset);
        Assert.Equal(3, parsed.Summary.VertexCount);
    }

    [Fact]
    public void Parse_DirectPayloadWithUnclaimedTrailer_IsRejected()
    {
        var data = CreateTrianglePayload();
        Array.Resize(ref data, data.Length + 4);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("Direct PSP GE mesh consumes", error.Message);
        Assert.False(PspGeMeshFile.TryInspect(data, out _, out _));
    }

    [Fact]
    public void Parse_BrokenSectionChain_IsRejected()
    {
        var data = CreateTrianglePayload();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x2C), 0x64);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("sections are not contiguous", error.Message);
    }

    [Fact]
    public void Parse_PrimBeforeVtype_IsRejected()
    {
        var data = CreateTrianglePayload();
        WriteCommand(data, 0x60, 0x04, (3u << 16) | 3u);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("PRIM appears before VTYPE", error.Message);
    }

    [Fact]
    public void Parse_IndexedVertexType_IsRejectedInsteadOfGuessing()
    {
        var data = CreateTrianglePayload();
        WriteCommand(data, 0x60, 0x12, 0x938); // 0x138 plus 8-bit index mode.

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("Unsupported PSP GE VTYPE", error.Message);
    }

    [Fact]
    public void Parse_VertexBufferThatDoesNotMatchTheDisplayList_IsRejected()
    {
        var data = CreateTrianglePayload();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x24), 40);
        Array.Resize(ref data, data.Length + 4);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("consumes 36 of 40 vertex bytes", error.Message);
    }

    [Fact]
    public void Parse_TwoStructurallyValidEmbeddedPayloads_AreRejectedAsAmbiguous()
    {
        var payload = CreateTrianglePayload();
        var data = new byte[0xC0 + payload.Length * 2];
        payload.CopyTo(data, 0xC0);
        payload.CopyTo(data, 0xC0 + payload.Length);

        var error = Assert.Throws<InvalidDataException>(() => PspGeMeshFile.Parse(data));

        Assert.Contains("more than one structurally valid", error.Message);
    }

    [Fact]
    public void Parse_MagicAloneAndOverflowingOffsets_AreRejectedWithoutThrowingFromProbe()
    {
        var data = new byte[0x60];
        BinaryPrimitives.WriteUInt32LittleEndian(data, PspGeMeshFile.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x08), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x14), uint.MaxValue);

        Assert.False(PspGeMeshFile.TryInspect(data, out _, out var error));
        Assert.NotNull(error);
        var route = MeshTypeDetector.DetectFromBytes("bad.skin.psp", data, data.Length);
        Assert.False(route.IsSupported);
        Assert.Equal("PSP GE Mesh", route.DisplayFormat);
    }

    /// <summary>
    ///     Full loose-corpus gate. The three PSP builds contain 10,052 files with
    ///     one of the proven names: 9,509 hold one exact-consuming payload and
    ///     543 are authored-empty/name-collision wrappers. Fourteen valid payloads
    ///     contain no vertices; they remain successful empty models.
    /// </summary>
    [CorpusFact]
    public void PspCorpus_EveryNamedFileIsEitherOneExactPayloadOrARejectedEmptyWrapper()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = new[] { RemixBuild, Project8FinalBuild, Project8Rev1Build }
            .SelectMany(FindCandidates)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(10052, files.Length);

        var supported = 0;
        var nonempty = 0;
        var validEmpty = 0;
        var rejected = 0;
        long vertices = 0;
        long weightedVertices = 0;
        long primitives = 0;
        long theoreticalTriangles = 0;
        var declaredWeightWidths = new long[8];
        var positiveWeightCounts = new long[8];
        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file);
            if (!PspGeMeshFile.TryInspect(data, out var summary, out _))
            {
                rejected++;
                Assert.False(MeshTypeDetector.Detect(file).IsSupported);
                continue;
            }

            supported++;
            if (summary.VertexCount == 0)
            {
                validEmpty++;
            }
            else
            {
                nonempty++;
            }

            vertices += summary.VertexCount;
            weightedVertices += summary.WeightedVertexCount;
            primitives += summary.PrimitiveCount;
            theoreticalTriangles += summary.TheoreticalTriangleCount;
            for (var bucket = 1; bucket <= 8; bucket++)
            {
                declaredWeightWidths[bucket - 1] +=
                    summary.WeightStatistics.GetDeclaredWidthCount(bucket);
                positiveWeightCounts[bucket - 1] +=
                    summary.WeightStatistics.GetPositiveCount(bucket);
            }

            var route = MeshTypeDetector.Detect(file);
            Assert.True(route.IsSupported, $"{file}: {route.UnsupportedReason}");
            Assert.Equal("PSP GE Mesh (native display list)", route.DisplayFormat);
        }

        Assert.Equal("9509/9495/14/543", $"{supported}/{nonempty}/{validEmpty}/{rejected}");
        Assert.Equal(6_894_277, vertices);
        Assert.Equal(6_038_438, weightedVertices);
        Assert.Equal(
            new long[] { 1_977_420, 1_182_640, 1_065_574, 630_779, 376_353, 307_973, 209_505, 288_194 },
            declaredWeightWidths);
        Assert.Equal(
            new long[] { 3_351_298, 1_378_332, 1_308_808, 0, 0, 0, 0, 0 },
            positiveWeightCounts);
        Assert.Equal(1_023_922, primitives);
        Assert.Equal(4_600_331, theoreticalTriangles);
    }

    [CorpusTheory]
    [InlineData(RemixBuild, "arrow.mdl.psp")]
    [InlineData(Project8FinalBuild, "00000860.mdl")]
    [InlineData(Project8Rev1Build, "00000860.mdl")]
    public void RepresentativeCorpusPayloads_BuildNonemptyPortableGeometry(string build, string fileName)
    {
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path == null, $"{build}/{fileName} not present");
        var parsed = PspGeMeshFile.Parse(File.ReadAllBytes(path));

        Assert.True(parsed.Summary.VertexCount > 0);
        Assert.NotEmpty(parsed.Scene.Sectors);
        Assert.Contains(parsed.Scene.Sectors, static sector => sector.Meshes.Length > 0);
    }

    [CorpusFact]
    public void RemixEightLaneFixture_PreservesARealNonzeroSecondaryInfluence()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(
            paths.SampleBuildsDir!,
            RemixBuild,
            "PSP_GAME",
            "USRDIR",
            "datap",
            "cutscenes",
            "tr_1c.cut",
            "ZombieMale01.skin.psp");
        Assert.True(File.Exists(path), $"Missing PSP eight-lane fixture: {path}");

        var parsed = PspGeMeshFile.Parse(File.ReadAllBytes(path));
        var sector = Assert.Single(parsed.Scene.Sectors);
        var vertex = sector.Meshes[29].Vertices[1];

        Assert.True(vertex.HasSkinData);
        Assert.Equal(34, vertex.BoneIndex7);
        Assert.Equal(198 / 248f, vertex.BoneWeight7, 6);
    }

    private IEnumerable<string> FindCandidates(string build)
    {
        var root = Path.Combine(paths.SampleBuildsDir!, build);
        Assert.True(Directory.Exists(root), $"PSP corpus build missing: {build}");
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(static file =>
            {
                var name = Path.GetFileName(file);
                return name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase)
                       || name.EndsWith(".mdl.psp", StringComparison.OrdinalIgnoreCase)
                       || name.EndsWith(".geom.psp", StringComparison.OrdinalIgnoreCase)
                       || name.EndsWith(".skin", StringComparison.OrdinalIgnoreCase)
                       || name.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);
            });
    }

    private static byte[] Wrap(byte[] payload)
    {
        var data = new byte[0xC0 + payload.Length + 12];
        // The real wrapper begins with this fixed little-endian record pair; the
        // payload parser deliberately relies on its own stronger invariants.
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x10);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x10);
        payload.CopyTo(data, 0xC0);
        return data;
    }

    private static byte[] CreateTrianglePayload()
    {
        const int displayListOffset = 0x60;
        const int displayListSize = 0x10;
        const int vertexBufferOffset = displayListOffset + displayListSize;
        const int vertexStride = 12;
        var data = new byte[vertexBufferOffset + vertexStride * 3];

        BinaryPrimitives.WriteUInt32LittleEndian(data, PspGeMeshFile.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x08), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x14), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x18), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20), checked(vertexBufferOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x24), checked(vertexStride * 3));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x2C), displayListOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x30), checked(displayListSize));

        WriteCommand(data, displayListOffset, 0x12, 0x138); // RGBA4444 + s8 normal + s16 position.
        WriteCommand(data, displayListOffset + 4, 0x04, (3u << 16) | 3u);
        WriteCommand(data, displayListOffset + 8, 0xFF, 0);
        WriteCommand(data, displayListOffset + 12, 0x0B, 0);

        WriteVertex(data, vertexBufferOffset, 0, 0, 0);
        WriteVertex(data, vertexBufferOffset + vertexStride, 16, 0, 0);
        WriteVertex(data, vertexBufferOffset + vertexStride * 2, 0, 0, 16);
        return data;
    }

    private static byte[] CreateEightWeightTrianglePayload()
    {
        return CreateWeightedTrianglePayload(
            [2, 3, 4, 5, 6, 15, 27, 34],
            [24, 26, 0, 0, 0, 0, 0, 198]);
    }

    private static byte[] CreateWeightedTrianglePayload(
        int[] joints,
        byte[] rawWeights,
        bool addUnrelatedCalls = false)
    {
        ArgumentNullException.ThrowIfNull(joints);
        ArgumentNullException.ThrowIfNull(rawWeights);
        if (joints.Length is < 1 or > 8 || rawWeights.Length != joints.Length)
        {
            throw new ArgumentException("PSP weighted fixture needs one to eight joint/weight lanes");
        }

        const int displayListOffset = 0x60;
        var displayListCommandCount = joints.Length + 5 + (addUnrelatedCalls ? 2 : 0);
        var displayListSize = displayListCommandCount * sizeof(uint);
        var vertexBufferOffset = displayListOffset + displayListSize;
        var texCoordOffset = (joints.Length + 1) & ~1;
        var colorOffset = texCoordOffset + 4;
        var normalOffset = colorOffset + 2;
        var positionOffset = (normalOffset + 4) & ~1;
        var vertexStride = positionOffset + 6;
        var vertexBufferSize = (vertexStride * 3 + 3) & ~3;
        var data = new byte[vertexBufferOffset + vertexBufferSize];

        BinaryPrimitives.WriteUInt32LittleEndian(data, PspGeMeshFile.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x08), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x14), 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x18), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20), checked((uint)vertexBufferOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x24), checked((uint)vertexBufferSize));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x2C), displayListOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x30), checked((uint)displayListSize));

        var commandOffset = displayListOffset;
        if (addUnrelatedCalls)
        {
            WriteCommand(data, commandOffset, 0x0A, 0x123); // Unrelated CALL before palette setup.
            commandOffset += sizeof(uint);
        }

        WriteCommand(data, commandOffset, 0x2A, 0); // BONEMATRIXNUMBER 0
        commandOffset += sizeof(uint);
        foreach (var joint in joints)
        {
            WriteCommand(data, commandOffset, 0x0A, checked((uint)(joint * 0x40)));
            commandOffset += sizeof(uint);
        }

        var vertexType = 0x033Au | checked((uint)(joints.Length - 1) << 14);
        WriteCommand(data, commandOffset, 0x12, vertexType);
        commandOffset += sizeof(uint);
        WriteCommand(data, commandOffset, 0x04, (3u << 16) | 3u);
        commandOffset += sizeof(uint);
        if (addUnrelatedCalls)
        {
            WriteCommand(data, commandOffset, 0x0A, 0x123); // Unrelated CALL after the draw.
            commandOffset += sizeof(uint);
        }

        WriteCommand(data, commandOffset, 0xFF, 0);
        commandOffset += sizeof(uint);
        WriteCommand(data, commandOffset, 0x0B, 0);

        WriteWeightedVertex(data, vertexBufferOffset, rawWeights, texCoordOffset, colorOffset,
            normalOffset, positionOffset, 0, 0, 0);
        WriteWeightedVertex(data, vertexBufferOffset + vertexStride, rawWeights, texCoordOffset, colorOffset,
            normalOffset, positionOffset, 16, 0, 0);
        WriteWeightedVertex(data, vertexBufferOffset + vertexStride * 2, rawWeights, texCoordOffset, colorOffset,
            normalOffset, positionOffset, 0, 0, 16);
        return data;
    }

    private static void WriteWeightedVertex(
        byte[] data,
        int offset,
        byte[] rawWeights,
        int texCoordOffset,
        int colorOffset,
        int normalOffset,
        int positionOffset,
        short x,
        short y,
        short z)
    {
        rawWeights.CopyTo(data, offset);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + texCoordOffset), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + texCoordOffset + 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + colorOffset), 0xFFFF);
        data[offset + normalOffset] = 0;
        data[offset + normalOffset + 1] = 0;
        data[offset + normalOffset + 2] = 127;
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + positionOffset), x);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + positionOffset + 2), y);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + positionOffset + 4), z);
    }

    private static Ps2Skeleton CreateIdentitySkeleton(int boneCount)
    {
        return new Ps2Skeleton
        {
            Version = 2,
            Flags = 0,
            Bones = Enumerable.Range(0, boneCount)
                .Select(static index => new Ps2Bone
                {
                    NameChecksum = checked((uint)(index + 1)),
                    ParentChecksum = 0,
                    FlipChecksum = 0,
                    ParentIndex = -1,
                    LocalRotation = Quaternion.Identity,
                    LocalTranslation = Vector3.Zero,
                    InverseBindMatrix = Matrix4x4.Identity
                })
                .ToArray()
        };
    }

    private static byte[] ReadGlbJson(byte[] glb)
    {
        var jsonLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12)));
        return glb.AsSpan(20, jsonLength).ToArray();
    }

    private static void WriteVertex(byte[] data, int offset, short x, short y, short z)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), 0xFFFF);
        data[offset + 2] = 0;
        data[offset + 3] = 0;
        data[offset + 4] = 127;
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 6), x);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 8), y);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 10), z);
    }

    private static void WriteCommand(byte[] data, int offset, byte command, uint argument)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(offset),
            ((uint)command << 24) | (argument & 0x00FFFFFF));
    }
}