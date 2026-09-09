using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Wgt;

namespace NeversoftMultitool.Tests.Core.Formats.Wgt;

public sealed class CutsceneWeightMapFileTests(TestPaths paths)
{
    private const string ThugPs2Build = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string Thug2Ps2Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string Thug2XboxBuild = "Tony Hawk's Underground 2 (2004-10-4, Xbox - Final)";

    private static readonly byte[] SyntheticV1 = Convert.FromHexString(
        "0100000002000000" +
        "0000803F00000000000000000000803E0000403F00000000" +
        "1D00FF1E1F00");

    // v2 stores three structure-of-array lanes: 2 x opaque u32, 2 x 3 floats,
    // then 2 x 3 signed bone indices. Total size is 8 + 19 * vertexCount.
    private static readonly byte[] SyntheticV2 = Convert.FromHexString(
        "0200000002000000" +
        "67452301EFCDAB89" +
        "0000803F00000000000000000000803E0000403F00000000" +
        "1D00FF1E1F00");

    private static readonly byte[] HashSeparator = [0];

    [Theory]
    [InlineData(CutsceneWeightMapPlatform.Ps2)]
    [InlineData(CutsceneWeightMapPlatform.Xbox)]
    public void Parse_Version1_PreservesRawWeightAndSignedIndexTriples(
        CutsceneWeightMapPlatform platform)
    {
        var document = CutsceneWeightMapFile.Parse(SyntheticV1, platform);

        Assert.Equal(platform, document.Platform);
        Assert.Equal(1u, document.Version);
        Assert.Equal(38, document.SerializedSize);
        Assert.Equal("E9A0A192D253D1DFA6539840BCBDC5A7D6C607C8B4D279532702ED640CCAB191",
            document.SerializedSha256);
        Assert.Equal(2, document.Vertices.Length);

        Assert.Equal([1f, 0f, 0f], document.Vertices[0].Weights);
        Assert.Equal(new sbyte[] { 29, 0, -1 }, document.Vertices[0].BoneIndices);
        Assert.Null(document.Vertices[0].Version2UnknownLeadingRawWord);
        Assert.Equal([0.25f, 0.75f, 0f], document.Vertices[1].Weights);
        Assert.Equal(new sbyte[] { 30, 31, 0 }, document.Vertices[1].BoneIndices);
        Assert.Null(document.Vertices[1].Version2UnknownLeadingRawWord);
    }

    [Fact]
    public void Parse_Version2Ps2_PreservesOpaqueWordsAndExistingWeightIndexTriples()
    {
        var document = CutsceneWeightMapFile.Parse(
            SyntheticV2, CutsceneWeightMapPlatform.Ps2);

        Assert.Equal(CutsceneWeightMapPlatform.Ps2, document.Platform);
        Assert.Equal(2u, document.Version);
        Assert.Equal(46, document.SerializedSize);
        Assert.Equal("0569BD8FAA2A2C64E066FE01A7C37B6621EA52A19215FC4D7A3B84357F5A55C1",
            document.SerializedSha256);
        Assert.Equal(2, document.Vertices.Length);

        Assert.Equal(0x01234567u, document.Vertices[0].Version2UnknownLeadingRawWord);
        Assert.Equal([1f, 0f, 0f], document.Vertices[0].Weights);
        Assert.Equal(new sbyte[] { 29, 0, -1 }, document.Vertices[0].BoneIndices);
        Assert.Equal(0x89ABCDEFu, document.Vertices[1].Version2UnknownLeadingRawWord);
        Assert.Equal([0.25f, 0.75f, 0f], document.Vertices[1].Weights);
        Assert.Equal(new sbyte[] { 30, 31, 0 }, document.Vertices[1].BoneIndices);
    }

