using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Xbox 360 / PS3 scene files (derived 2026-08-28). The container is the THAW
///     layout read big-endian behind a repeating FAAABACA sentinel, but every inner
///     struct has its own next-gen size and the vertex/index pointers land on a
///     20-byte GPU descriptor with the data at descriptor+20.
///     <para>
///         The load-bearing check here is the cross-platform one: the same asset
///         ships on GameCube, whose GX display-list reader shares no code with this
///         parser, so agreement on vertex count, triangle count and every position
///         cannot happen by accident.
///     </para>
/// </summary>
public class NextGenSceneFileTests(TestPaths paths)
{
    private const string ThawX360 = "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";
    private const string ThawGc = "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";
    private const string P8X360 = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
    private const string ProvingGroundX360 = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
    private const string P8Ps3 = "Tony Hawk's Project 8 (2006-10-5, PS3 - Final)";
    private const string PgPs3 = "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)";
    private const int SyntheticMaterial = 0x30;
    private const int SyntheticScene = 0x214;
    private const int SyntheticSector = SyntheticScene + 0xA0;
    private const int SyntheticGeom = SyntheticScene + 0xE0;
    private const int SyntheticMesh = SyntheticScene + 0x170;
    private const int SyntheticAttributeDescriptor = SyntheticScene + 0x300;
    private const int SyntheticIndexDescriptor = SyntheticScene + 0x380;
    private const int SyntheticPositionDescriptor = SyntheticScene + 0x400;

    /// <summary>
    ///     Both games ship a cutscene of this name in dozens of pak directories, so
    ///     these tests address one asset by its full relative path. Looking it up by
    ///     bare filename resolves to whichever copy the index happened to keep last,
    ///     which differs between the two builds and silently compares two unrelated
    ///     scenes.
    /// </summary>
    private const string SharedCutscene =
        @"DATA\COMPRESSED\CUTSCENES\bam_mugging_main.pak\cutscene.skin.xen";

    private string? SampleFile(string buildName, string relativePath)
    {
        if (paths.SampleBuildsDir is null)
        {
            return null;
        }

        var path = Path.Combine(paths.SampleBuildsDir, buildName, relativePath);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    ///     Builds the smallest header the detector should accept: the repeating
    ///     sentinel, a material-list size, and the 0xBABEFACE sentinel with its pad,
    ///     all big-endian.
    /// </summary>
    private static byte[] MinimalHeader(bool bigEndian = true)
    {
        var data = new byte[0x80];
        for (var o = 4; o < 32; o += 4)
        {
            data[o] = 0xFA;
            data[o + 1] = 0xAA;
            data[o + 2] = 0xBA;
            data[o + 3] = 0xCA;
        }

        Write(0x24, 0x20); // material list size -> afterMaterials 0x40
        Write(0x40, 0xBABEFACE);
        Write(0x44, 0); // pad -> scene at 0x48
        return data;

        void Write(int offset, uint value)
        {
            var span = data.AsSpan(offset);
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(span, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span, value);
            }
        }
    }

    private static byte[] SyntheticThawXenSkin()
    {
        var data = new byte[SyntheticScene + 0x700];
        for (var o = 4; o < 32; o += 4)
        {
            WriteUInt32(data, o, 0xFAAABACA);
        }

        // Exact THAW Xen material header: v3, 0x10-byte pre-header, one
        // fixed 0x1DC-byte record, then BABEFACE and a zero-byte pad.
        data[0x20] = 3;
        data[0x21] = 0x10;
        WriteUInt16(data, 0x22, 1);
        WriteUInt32(data, 0x24, 0x1EC);
        WriteUInt32(data, 0x28, 0x10);
        WriteUInt32(data, 0x2C, uint.MaxValue);

        WriteUInt32(data, SyntheticMaterial, 0x89ABCDEF);
        WriteUInt32(data, SyntheticMaterial + 0x04, 0x10203040);
        WriteUInt32(data, SyntheticMaterial + 0x08, 3);
        WriteUInt32(data, SyntheticMaterial + 0x0C, 0xAA01CCDD);
        WriteUInt32(data, SyntheticMaterial + 0x10, 0x7F00DEAD);
        WriteUInt32(data, SyntheticMaterial + 0x2C, 0x3F800000);

        // Source slots 0 and 2 are role-zero color passes. Slot 1 is an
        // auxiliary role and must remain metadata-only alongside slot 2.
        WriteUInt32(data, SyntheticMaterial + 0x40, 0x00001024);
        WriteUInt32(data, SyntheticMaterial + 0x44, 0x00011024);
        WriteUInt32(data, SyntheticMaterial + 0x48, 0x00000024);
        WriteUInt32(data, SyntheticMaterial + 0x58, 0x11111111);
        WriteUInt32(data, SyntheticMaterial + 0x5C, 0x22222222);
        WriteUInt32(data, SyntheticMaterial + 0x60, 0x33333333);
        WriteMaterialColor(data, 0, 0.5f, 0.25f, 0.75f, 0.125f);
        WriteMaterialColor(data, 1, 0.1f, 0.2f, 0.3f, 0.4f);
        WriteMaterialColor(data, 2, 0.75f, 0.5f, 0.25f, 0f);
        WriteUInt32(data, SyntheticMaterial + 0xD0, 0x00000005);
        WriteUInt32(data, SyntheticMaterial + 0xD4, 0xABCD0006);
        WriteUInt32(data, SyntheticMaterial + 0xD8, 0x12345678);
        WriteUInt32(data, SyntheticMaterial + 0xE8, 0x00010000);
        WriteUInt32(data, SyntheticMaterial + 0xEC, 0x00000001);
        WriteUInt32(data, SyntheticMaterial + 0xF0, 0x00010001);

        WriteUInt32(data, 0x20C, 0xBABEFACE);
        WriteUInt32(data, 0x210, 0);

        WriteUInt32(data, SyntheticScene + 0x78, 1);
        WriteUInt32(data, SyntheticScene + 0x7C, 0xA0);
        WriteUInt32(data, SyntheticScene + 0x80, 0xE0);
        WriteUInt32(data, SyntheticScene + 0x8C, 0x170);

        WriteUInt32(data, SyntheticSector + 4, 0x12345678);
        WriteUInt32(data, SyntheticSector + 0x1C, 0x10);
        WriteUInt32(data, SyntheticGeom + 0x5C, 1);

        WriteSingle(data, SyntheticMesh + 4, 0.5f);
        WriteSingle(data, SyntheticMesh + 8, 0.5f);
        WriteSingle(data, SyntheticMesh + 12, 0f);
        WriteSingle(data, SyntheticMesh + 0x10, 1f);
        WriteUInt32(data, SyntheticMesh + 0x14, 0x89ABCDEF);
        data[SyntheticMesh + 0x18] = 0x14;
        data[SyntheticMesh + 0x19] = 0x18;
        data[SyntheticMesh + 0x1A] = 0x20;
        data[SyntheticMesh + 0x1B] = 0x1C;
        WriteUInt16(data, SyntheticMesh + 0x20, 4);
        WriteUInt16(data, SyntheticMesh + 0x22, 4);
        WriteUInt32(data, SyntheticMesh + 0x50, 0x300);
        WriteUInt32(data, SyntheticMesh + 0x5C, 48);
        data[SyntheticMesh + 0x6E] = 12;
        WriteUInt32(data, SyntheticMesh + 0x70, 0x380);
        WriteUInt32(data, SyntheticMesh + 0x74, 0x400);

        var attribute = SyntheticAttributeDescriptor + 20;
        for (var i = 0; i < 4; i++)
        {
            data[attribute] = (byte)(10 + i);
            data[attribute + 1] = (byte)(20 + i);
            data[attribute + 2] = (byte)(30 + i);
            data[attribute + 3] = 128;
            WriteSingle(data, attribute + 4, i + 0.25f);
            WriteSingle(data, attribute + 8, i + 0.5f);
            attribute += 12;
        }

        var index = SyntheticIndexDescriptor + 20;
        WriteUInt16(data, index, 0);
        WriteUInt16(data, index + 2, 1);
        WriteUInt16(data, index + 4, 2);
        WriteUInt16(data, index + 6, 3);

        for (var o = 0; o < 16; o += 4)
        {
            WriteUInt32(data, SyntheticPositionDescriptor + o, 0xCAFEBAB4);
        }

        WriteUInt32(data, SyntheticPositionDescriptor + 0x14, 2);

        var cursor = SyntheticPositionDescriptor + 0x20;
        cursor = WriteBatch(data, cursor, [1, 2, 3, 0], 0);
        cursor = WriteBatch(data, cursor, [4, 5, 6, 0], 2);
        Array.Resize(ref data, cursor);
        return data;
    }