    [Theory]
    [InlineData(CutsceneWeightMapPlatform.Ps2)]
    [InlineData(CutsceneWeightMapPlatform.Xbox)]
    public void Parse_EmptyVersion1Header_PreservesExplicitPlatform(
        CutsceneWeightMapPlatform platform)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 1);

        var document = CutsceneWeightMapFile.Parse(data, platform);

        Assert.Equal(platform, document.Platform);
        Assert.Empty(document.Vertices);
    }

    [Fact]
    public void Parse_EmptyVersion2Ps2Header_IsAccepted()
    {
        var data = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);

        var document = CutsceneWeightMapFile.Parse(data, CutsceneWeightMapPlatform.Ps2);

        Assert.Equal(2u, document.Version);
        Assert.Equal(8, document.SerializedSize);
        Assert.Empty(document.Vertices);
    }

    [Fact]
    public void Parse_RejectsWrongVersionNegativeCountNonExactEofNonFiniteAndUnknownPlatform()
    {
        Assert.Throws<InvalidDataException>(() => CutsceneWeightMapFile.Parse(
            SyntheticV1.AsSpan(0, 7), CutsceneWeightMapPlatform.Ps2));

        var unknownVersion = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(unknownVersion, 3);
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(unknownVersion, CutsceneWeightMapPlatform.Ps2));

        var negativeCount = (byte[])SyntheticV1.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(negativeCount.AsSpan(4), -1);
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(negativeCount, CutsceneWeightMapPlatform.Ps2));

        Assert.Throws<InvalidDataException>(() => CutsceneWeightMapFile.Parse(
            [.. SyntheticV1, 0], CutsceneWeightMapPlatform.Ps2));
        Assert.Throws<InvalidDataException>(() => CutsceneWeightMapFile.Parse(
            SyntheticV1.AsSpan(0, SyntheticV1.Length - 1), CutsceneWeightMapPlatform.Ps2));

        var nonFinite = (byte[])SyntheticV1.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(
            nonFinite.AsSpan(8), BitConverter.SingleToInt32Bits(float.NaN));
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(nonFinite, CutsceneWeightMapPlatform.Xbox));

        var impossibleCount = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(impossibleCount, 1);
        BinaryPrimitives.WriteInt32LittleEndian(impossibleCount.AsSpan(4), int.MaxValue);
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(impossibleCount, CutsceneWeightMapPlatform.Ps2));

        Assert.Throws<ArgumentOutOfRangeException>(() => CutsceneWeightMapFile.Parse(
            SyntheticV1, (CutsceneWeightMapPlatform)99));
    }

    [Fact]
    public void Parse_Version2_RejectsXboxNegativeOrUnreasonableCountsNonExactEofAndNonFiniteWeights()
    {
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(SyntheticV2, CutsceneWeightMapPlatform.Xbox));

        var negativeCount = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(negativeCount, 2);
        BinaryPrimitives.WriteInt32LittleEndian(negativeCount.AsSpan(4), -1);
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(negativeCount, CutsceneWeightMapPlatform.Ps2));

        var unreasonableCount = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(unreasonableCount, 2);
        BinaryPrimitives.WriteInt32LittleEndian(unreasonableCount.AsSpan(4), int.MaxValue);
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(unreasonableCount, CutsceneWeightMapPlatform.Ps2));

        Assert.Throws<InvalidDataException>(() => CutsceneWeightMapFile.Parse(
            SyntheticV2.AsSpan(0, SyntheticV2.Length - 1), CutsceneWeightMapPlatform.Ps2));
        Assert.Throws<InvalidDataException>(() => CutsceneWeightMapFile.Parse(
            [.. SyntheticV2, 0], CutsceneWeightMapPlatform.Ps2));

        var nonFinite = (byte[])SyntheticV2.Clone();
        const int version2WeightLaneOffset = 8 + 2 * sizeof(uint);
        BinaryPrimitives.WriteInt32LittleEndian(
            nonFinite.AsSpan(version2WeightLaneOffset),
            BitConverter.SingleToInt32Bits(float.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapFile.Parse(nonFinite, CutsceneWeightMapPlatform.Ps2));
    }

    [Fact]
    public void Serialize_SchemaV1PinsMetadataOnlyBoundaryAndRawTriples()
    {
        var document = CutsceneWeightMapFile.Parse(SyntheticV1, CutsceneWeightMapPlatform.Ps2);

        using var json = JsonDocument.Parse(
            CutsceneWeightMapJsonExporter.Serialize("foo.wgt.ps2", document));
        var root = json.RootElement;
        Assert.Equal("neversoft.wgt.meshScaling", root.GetProperty("schema").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("foo.wgt.ps2", root.GetProperty("source").GetString());
        Assert.Equal("ps2", root.GetProperty("platform").GetString());
        Assert.Equal("littleEndian", root.GetProperty("byteOrder").GetString());
        Assert.Equal(38, root.GetProperty("serializedSize").GetInt32());
        Assert.Equal(document.SerializedSha256, root.GetProperty("serializedSha256").GetString());
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(2, root.GetProperty("vertexCount").GetInt32());
        Assert.Equal("notApplied", root.GetProperty("geometryApplicationStatus").GetString());

        var vertices = root.GetProperty("vertices");
        Assert.Equal(2, vertices.GetArrayLength());
        Assert.Equal([1f, 0f, 0f],
            vertices[0].GetProperty("weights").EnumerateArray().Select(static value => value.GetSingle()));
        Assert.Equal([29, 0, -1],
            vertices[0].GetProperty("boneIndices").EnumerateArray().Select(static value => value.GetInt32()));
        Assert.False(vertices[0].TryGetProperty("version2UnknownLeadingRawWord", out _));
    }

    [Fact]
    public void Serialize_Version2PinsRawWordsAndInspectionOnlyGeometryBoundary()
    {
        var document = CutsceneWeightMapFile.Parse(SyntheticV2, CutsceneWeightMapPlatform.Ps2);

        using var json = JsonDocument.Parse(
            CutsceneWeightMapJsonExporter.Serialize("foo.wgt.ps2", document));
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("foo.wgt.ps2", root.GetProperty("source").GetString());
        Assert.Equal("ps2", root.GetProperty("platform").GetString());
        Assert.Equal("littleEndian", root.GetProperty("byteOrder").GetString());
        Assert.Equal(46, root.GetProperty("serializedSize").GetInt32());
        Assert.Equal(document.SerializedSha256, root.GetProperty("serializedSha256").GetString());
        Assert.Equal(2, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(2, root.GetProperty("vertexCount").GetInt32());
        Assert.Equal("notApplied", root.GetProperty("geometryApplicationStatus").GetString());

        var vertices = root.GetProperty("vertices");
        Assert.Equal("0x01234567",
            vertices[0].GetProperty("version2UnknownLeadingRawWord").GetString());
        Assert.Equal([1f, 0f, 0f],
            vertices[0].GetProperty("weights").EnumerateArray().Select(static value => value.GetSingle()));
        Assert.Equal([29, 0, -1],
            vertices[0].GetProperty("boneIndices").EnumerateArray().Select(static value => value.GetInt32()));
        Assert.Equal("0x89ABCDEF",
            vertices[1].GetProperty("version2UnknownLeadingRawWord").GetString());
        Assert.Equal([0.25f, 0.75f, 0f],
            vertices[1].GetProperty("weights").EnumerateArray().Select(static value => value.GetSingle()));
        Assert.Equal([30, 31, 0],
            vertices[1].GetProperty("boneIndices").EnumerateArray().Select(static value => value.GetInt32()));
    }

    [Fact]
    public void Serialize_RejectsVersionSpecificRawWordContractViolations()
    {
        var missingV2RawWord = new CutsceneWeightMapDocument
        {
            Platform = CutsceneWeightMapPlatform.Ps2,
            Version = 2,
            SerializedSize = 27,
            SerializedSha256 = new string('0', 64),
            Vertices = [new CutsceneWeightMapVertex(1, 0, 0, 29, 0, 0)]
        };
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapJsonExporter.Serialize("bad.wgt.ps2", missingV2RawWord));

        var unexpectedV1RawWord = new CutsceneWeightMapDocument
        {
            Platform = CutsceneWeightMapPlatform.Ps2,
            Version = 1,
            SerializedSize = 23,
            SerializedSha256 = new string('0', 64),
            Vertices =
            [
                new CutsceneWeightMapVertex(1, 0, 0, 29, 0, 0)
                {
                    Version2UnknownLeadingRawWord = 0
                }
            ]
        };
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapJsonExporter.Serialize("bad.wgt.ps2", unexpectedV1RawWord));

        var xboxV2 = CutsceneWeightMapFile.Parse(SyntheticV2, CutsceneWeightMapPlatform.Ps2);
        var relabeledXboxV2 = new CutsceneWeightMapDocument
        {
            Platform = CutsceneWeightMapPlatform.Xbox,
            Version = xboxV2.Version,
            SerializedSize = xboxV2.SerializedSize,
            SerializedSha256 = xboxV2.SerializedSha256,
            Vertices = xboxV2.Vertices
        };
        Assert.Throws<InvalidDataException>(() =>
            CutsceneWeightMapJsonExporter.Serialize("bad.wgt.xbx", relabeledXboxV2));
    }

    [Fact]
    public void Write_InvalidDocumentDoesNotReplaceExistingOutput()
    {
        var output = Path.Combine(Path.GetTempPath(), $"nmt-wgt-export-{Guid.NewGuid():N}.json");
        const string sentinel = "keep-existing-output";
        File.WriteAllText(output, sentinel);
        try
        {
            var invalid = new CutsceneWeightMapDocument
            {
                Platform = CutsceneWeightMapPlatform.Ps2,
                Version = 1,
                SerializedSize = SyntheticV1.Length,
                SerializedSha256 = new string('0', 64),
                Vertices = [new CutsceneWeightMapVertex(float.PositiveInfinity, 0, 0, 29, 0, 0)]
            };

            Assert.Throws<InvalidDataException>(() =>
                CutsceneWeightMapJsonExporter.Write(output, "bad.wgt.ps2", invalid));
            Assert.Equal(sentinel, File.ReadAllText(output));
        }
        finally
        {
            if (File.Exists(output))
            {
                File.Delete(output);
            }
        }
    }

    [Fact]
    public void Parse_RepresentativePs2AndXboxFiles_MatchesPinnedRuntimeOracle()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds not available");

        var ps2Path = Path.Combine(paths.SampleBuildsDir!, ThugPs2Build,
            "SKATE5", "Models", "Cutscenes", "Head_cas_female01.wgt.ps2");
        var xboxPath = Path.Combine(paths.SampleBuildsDir!, Thug2XboxBuild,
            "data", "models", "Cutscenes", "Head_cas_female01.wgt.xbx");
        Assert.SkipWhen(!File.Exists(ps2Path) || !File.Exists(xboxPath),
            "Representative WGT fixtures are not available");

        var ps2 = CutsceneWeightMapFile.Parse(
            File.ReadAllBytes(ps2Path), CutsceneWeightMapPlatform.Ps2);
        Assert.Equal(18878, ps2.SerializedSize);
        Assert.Equal("924D897B50E6891F96D48D49A0E2CFCDD594D76C87189290F1809CF047093A4F",
            ps2.SerializedSha256);
        Assert.Equal(1258, ps2.Vertices.Length);
        Assert.Equal(0.829876f, ps2.Vertices[0].Weight0, 0.000001f);
        Assert.Equal(0.170124f, ps2.Vertices[0].Weight1, 0.000001f);
        Assert.Equal(new sbyte[] { 30, 31, 0 }, ps2.Vertices[0].BoneIndices);

        var xbox = CutsceneWeightMapFile.Parse(
            File.ReadAllBytes(xboxPath), CutsceneWeightMapPlatform.Xbox);
        Assert.Equal(16553, xbox.SerializedSize);
        Assert.Equal("D0FC431EB619F5F790B5E4721253B538AB29DBDFF6CC89B16F60189EFD082FE8",
            xbox.SerializedSha256);
        Assert.Equal(1103, xbox.Vertices.Length);
        Assert.Equal([0.5f, 0.5f, 0f], xbox.Vertices[0].Weights);
        Assert.Equal(new sbyte[] { 27, 28, 0 }, xbox.Vertices[0].BoneIndices);
    }

    [CorpusFact]
    public void TypedLooseCorpus_AcceptsSupportedCompiledLayoutsAndPinsEachVersion()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var root = paths.SampleBuildsDir!;
        var bareAuthoringFiles = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(8, bareAuthoringFiles.Length);
        foreach (var path in bareAuthoringFiles)
        {
            var data = File.ReadAllBytes(path);
            Assert.True(data.Length >= 4);
            var count = BinaryPrimitives.ReadInt32LittleEndian(data);
            Assert.True(count >= 0);
            Assert.Equal(checked(4L + 24L * count), data.Length);
            Assert.Throws<InvalidDataException>(() =>
                CutsceneWeightMapFile.Parse(data, CutsceneWeightMapPlatform.Ps2));
        }

        Assert.Empty(Directory.EnumerateFiles(root, "*.wgt.ngc", SearchOption.AllDirectories));

        var files = Directory.EnumerateFiles(root, "*.wgt.ps2", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(root, "*.wgt.xbx", SearchOption.AllDirectories))
            .Select(path => new WgtCorpusFile(
                path,
                Path.GetRelativePath(root, path).Replace('/', '\\'),
                path.EndsWith(".wgt.ps2", StringComparison.OrdinalIgnoreCase)
                    ? CutsceneWeightMapPlatform.Ps2
                    : CutsceneWeightMapPlatform.Xbox))
            .OrderBy(static file => file.RelativeWindowsPath, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(20, files.Length);
        using var version1PathContentHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var version1ConcatenatedContentHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var version2PathContentHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var version2ConcatenatedContentHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var version1Accepted = 0;
        var version2Accepted = 0;
        var ps2Accepted = 0;
        var xboxAccepted = 0;
        long version1ByteCount = 0;
        long version2ByteCount = 0;
        long version1VertexCount = 0;
        long version2VertexCount = 0;
        var version1UniquePayloads = new HashSet<string>(StringComparer.Ordinal);
        var version2UniquePayloads = new HashSet<string>(StringComparer.Ordinal);
        var uniquePayloads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file.Path);
            var document = CutsceneWeightMapFile.Parse(data, file.Platform);
            var normalizedPath = file.RelativeWindowsPath.Replace('\\', '/');
            var payloadSha256 = SHA256.HashData(data);

            if (document.Version == 1)
            {
                version1Accepted++;
                version1ByteCount += data.Length;
                version1VertexCount += document.Vertices.Length;
                version1UniquePayloads.Add(document.SerializedSha256);
                Assert.Equal(checked(8L + 15L * document.Vertices.Length), data.Length);
                Assert.All(document.Vertices,
                    static vertex => Assert.Null(vertex.Version2UnknownLeadingRawWord));

                version1PathContentHash.AppendData(Encoding.UTF8.GetBytes(normalizedPath));
                version1PathContentHash.AppendData(HashSeparator);
                version1PathContentHash.AppendData(payloadSha256);
                version1ConcatenatedContentHash.AppendData(data);
            }
            else
            {
                Assert.Equal(2u, document.Version);
                Assert.Equal(CutsceneWeightMapPlatform.Ps2, file.Platform);
                version2Accepted++;
                version2ByteCount += data.Length;
                version2VertexCount += document.Vertices.Length;
                version2UniquePayloads.Add(document.SerializedSha256);
                Assert.Equal(checked(8L + 19L * document.Vertices.Length), data.Length);
                Assert.All(document.Vertices, static vertex =>
                    Assert.True(vertex.Version2UnknownLeadingRawWord is not null));

                version2PathContentHash.AppendData(Encoding.UTF8.GetBytes(normalizedPath));
                version2PathContentHash.AppendData(HashSeparator);
                version2PathContentHash.AppendData(payloadSha256);
                version2ConcatenatedContentHash.AppendData(data);
            }

            if (file.Platform == CutsceneWeightMapPlatform.Ps2)
            {
                ps2Accepted++;
            }
            else
            {
                xboxAccepted++;
            }

            uniquePayloads.Add(document.SerializedSha256);
        }

        // The original version-1 oracle stays independently pinned as version 2 joins it.
        Assert.Equal(12, version1Accepted);
        Assert.Equal(219126, version1ByteCount);
        Assert.Equal(14602, version1VertexCount);
        Assert.Equal(8, version1UniquePayloads.Count);
        Assert.Equal("718F40AC62F4873ADF8BA77612568B1BFFD987C0D83EC0DBBE56B4FCCBF177AC",
            Convert.ToHexString(version1PathContentHash.GetHashAndReset()));
        Assert.Equal("F08B803965E3C620BDBA34B5BDEF951960BC7586A26B8FEAF1E110BF4190B15E",
            Convert.ToHexString(version1ConcatenatedContentHash.GetHashAndReset()));

        // Four THUG2 PS2 and four physically loose Remix files carry the PS2 v2 layout.
        Assert.Equal(8, version2Accepted);
        Assert.Equal(130860, version2ByteCount);
        Assert.Equal(6884, version2VertexCount);
        Assert.Equal(6, version2UniquePayloads.Count);
        Assert.Equal("46C9D3440D640A36D1EC8E8D39D1D6DC4C029ED882B41480824F7AE3F0D10771",
            Convert.ToHexString(version2PathContentHash.GetHashAndReset()));
        Assert.Equal("F0214B898F39E2E2CCE8F5FB556C2D7215DE1694D0ED7E7D24B43C7A01504C1D",
            Convert.ToHexString(version2ConcatenatedContentHash.GetHashAndReset()));

        Assert.Equal(files.Length, version1Accepted + version2Accepted);
        Assert.Equal(12, ps2Accepted);
        Assert.Equal(8, xboxAccepted);
        Assert.Equal(14, uniquePayloads.Count);
    }

    [CorpusFact]
    public void Version2Members_Thug2Ps2CutCorpus_ParseStrictlyAndMatchLoosePayloads()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var loosePaths = paths.FindSampleFiles(Thug2Ps2Build, "*.wgt.ps2")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(4, loosePaths.Length);

        var loosePayloadSha256 = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in loosePaths)
        {
            var document = CutsceneWeightMapFile.Parse(
                File.ReadAllBytes(path), CutsceneWeightMapPlatform.Ps2);
            Assert.Equal(2u, document.Version);
            loosePayloadSha256.Add(document.SerializedSha256);
        }

        Assert.Equal(4, loosePayloadSha256.Count);

        var cutPaths = paths.FindSampleFiles(Thug2Ps2Build, "*.cut.ps2")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(43, cutPaths.Length);

        var containersWithWgt = 0;
        var memberCount = 0;
        long byteCount = 0;
        long vertexCount = 0;
        var uniquePayloads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cutPath in cutPaths)
        {
            Assert.True(CutArchive.IsCut(cutPath), $"CUT probe rejected {cutPath}");
            var entries = CutArchive.GetFileList(cutPath);
            var wgtEntries = entries
                .Where(static entry =>
                    entry.Name.EndsWith(".wgt.ps2", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.DoesNotContain(entries, static entry =>
                (entry.Name.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase)
                 || entry.Name.Contains(".wgt.", StringComparison.OrdinalIgnoreCase))
                && !entry.Name.EndsWith(".wgt.ps2", StringComparison.OrdinalIgnoreCase));
            if (wgtEntries.Length == 0)
            {
                continue;
            }

            containersWithWgt++;
            var data = File.ReadAllBytes(cutPath);
            foreach (var entry in wgtEntries)
            {
                var payload = data.AsSpan(
                    checked((int)entry.Offset), checked((int)entry.Size));
                var document = CutsceneWeightMapFile.Parse(
                    payload, CutsceneWeightMapPlatform.Ps2);

                Assert.Equal(2u, document.Version);
                Assert.Equal(checked(8L + 19L * document.Vertices.Length), entry.Size);
                Assert.All(document.Vertices, static vertex =>
                    Assert.True(vertex.Version2UnknownLeadingRawWord is not null));
                Assert.True(loosePayloadSha256.Contains(document.SerializedSha256),
                    $"CUT WGT payload {document.SerializedSha256} has no THUG2 PS2 loose-file oracle");

                uniquePayloads.Add(document.SerializedSha256);
                memberCount++;
                byteCount += entry.Size;
                vertexCount += document.Vertices.Length;
            }
        }

        Assert.Equal(10, containersWithWgt);
        Assert.Equal(40, memberCount);
        Assert.Equal(654300, byteCount);
        Assert.Equal(34420, vertexCount);
        Assert.Equal(4, uniquePayloads.Count);
    }

    private readonly record struct WgtCorpusFile(
        string Path,
        string RelativeWindowsPath,
        CutsceneWeightMapPlatform Platform);
}