    private static void WriteMaterialColor(
        byte[] data,
        int passIndex,
        float red,
        float green,
        float blue,
        float alpha)
    {
        var offset = SyntheticMaterial + 0x70 + passIndex * 16;
        WriteSingle(data, offset, red);
        WriteSingle(data, offset + 4, green);
        WriteSingle(data, offset + 8, blue);
        WriteSingle(data, offset + 12, alpha);
    }

    private static void AssertMaterialPass(
        ThawXenV3PassInfo pass,
        int sourceIndex,
        uint rawFlags,
        uint textureChecksum,
        Vector4 color,
        uint rawBlendWord,
        uint rawAddressingWord)
    {
        Assert.Equal(sourceIndex, pass.SourceIndex);
        Assert.Equal(rawFlags, pass.RawFlags);
        Assert.Equal(textureChecksum, pass.TextureChecksum);
        Assert.Equal(BitConverter.SingleToUInt32Bits(color.X), pass.ColorXBits);
        Assert.Equal(BitConverter.SingleToUInt32Bits(color.Y), pass.ColorYBits);
        Assert.Equal(BitConverter.SingleToUInt32Bits(color.Z), pass.ColorZBits);
        Assert.Equal(BitConverter.SingleToUInt32Bits(color.W), pass.ColorWBits);
        Assert.Equal(color, pass.Color);
        Assert.Equal(rawBlendWord, pass.RawBlendWord);
        Assert.Equal(rawAddressingWord, pass.RawAddressingWord);
        Assert.Equal((rawFlags & 0x00030000u) >> 16, pass.Role);
        Assert.Equal((rawFlags & 0x00030000u) == 0, pass.IsColorPass);
    }

    private static int WriteBatch(byte[] data, int offset, byte[] palette, int firstVertex)
    {
        WriteUInt32(data, offset, 2);
        palette.CopyTo(data, offset + 4);
        WriteUInt32(data, offset + 8, 0x00A00000);
        WriteUInt32(data, offset + 12, 0x00A00000);
        offset += 16;
        for (var i = 0; i < 2; i++)
        {
            var vertex = firstVertex + i;
            WriteSingle(data, offset, vertex & 1);
            WriteSingle(data, offset + 4, vertex >> 1);
            WriteSingle(data, offset + 8, 0f);
            WriteUInt16(data, offset + 0x0C, 13107); // lane 0 -> palette slot 1 (20%)
            WriteUInt16(data, offset + 0x0E, 32768); // lane 1 -> palette slot 0 (50%)
            WriteUInt32(data, offset + 0x10, 511u << 20);
            offset += 32;
        }

        return offset;
    }

    private static void WriteUInt32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteUInt16(byte[] data, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteSingle(byte[] data, int offset, float value)
    {
        WriteUInt32(data, offset, BitConverter.SingleToUInt32Bits(value));
    }

    [Fact]
    public void ThawXenSkin_StrictParserMergesGlobalAttributesWithPerBatchPalettes()
    {
        var data = SyntheticThawXenSkin();

        Assert.True(NextGenSceneFile.IsThawXenSkin("ped.skin.xen", data));
        Assert.False(NextGenSceneFile.IsThawXenSkin("ped.mdl.xen", data));
        var scene = NextGenSceneFile.ParseThawXenSkin("ped.skin.xen", data);
        Assert.True(Assert.Single(NextGenSceneFile.Parse(data).Sectors).IsSkinned);
        var mesh = Assert.Single(Assert.Single(scene.Sectors).Meshes);

        Assert.True(Assert.Single(scene.Sectors).IsSkinned);
        Assert.Equal(2, mesh.SourceVertexBatchCount);
        Assert.Equal(4, mesh.Vertices.Length);
        Assert.Equal([0, 1, 2, 1, 3, 2], mesh.FaceIndices);

        var first = mesh.Vertices[0];
        Assert.Equal(1, first.BoneIndex0);
        Assert.Equal(2, first.BoneIndex1);
        Assert.Equal(3, first.BoneIndex2);
        Assert.Equal(32768f / 65535f, first.BoneWeight0, 6);
        Assert.Equal(13107f / 65535f, first.BoneWeight1, 6);
        Assert.Equal(19660f / 65535f, first.BoneWeight2, 6);
        Assert.Equal(new Vector2(0.25f, 0.5f), first.TexCoord);
        Assert.Equal(new Vector4(30 / 128f, 20 / 128f, 10 / 128f, 1f), first.Color);
        Assert.Equal(Vector3.UnitZ, first.Normal);

        var third = mesh.Vertices[2];
        Assert.Equal(new Vector3(0, 1, 0), third.Position);
        Assert.Equal(4, third.BoneIndex0);
        Assert.Equal(new Vector2(2.25f, -1.5f), third.TexCoord);
    }

    [Fact]
    public void ThawXenSkin_V3MaterialProjectsOnlyBaseAndRetainsEverySourceRole()
    {
        var scene = NextGenSceneFile.ParseThawXenSkin(
            "ped.skin.xen", SyntheticThawXenSkin());

        var material = Assert.Single(scene.Materials);
        Assert.Equal(0x89ABCDEFu, material.Checksum);
        Assert.Equal(material.Checksum, material.NameChecksum);
        Assert.Equal(1, material.NumPasses);
        Assert.Equal(0, material.AlphaCutoff);
        Assert.False(material.Sorted);
        Assert.Equal(0f, material.DrawOrder);
        Assert.False(material.SingleSided);

        var projectedBase = Assert.Single(material.Passes);
        Assert.Equal(0x11111111u, projectedBase.TextureChecksum);
        Assert.Equal(0u, projectedBase.Flags);
        Assert.True(projectedBase.HasColor);
        Assert.Equal(new Vector3(0.5f, 0.25f, 0.75f), projectedBase.Color);
        Assert.Equal(0.125f, projectedBase.ColorW);
        Assert.Equal(0u, projectedBase.BlendMode);
        Assert.Equal(0u, projectedBase.FixedAlpha);
        Assert.Equal(1u, projectedBase.UAddressing);
        Assert.Equal(3u, projectedBase.VAddressing);

        var source = Assert.IsType<ThawXenV3MaterialInfo>(material.ThawXenV3);
        Assert.Equal((byte)3, source.Version);
        Assert.Equal((byte)0x10, source.HeaderSize);
        Assert.Equal(0x10203040u, source.RawNameLikeWord);
        Assert.Equal(0xAA01CCDDu, source.RawHeaderWord);
        Assert.Equal(0x7F00DEADu, source.RawAlphaWord);
        Assert.Equal(0x3F800000u, source.RawWord2C);
        Assert.Equal((byte)1, source.DoubleSidedByte);
        Assert.Equal((byte)0x7F, source.RawCutoffByte);
        Assert.True(source.CutoffEnabled);
        Assert.Equal(3, source.SourcePassCount);
        Assert.Equal(2, source.ColorPassCount);
        Assert.Equal(1, source.AuxiliaryPassCount);

        Assert.Collection(
            source.SourcePasses,
            pass => AssertMaterialPass(
                pass, 0, 0x00001024, 0x11111111,
                new Vector4(0.5f, 0.25f, 0.75f, 0.125f),
                0x00000005, 0x00010000),
            pass => AssertMaterialPass(
                pass, 1, 0x00011024, 0x22222222,
                new Vector4(0.1f, 0.2f, 0.3f, 0.4f),
                0xABCD0006, 0x00000001),
            pass => AssertMaterialPass(
                pass, 2, 0x00000024, 0x33333333,
                new Vector4(0.75f, 0.5f, 0.25f, 0f),
                0x12345678, 0x00010001));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("header size")]
    [InlineData("empty material list")]
    [InlineData("material list size")]
    [InlineData("duplicate material")]
    [InlineData("zero pass count")]
    [InlineData("overflowing pass count")]
    [InlineData("role three")]
    [InlineData("non-color base")]
    [InlineData("invalid U addressing")]
    [InlineData("invalid V addressing")]
    [InlineData("invalid double sided")]
    [InlineData("non-finite base color")]
    [InlineData("non-finite later color")]
    [InlineData("unresolved material")]
    public void ThawXenSkin_StrictParserRejectsMalformedV3Materials(string mutation)
    {
        var data = SyntheticThawXenSkin();
        switch (mutation)
        {
            case "version":
                data[0x20] = 2;
                break;
            case "header size":
                data[0x21] = 0x0F;
                break;
            case "empty material list":
                WriteUInt16(data, 0x22, 0);
                break;
            case "material list size":
                // Preserve the resolved scene offset so this reaches the v3
                // list-size guard rather than failing outer-container detection.
                WriteUInt32(data, 0x24, 0x1E8);
                WriteUInt32(data, 0x208, 0xBABEFACE);
                WriteUInt32(data, 0x20C, 4);
                break;
            case "duplicate material":
                {
                    const int recordSize = 0x1DC;
                    const int oldSentinel = 0x20C;
                    const int newSentinel = oldSentinel + recordSize;
                    var expanded = new byte[data.Length + recordSize];
                    Array.Copy(data, 0, expanded, 0, oldSentinel);
                    Array.Copy(data, SyntheticMaterial, expanded, oldSentinel, recordSize);
                    Array.Copy(data, oldSentinel, expanded, newSentinel,
                        data.Length - oldSentinel);
                    data = expanded;
                    WriteUInt16(data, 0x22, 2);
                    WriteUInt32(data, 0x24, 0x3C8);
                    break;
                }
            case "zero pass count":
                WriteUInt32(data, SyntheticMaterial + 0x08, 0);
                break;
            case "overflowing pass count":
                WriteUInt32(data, SyntheticMaterial + 0x08, 7);
                break;
            case "role three":
                WriteUInt32(data, SyntheticMaterial + 0x40, 0x00030024);
                break;
            case "non-color base":
                WriteUInt32(data, SyntheticMaterial + 0x40, 0x00010024);
                break;
            case "invalid U addressing":
                WriteUInt32(data, SyntheticMaterial + 0xE8, 0x00000002);
                break;
            case "invalid V addressing":
                WriteUInt32(data, SyntheticMaterial + 0xE8, 0x00020000);
                break;
            case "invalid double sided":
                data[SyntheticMaterial + 0x0D] = 2;
                break;
            case "non-finite base color":
                WriteUInt32(data, SyntheticMaterial + 0x70, 0x7FC00000);
                break;
            case "non-finite later color":
                WriteUInt32(data, SyntheticMaterial + 0x70 + 2 * 16 + 12, 0x7F800000);
                break;
            case "unresolved material":
                WriteUInt32(data, SyntheticMesh + 0x14, 0x76543210);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        Assert.False(NextGenSceneFile.IsThawXenSkin("ped.skin.xen", data));
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneFile.ParseThawXenSkin("ped.skin.xen", data));
    }

    [Theory]
    [InlineData("sector flag")]
    [InlineData("declaration")]
    [InlineData("attribute size")]
    [InlineData("attribute stride")]
    [InlineData("position magic")]
    [InlineData("batch total")]
    [InlineData("batch count")]
    [InlineData("palette")]
    [InlineData("batch trailer")]
    [InlineData("weight sum")]
    [InlineData("index")]
    [InlineData("topology")]
    [InlineData("pointer")]
    [InlineData("truncation")]
    public void ThawXenSkin_StrictParserRejectsMalformedStructure(string mutation)
    {
        var data = SyntheticThawXenSkin();
        switch (mutation)
        {
            case "sector flag": WriteUInt32(data, SyntheticSector + 0x1C, 0); break;
            case "declaration": data[SyntheticMesh + 0x18] = 0x0C; break;
            case "attribute size": WriteUInt32(data, SyntheticMesh + 0x5C, 47); break;
            case "attribute stride": data[SyntheticMesh + 0x6E] = 13; break;
            case "position magic": WriteUInt32(data, SyntheticPositionDescriptor, 0); break;
            case "batch total": WriteUInt32(data, SyntheticPositionDescriptor + 0x14, 1); break;
            case "batch count": WriteUInt32(data, SyntheticPositionDescriptor + 0x20, 5); break;
            case "palette": data[SyntheticPositionDescriptor + 0x27] = 1; break;
            case "batch trailer": WriteUInt32(data, SyntheticPositionDescriptor + 0x28, 1); break;
            case "weight sum":
                WriteUInt16(data, SyntheticPositionDescriptor + 0x30 + 0x0C, 40000);
                WriteUInt16(data, SyntheticPositionDescriptor + 0x30 + 0x0E, 40000);
                break;
            case "index": WriteUInt16(data, SyntheticIndexDescriptor + 20, 4); break;
            case "topology": WriteUInt16(data, SyntheticMesh + 0x20, 1); break;
            case "pointer": WriteUInt32(data, SyntheticMesh + 0x74, 0xFFFFFFF0); break;
            case "truncation": Array.Resize(ref data, data.Length - 1); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        Assert.False(NextGenSceneFile.IsThawXenSkin("ped.skin.xen", data));
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneFile.ParseThawXenSkin("ped.skin.xen", data));
    }

    [CorpusFact]
    public void ThawXenSkin_WholeCorpusPassesTheExactBatchContract()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = paths.FindSampleFiles(ThawX360, "*.skin.xen").ToArray();
        Assert.Equal(2386, files.Length);
        Assert.Equal(103657520, files.Sum(static file => new FileInfo(file).Length));

        long meshes = 0;
        long vertices = 0;
        long batches = 0;
        long materials = 0;
        long authoredPasses = 0;
        long roleZeroPasses = 0;
        long auxiliaryPasses = 0;
        long resolvedMaterialReferences = 0;
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            Assert.True(NextGenSceneFile.IsThawXenSkin(Path.GetFileName(file), bytes), file);
            var scene = NextGenSceneFile.ParseThawXenSkin(Path.GetFileName(file), bytes);
            var parsedMeshes = scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
            var materialChecksums = scene.Materials
                .Select(static material => material.Checksum)
                .ToHashSet();
            Assert.Equal(scene.Materials.Length, materialChecksums.Count);
            Assert.All(scene.Sectors, static sector => Assert.True(sector.IsSkinned));
            Assert.All(parsedMeshes, static mesh =>
            {
                Assert.NotEmpty(mesh.Vertices);
                Assert.NotEmpty(mesh.FaceIndices);
                Assert.All(mesh.Vertices, static vertex => Assert.True(vertex.HasSkinData));
            });
            Assert.All(parsedMeshes, mesh =>
                Assert.Contains(mesh.MaterialChecksum, materialChecksums));
            Assert.All(scene.Materials, static material =>
            {
                var source = Assert.IsType<ThawXenV3MaterialInfo>(material.ThawXenV3);
                Assert.InRange(source.SourcePassCount, 1, 6);
                Assert.True(source.SourcePasses[0].IsColorPass);
                Assert.Single(material.Passes);
                Assert.Equal(source.SourcePasses[0].TextureChecksum,
                    material.Passes[0].TextureChecksum);
            });
            meshes += parsedMeshes.Length;
            vertices += parsedMeshes.Sum(static mesh => mesh.Vertices.Length);
            batches += parsedMeshes.Sum(static mesh => mesh.SourceVertexBatchCount);
            materials += scene.Materials.Length;
            authoredPasses += scene.Materials.Sum(static material =>
                material.ThawXenV3!.SourcePassCount);
            roleZeroPasses += scene.Materials.Sum(static material =>
                material.ThawXenV3!.ColorPassCount);
            auxiliaryPasses += scene.Materials.Sum(static material =>
                material.ThawXenV3!.AuxiliaryPassCount);
            resolvedMaterialReferences += parsedMeshes.Length;
        }

        Assert.Equal(7136, meshes);
        Assert.Equal(1188075, vertices);
        Assert.Equal(110481, batches);
        Assert.Equal(7245, materials);
        Assert.Equal(18383, authoredPasses);
        Assert.Equal(8114, roleZeroPasses);
        Assert.Equal(10269, auxiliaryPasses);
        Assert.Equal(7136, resolvedMaterialReferences);
    }

    [CorpusFact]
    public void ThawXenSkin_PigeonAgreesWithGameCubeAndPedBallerProvesLaneOrder()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var pigeonXen = SampleFile(ThawX360,
            @"Compressed\Worlds\worldZones\z_sv2\z_sv2ped.pak\models\animals\anl_pigeon\anl_pigeon.skin.skin.xen");
        var pigeonGc = paths.FindSampleFile(ThawGc, "anl_pigeon.skin.ngc");
        var ballerXen = SampleFile(ThawX360,
            @"Compressed\Cutscenes\HO_1A\xen\ho_1a_main\ho_1a_main.pak\models\peds\ped_baller\ped_baller.skin.skin.xen");
        Assert.SkipWhen(pigeonXen == null || pigeonGc == null || ballerXen == null,
            "THAW Xen/GameCube skin proofs are unavailable");

        var xenScene = NextGenSceneFile.ParseThawXenSkin(
            Path.GetFileName(pigeonXen), File.ReadAllBytes(pigeonXen));
        var cubeScene = NgcSceneFile.Parse(File.ReadAllBytes(pigeonGc));
        Assert.Equal(cubeScene.TotalVertices, xenScene.TotalVertices);
        Assert.Equal(cubeScene.TotalTriangles, xenScene.TotalTriangles);

        static IEnumerable<(int X, int Y, int Z)> Positions(
            NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene scene)
        {
            return scene.Sectors.SelectMany(static sector => sector.Meshes)
                .SelectMany(static mesh => mesh.Vertices)
                .Select(static vertex => (
                    (int)MathF.Round(vertex.Position.X * 10000),
                    (int)MathF.Round(vertex.Position.Y * 10000),
                    (int)MathF.Round(vertex.Position.Z * 10000)))
                .OrderBy(static position => position.Item1)
                .ThenBy(static position => position.Item2)
                .ThenBy(static position => position.Item3);
        }

        Assert.Equal(Positions(cubeScene), Positions(xenScene));

        var baller = NextGenSceneFile.ParseThawXenSkin(
                Path.GetFileName(ballerXen), File.ReadAllBytes(ballerXen))
            .Sectors.SelectMany(static sector => sector.Meshes)
            .SelectMany(static mesh => mesh.Vertices)
            .Where(vertex => vertex.Position == new Vector3(7.125f, 60.3125f, -2.0625f)
                             && vertex is { BoneIndex0: 4, BoneIndex1: 5, BoneIndex2: 16 })
            .ToArray();
        Assert.NotEmpty(baller);
        Assert.All(baller, static vertex =>
        {
            Assert.Equal(43327f / 65535f, vertex.BoneWeight0, 6);
            Assert.Equal(14417f / 65535f, vertex.BoneWeight1, 6);
            Assert.Equal(7791f / 65535f, vertex.BoneWeight2, 6);
        });
    }

    [Fact]
    public void IsNextGenScene_RequiresTheSentinelAndABigEndianHeader()
    {
        Assert.False(NextGenSceneFile.IsNextGenScene(new byte[0x80]));

        var data = MinimalHeader();
        Assert.True(NextGenSceneFile.IsNextGenScene(data));

        // One word short of seven copies is not the sentinel.
        var broken = MinimalHeader();
        broken[28] = 0;
        Assert.False(NextGenSceneFile.IsNextGenScene(broken));
    }

    /// <summary>
    ///     The sentinel by itself does NOT mean next-gen. Every THAW <b>PC</b> scene
    ///     file carries the same repeating word, so detecting on it alone claimed all
    ///     723 of them and broke a corpus that had been converting for months. Byte
    ///     order is what actually separates the platforms, so a little-endian header
    ///     under the same sentinel must be refused.
    /// </summary>
    [Fact]
    public void IsNextGenScene_RejectsALittleEndianHeaderUnderTheSameSentinel()
    {
        Assert.False(NextGenSceneFile.IsNextGenScene(MinimalHeader(false)));
    }

    [CorpusFact]
    public void IsNextGenScene_ClaimsNoThawPcSceneFile()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var files = paths
            .FindSampleFiles("Tony Hawk's American Wasteland (2006-2-6, PC - Final)", "*.wpc")
            .Where(f => MeshTypeDetector.DetectByName(Path.GetFileName(f)).Kind == MeshFileKind.XbxScene)
            .ToArray();
        Assert.SkipWhen(files.Length == 0, "THAW PC scene files not present");

        // Every one of these carries the FAAABACA sentinel; none is a next-gen scene.
        Assert.All(files, f => Assert.False(
            NextGenSceneFile.IsNextGenScene(File.ReadAllBytes(f)),
            $"{Path.GetFileName(f)} was claimed as a next-gen scene"));
    }

    [Theory]
    [InlineData("a.skin.xen")]
    [InlineData("a.mdl.xen")]
    [InlineData("a.scn.xen")]
    [InlineData("a.skin.ps3")]
    [InlineData("a.mdl.ps3")]
    [InlineData("a.scn.ps3")]
    public void NextGenSuffixes_RouteToTheSceneFamily(string fileName)
    {
        var route = MeshTypeDetector.DetectByName(fileName);
        Assert.Equal(MeshFileKind.XbxScene, route.Kind);
    }

    [CorpusFact]
    public void BaseballBat_MatchesItsDeclaredBoundingBox()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = paths.FindSampleFile(ThawX360, "baseball_bat.mdl.mdl.xen");
        Assert.SkipWhen(path == null, "THAW X360 cutscene models not present");

        var scene = NextGenSceneFile.Parse(File.ReadAllBytes(path));
        Assert.Equal(107, scene.TotalVertices);
        Assert.Equal(152, scene.TotalTriangles);

        // The file states this box itself; a wrong base, stride or component
        // format cannot reproduce all six faces.
        var sector = Assert.Single(scene.Sectors);
        var xs = sector.Meshes.SelectMany(m => m.Vertices).ToArray();
        Assert.Equal(-1.5625f, xs.Min(v => v.Position.X), 4);
        Assert.Equal(1.5625f, xs.Max(v => v.Position.X), 4);
        Assert.Equal(0.4375f, xs.Min(v => v.Position.Z), 4);
        Assert.Equal(35.6875f, xs.Max(v => v.Position.Z), 4);
    }

    /// <summary>
    ///     The same asset through two unrelated readers. Vertex ORDER differs — each
    ///     console's pipeline reorders for its own vertex cache — so positions are
    ///     compared as multisets.
    /// </summary>
    [CorpusFact]
    public void BaseballBat_AgreesWithItsGameCubeTwin()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var xen = paths.FindSampleFile(ThawX360, "baseball_bat.mdl.mdl.xen");
        var ngc = paths.FindSampleFile(ThawGc, "baseball_bat.mdl.mdl.ngc");
        Assert.SkipWhen(xen == null || ngc == null, "Cross-platform baseball_bat pair not present");

        var fromXenon = NextGenSceneFile.Parse(File.ReadAllBytes(xen));
        var fromCube = NgcSceneFile.Parse(File.ReadAllBytes(ngc));

        Assert.Equal(fromCube.TotalVertices, fromXenon.TotalVertices);
        Assert.Equal(fromCube.TotalTriangles, fromXenon.TotalTriangles);

        static IEnumerable<(int X, int Y, int Z)> Positions(NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene s)
        {
            return s.Sectors
                .SelectMany(sec => sec.Meshes)
                .SelectMany(m => m.Vertices)
                .Select(v => ((int)MathF.Round(v.Position.X * 10000f),
                    (int)MathF.Round(v.Position.Y * 10000f),
                    (int)MathF.Round(v.Position.Z * 10000f)))
                .OrderBy(p => p.Item1).ThenBy(p => p.Item2).ThenBy(p => p.Item3);
        }

        Assert.Equal(Positions(fromCube), Positions(fromXenon));
    }

    /// <summary>
    ///     Project 8 is a later revision of the same container: batched vertex
    ///     chains and an index block the record states at +0x5C. Each mesh's own
    ///     bounding sphere is the oracle — a wrong batch walk, stride or index
    ///     block cannot reproduce the declared radius.
    /// </summary>
    [CorpusFact]
    public void ProjectEight_DecodesEveryMeshAgainstItsBoundingSphere()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = SampleFile(P8X360, SharedCutscene);
        Assert.SkipWhen(path == null, "Project 8 cutscene scene not present");

        var scene = NextGenSceneFile.Parse(File.ReadAllBytes(path));
        var meshes = scene.Sectors.SelectMany(s => s.Meshes).ToArray();
        Assert.Equal(6, meshes.Length);

        foreach (var mesh in meshes)
        {
            Assert.NotEmpty(mesh.Vertices);
            Assert.NotEmpty(mesh.FaceIndices);

            var furthest = mesh.Vertices.Max(v => (v.Position - mesh.BsphereCenter).Length());
            Assert.Equal(1.0f, furthest / mesh.BsphereRadius, 2);

            // Batched meshes address the whole concatenated chain, so every index
            // must land inside it.
            Assert.True(mesh.FaceIndices.Max() < mesh.Vertices.Length);
        }

        // The batched (skinned) meshes are the ones a contiguous read gets wrong.
        Assert.Contains(meshes, m => m.Vertices.Length == 1256);
        Assert.Equal(1892, meshes.Sum(m => m.FaceIndices.Length / 3));
    }

    /// <summary>
    ///     Proving Ground is the same later revision, read by the same code. It was
    ///     briefly thought to store topology behind an unknown marker, because an
    ///     earlier pass located Project 8's indices by searching for a
    ///     <c>FACEF001 FACEF000</c> pair and Proving Ground contains no such pair.
    ///     Both builds state the index block at sMesh +0x5C; those words are
    ///     unresolved-pointer filler that the two builds park in different slots.
    /// </summary>
    [CorpusFact]
    public void ProvingGround_DecodesEveryMeshAgainstItsBoundingSphere()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = SampleFile(ProvingGroundX360, SharedCutscene);
        Assert.SkipWhen(path == null, "Proving Ground cutscene scene not present");

        var scene = NextGenSceneFile.Parse(File.ReadAllBytes(path));
        var meshes = scene.Sectors.SelectMany(s => s.Meshes).ToArray();
        Assert.Equal(6, meshes.Length);

        foreach (var mesh in meshes)
        {
            Assert.NotEmpty(mesh.Vertices);
            Assert.NotEmpty(mesh.FaceIndices);

            var furthest = mesh.Vertices.Max(v => (v.Position - mesh.BsphereCenter).Length());
            Assert.Equal(1.0f, furthest / mesh.BsphereRadius, 2);

            // A strip that addresses its whole buffer is the second oracle: the
            // highest index a correctly located block uses is the last vertex.
            Assert.Equal(mesh.Vertices.Length - 1, mesh.FaceIndices.Max());
        }

        Assert.Contains(meshes, m => m.Vertices.Length == 1256);
        Assert.Equal(1892, meshes.Sum(m => m.FaceIndices.Length / 3));
    }

    /// <summary>
    ///     The descriptor path reads the file's own normals rather than deriving
    ///     them. The vertex carries three 11/11/10 packed unit vectors; the one at
    ///     +0x10 is the normal, and its agreement with the facet normal of the
    ///     triangles we emit is a second, independent result — it says the strip
    ///     triangulation winds the way the authored normals expect, which nothing
    ///     else in this format could tell us.
    /// </summary>
    [CorpusFact]
    public void ProvingGround_ReadsAuthoredNormalsThatAgreeWithOurWinding()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = SampleFile(ProvingGroundX360, SharedCutscene);
        Assert.SkipWhen(path == null, "Proving Ground cutscene scene not present");

        var meshes = NextGenSceneFile.Parse(File.ReadAllBytes(path))
            .Sectors.SelectMany(s => s.Meshes).ToArray();

        var dots = new List<float>();
        foreach (var mesh in meshes)
        {
            Assert.All(mesh.Vertices, v =>
            {
                Assert.True(v.HasNormal);
                Assert.Equal(1.0f, v.Normal.Length(), 2);
            });

            for (var i = 0; i + 2 < mesh.FaceIndices.Length; i += 3)
            {
                var a = mesh.Vertices[mesh.FaceIndices[i]];
                var b = mesh.Vertices[mesh.FaceIndices[i + 1]];
                var c = mesh.Vertices[mesh.FaceIndices[i + 2]];
                var facet = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                if (facet.LengthSquared() <= 0)
                {
                    continue;
                }

                dots.Add(Vector3.Dot(a.Normal, Vector3.Normalize(facet)));
            }
        }

        // Strongly positive, not merely non-negative: a reversed winding would give
        // about -0.9, and an unrelated field would hover around zero.
        Assert.NotEmpty(dots);
        Assert.True(dots.Average() > 0.8f, $"mean dot with facet normal was {dots.Average()}");
    }

    /// <summary>
    ///     Level scenes use the OTHER vertex layout. A record whose +0x60 is
    ///     0xFFFFFFFF has no <c>CAFEBAB4</c> descriptor at all: the whole vertex sits
    ///     in the +0x40 block at a per-mesh stride the record states as
    ///     <c>+0x4C / vertexCount</c>. Every <c>.mdl</c> and <c>.scn</c> is built this
    ///     way, which is why the entire level population read as "carries no buffer
    ///     descriptors" until the branch existed.
    /// </summary>
    [CorpusFact]
    public void ProvingGroundLevel_DecodesItsDescriptorLessVertexStreams()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = SampleFile(ProvingGroundX360,
            @"DATA\COMPRESSED\ZONES\z_bw_bridge.pak\19CD9F68_009F6000.scn.xen");
        Assert.SkipWhen(path == null, "Proving Ground bridge zone not present");

        var scene = NextGenSceneFile.Parse(File.ReadAllBytes(path));
        var meshes = scene.Sectors.SelectMany(s => s.Meshes).ToArray();

        // The scene states 698 meshes, every one descriptor-less, at strides from
        // 24 to 52 bytes — a fixed stride cannot read this file at all.
        Assert.Equal(698, meshes.Length);
        Assert.All(meshes, mesh =>
        {
            var furthest = mesh.Vertices.Max(v => (v.Position - mesh.BsphereCenter).Length());
            Assert.Equal(1.0f, furthest / mesh.BsphereRadius, 2);
            Assert.Equal(mesh.Vertices.Length - 1, mesh.FaceIndices.Max());
        });
    }

    /// <summary>
    ///     PlayStation 3 keeps the attribute stream and the index buffer in a sibling
    ///     VRAM file, addressed by the SAME record pointers as raw offsets from byte
    ///     zero — no scene base, no block header. The same cutscene ships on Xbox 360,
    ///     so the decoded output is checked against that twin rather than against itself.
    /// </summary>
    [CorpusFact]
    public void ProjectEightPs3_DecodesThroughItsVramCompanion()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var scenePath = SampleFile(P8Ps3,
            @"PS3_GAME\USRDIR\DATA\MODELS\ANIMALS\anl_pigeon.skin.ps3");
        var vramPath = SampleFile(P8Ps3,
            @"PS3_GAME\USRDIR\DATA\MODELS\ANIMALS\anl_pigeon.skiv.ps3");
        // The copy under MODELS\ is one of the whole-file-compressed duplicates; the
        // pak-extracted one is the plain scene.
        var xenonPath = SampleFile(P8X360,
            @"DATA\COMPRESSED\PAK\modelviewer.pak\anl_pigeon.skin.xen");
        Assert.SkipWhen(scenePath == null || vramPath == null || xenonPath == null,
            "Project 8 cross-platform pigeon not present");

        // The companion name is derived, not hard-coded, so the rule is exercised.
        Assert.Equal(Path.GetFileName(vramPath),
            NextGenSceneFile.GetVramCompanionName(Path.GetFileName(scenePath)));

        var ps3 = NextGenSceneFile.Parse(
                File.ReadAllBytes(scenePath), File.ReadAllBytes(vramPath))
            .Sectors.SelectMany(s => s.Meshes).ToArray();
        var xenon = NextGenSceneFile.Parse(File.ReadAllBytes(xenonPath))
            .Sectors.SelectMany(s => s.Meshes).ToArray();

        Assert.Equal(xenon.Length, ps3.Length);
        for (var i = 0; i < ps3.Length; i++)
        {
            Assert.Equal(
                xenon[i].Vertices.Select(v => v.Position),
                ps3[i].Vertices.Select(v => v.Position));
            Assert.Equal(
                xenon[i].Vertices.Select(v => v.TexCoord),
                ps3[i].Vertices.Select(v => v.TexCoord));
            Assert.Equal(
                xenon[i].Vertices.Select(v => (v.HasColor, v.Color)),
                ps3[i].Vertices.Select(v => (v.HasColor, v.Color)));
            Assert.All(ps3[i].Vertices, static vertex => Assert.True(vertex.HasColor));
            Assert.NotEmpty(ps3[i].FaceIndices);
            Assert.Equal(ps3[i].Vertices.Length - 1, ps3[i].FaceIndices.Max());
        }
    }

    /// <summary>
    ///     The complete P8 PS3 population with an extracted same-directory VRAM
    ///     twin is the supported set. The other skin files are compressed duplicate
    ///     owners without an adjacent payload and must not inflate this contract.
    /// </summary>
    [CorpusFact]
    public void ProjectEightPs3_AllExtractedVramPairsRetainGeometryAndColor()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var files = 0;
        long meshes = 0;
        long vertices = 0;
        long colorMeshes = 0;
        long colorVertices = 0;
        foreach (var scenePath in paths.FindSampleFiles(P8Ps3, "*.skin.ps3")
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            var companionName = NextGenSceneFile.GetVramCompanionName(
                Path.GetFileName(scenePath));
            Assert.NotNull(companionName);
            var companionPath = Path.Combine(Path.GetDirectoryName(scenePath)!, companionName);
            if (!File.Exists(companionPath))
            {
                continue;
            }

            var data = File.ReadAllBytes(scenePath);
            Assert.True(NextGenSceneFile.IsNextGenScene(data), scenePath);
            var scene = NextGenSceneFile.Parse(data, File.ReadAllBytes(companionPath));
            var parsedMeshes = scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
            Assert.NotEmpty(parsedMeshes);
            foreach (var mesh in parsedMeshes)
            {
                Assert.NotEmpty(mesh.Vertices);
                Assert.NotEmpty(mesh.FaceIndices);
                Assert.True(mesh.FaceIndices.Max() < mesh.Vertices.Length);

                var hasColor = mesh.Vertices[0].HasColor;
                Assert.All(mesh.Vertices, vertex => Assert.Equal(hasColor, vertex.HasColor));
                if (!hasColor)
                {
                    continue;
                }

                colorMeshes++;
                colorVertices += mesh.Vertices.Length;
            }

            files++;
            meshes += parsedMeshes.Length;
            vertices += parsedMeshes.Sum(static mesh => mesh.Vertices.Length);
        }

        Assert.Equal(615, files);
        Assert.Equal(1719, meshes);
        Assert.Equal(482_480, vertices);
        Assert.Equal(1710, colorMeshes);
        Assert.Equal(481_499, colorVertices);
    }

    /// <summary>
    ///     Proving Ground's PS3 build decodes its positions but not its topology, and
    ///     is declined rather than exported with scrambled triangles. Its geometry
    ///     passes both the glTF validator and the bounding-sphere gate — the sphere is
    ///     order-insensitive — so nothing short of an explicit refusal would catch it.
    /// </summary>
    [CorpusFact]
    public void ProvingGroundPs3_IsDeclinedForItsUnreadableTopology()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var scenePath = SampleFile(PgPs3,
            @"PS3_GAME\USRDIR\DATA\COMPRESSED\PS3\CUTSCENES\BAM_MUGGING_MAIN.PAK\cutscene.skin.ps3");
        var vramPath = SampleFile(PgPs3,
            @"PS3_GAME\USRDIR\DATA\COMPRESSED\PS3\CUTSCENES\BAM_MUGGING_MAIN.PAK\cutscene.skiv.ps3");
        Assert.SkipWhen(scenePath == null || vramPath == null,
            "Proving Ground PS3 cutscene pair not present");

        var ex = Assert.Throws<InvalidDataException>(() => NextGenSceneFile.Parse(
            File.ReadAllBytes(scenePath), File.ReadAllBytes(vramPath)));
        Assert.Contains("Proving Ground", ex.Message);
    }

    /// <summary>
    ///     This cutscene ships in both games, and the two builds are a year and a
    ///     revision apart — so agreement on every decoded position and index is a
    ///     cross-build check the reader cannot pass by accident. It is deliberately
    ///     narrow: only these six meshes survive a same-counts comparison across the
    ///     two builds, the rest of the shared-path assets having been re-authored.
    /// </summary>
    [CorpusFact]
    public void ProvingGround_AgreesWithItsProjectEightTwin()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var fromEight = SampleFile(P8X360, SharedCutscene);
        var fromGround = SampleFile(ProvingGroundX360, SharedCutscene);
        Assert.SkipWhen(fromEight == null || fromGround == null, "Cross-build cutscene pair not present");

        var eight = NextGenSceneFile.Parse(File.ReadAllBytes(fromEight))
            .Sectors.SelectMany(s => s.Meshes).ToArray();
        var ground = NextGenSceneFile.Parse(File.ReadAllBytes(fromGround))
            .Sectors.SelectMany(s => s.Meshes).ToArray();

        Assert.Equal(eight.Length, ground.Length);
        for (var i = 0; i < eight.Length; i++)
        {
            Assert.Equal(eight[i].Vertices.Length, ground[i].Vertices.Length);
            Assert.Equal(eight[i].FaceIndices, ground[i].FaceIndices);
            Assert.Equal(
                eight[i].Vertices.Select(v => v.Position),
                ground[i].Vertices.Select(v => v.Position));
        }
    }
}