using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NextGenXenMaterialTests(TestPaths paths)
{
    private const int Property = 0x170;

    [Theory]
    [InlineData(0x852105C8u, 1u, 1, 5)]
    [InlineData(0x852105C8u, 2u, 1, 5)]
    [InlineData(0x852105C8u, 3u, 1, 5)]
    [InlineData(0x852105C8u, 4u, 1, 5)]
    [InlineData(0xCC90770Au, 1u, 0, 1)]
    [InlineData(0xCC90770Au, 2u, 0, 1)]
    [InlineData(0xCC90770Au, 5u, 0, 1)]
    [InlineData(0xCC90770Au, 6u, 0, 1)]
    public void AuthoredTechniqueSelectsDiffuseAndRetainsDetachedPlatformInputs(uint shader, uint technique,
        int diffuse, int color)
    {
        var data = Material(shader, technique);
        var material = Assert.Single(NextGenXenMaterials.Read(data)!).Value;
        var pass = Assert.Single(material.Passes);
        Assert.Equal(0x12340000u + (uint)diffuse, pass.TextureChecksum);
        Assert.Equal(new Vector3(color + 1, .5f, .25f), pass.Color);
        Assert.Equal(.75f, pass.ColorW);
        Assert.True(pass.HasColor);
        Assert.Equal(0u, pass.Flags);
        Assert.Equal(0u, pass.BlendMode);
        Assert.Null(material.NextGenPs3);
        var native = Assert.IsType<NextGenXenMaterialInfo>(material.NextGenXen);
        Assert.Equal(diffuse, native.DiffuseTextureIndex);
        Assert.Equal(technique, native.RenderState[0]);
        Assert.Equal(0x10203040u, native.RenderState[1]);
        Assert.Equal(0x50607080u, native.RenderState[4]);
        Assert.Equal(new Vector4(2, 3, 4, 5), Assert.Single(native.VertexProperties));
        Array.Clear(data);
        Assert.Equal(0x12340003u, native.TextureChecksums[3]);
        Assert.Equal(.75f, native.PixelProperties[color].W);
    }

    [Theory]
    [InlineData(0x852105C8u, 0u)]
    [InlineData(0x852105C8u, 5u)]
    [InlineData(0xCC90770Au, 3u)]
    [InlineData(0xCC90770Au, 4u)]
    [InlineData(0xCC90770Au, 7u)]
    [InlineData(0xCC90770Au, 8u)]
    [InlineData(0x10203040u, 1u)]
    public void UnknownProgramOrTechniqueRetainsInputsWithoutInventingDiffuse(uint shader, uint technique)
    {
        var material = Assert.Single(NextGenXenMaterials.Read(Material(shader, technique))!).Value;
        Assert.Null(material.NextGenXen!.DiffuseTextureIndex);
        Assert.Equal(shader, material.NextGenXen.ShaderChecksum);
        Assert.Equal(4, material.NextGenXen.TextureChecksums.Count);
        Assert.False(material.Passes[0].HasColor);
        Assert.Equal(0u, material.Passes[0].TextureChecksum);
        Assert.Null(material.NextGenPs3);
    }

    [Fact]
    public void AuthoredZeroAndReducedTechniqueAreNotReplacedWithOtherTextureSlots()
    {
        var bytes = Material(0x852105C8, 1);
        Write(bytes, Property + 8, 2);
        Write(bytes, Property + 0x154, 0);
        var material = Assert.Single(NextGenXenMaterials.Read(bytes)!).Value;
        Assert.Equal(1, material.NextGenXen!.DiffuseTextureIndex);
        Assert.Equal(0u, material.Passes[0].TextureChecksum);
        Assert.True(material.Passes[0].HasColor);
    }

    [Theory]
    [InlineData(0x24, 0xFFFFFFFFu)]
    [InlineData(0x15C, 0x10u)]
    [InlineData(0x170, 0xBEEF0B0Eu)]
    [InlineData(0x178, 0xFFFFFFFFu)]
    [InlineData(0x17C, 0x50u)]
    [InlineData(0x188, 0xFFFFFFFFu)]
    [InlineData(0x220, 0x7F800000u)]
    public void MalformedOwnerOrInputsCannotPublish(int offset, uint value)
    {
        var bytes = Material(0x852105C8, 1);
        Write(bytes, offset, value);
        Assert.Throws<InvalidDataException>(() => NextGenXenMaterials.Read(bytes));
        Assert.Null(NextGenXenMaterials.ReadOptional(bytes));
    }

    [Fact]
    public void RecordOwnershipDoesNotDependOnPropertyOrderAndRejectsAmbiguity()
    {
        var bytes = Material(0x852105C8, 1, 2);
        const int secondRecord = 0x30 + NextGenXenMaterials.RecordSize;
        var first = Read(bytes, 0x15C);
        var second = Read(bytes, secondRecord + 0x12C);
        Write(bytes, 0x15C, second);
        Write(bytes, secondRecord + 0x12C, first);
        var materials = NextGenXenMaterials.Read(bytes)!;
        Assert.Equal(2, materials.Count);
        Assert.Equal(0x12340101u, materials[0xABCDEF01].Passes[0].TextureChecksum);
        Assert.Equal(0x12340001u, materials[0xABCDEF02].Passes[0].TextureChecksum);

        Write(bytes, secondRecord, 0xABCDEF01);
        Assert.Throws<InvalidDataException>(() => NextGenXenMaterials.Read(bytes));
        Write(bytes, secondRecord, 0xABCDEF02);
        Write(bytes, secondRecord + 0x12C, second);
        Assert.Throws<InvalidDataException>(() => NextGenXenMaterials.Read(bytes));
    }

    [CorpusTheory]
    [InlineData("Pro_Hawk")]
    [InlineData("Pro_Huston")]
    [InlineData("Pro_Burnquist")]
    public void OriginalActorUsesOnlyAuthoredDiffuseMembersAndRetainsGeometryOnBadMaterials(string stem)
    {
        var directory = Path.Combine(XenRoot(), "PAK", "cas_shared.pak");
        var skin = Path.Combine(directory, stem + ".skin.xen");
        var texture = Path.Combine(directory, stem + ".stex.xen");
        Assert.SkipWhen(!File.Exists(skin) || !File.Exists(texture), "Original Project 8 Xbox 360 actor pair unavailable.");
        var bytes = File.ReadAllBytes(skin);
        var scene = NextGenSceneFile.ParseLaterXenSkin(Path.GetFileName(skin), bytes);
        var textures = NextGenTexFile.Parse(File.ReadAllBytes(texture));
        Assert.True(textures.Success, textures.ErrorMessage);
        var checksums = textures.Textures.Select(static image => image.Checksum).ToHashSet();
        Assert.Equal(XbxNativeSkinProfile.LaterXen, scene.NativeSkinProfile);
        Assert.True(scene.TotalTriangles > 0);
        Assert.All(scene.Materials, material =>
        {
            Assert.NotNull(material.NextGenXen);
            Assert.Null(material.NextGenPs3);
            Assert.NotNull(material.NextGenXen.DiffuseTextureIndex);
            Assert.Contains(material.Passes[0].TextureChecksum, checksums);
        });

        var bad = bytes.ToArray();
        Write(bad, checked(0x20 + (int)Read(bytes, 0x15C)), 0xBEEF0B0E);
        var recovered = NextGenSceneFile.ParseLaterXenSkin(Path.GetFileName(skin), bad);
        Assert.Equal(scene.TotalTriangles, recovered.TotalTriangles);
        Assert.Equal(XbxNativeSkinProfile.LaterXen, recovered.NativeSkinProfile);
        Assert.All(recovered.Materials, static material => Assert.Null(material.NextGenXen));
        var before = Assert.Single(scene.Sectors).Meshes;
        var after = Assert.Single(recovered.Sectors).Meshes;
        for (var i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i].FaceIndices, after[i].FaceIndices);
            Assert.Equal(before[i].Vertices, after[i].Vertices);
        }
        var generic = NextGenSceneFile.Parse(bytes);
        Assert.Equal(XbxNativeSkinProfile.None, generic.NativeSkinProfile);
        Assert.All(generic.Materials, static material => Assert.Null(material.NextGenXen));
    }

    [CorpusFact]
    public void OriginalHawkSharesDiffuseInputsAndRawUvsWithTheIndependentPs3Asset()
    {
        var xenPath = Path.Combine(XenRoot(), "PAK", "cas_shared.pak", "Pro_Hawk.skin.xen");
        var ps3Directory = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "MODELS", "SKATER_PRO");
        var ps3Path = Path.Combine(ps3Directory, "pro_hawk.skin.ps3");
        var vramPath = Path.Combine(ps3Directory, "pro_hawk.skiv.ps3");
        Assert.SkipWhen(!File.Exists(xenPath) || !File.Exists(ps3Path) || !File.Exists(vramPath),
            "Original Project 8 Xbox 360 and PS3 Hawk fixtures unavailable.");
        var xen = NextGenSceneFile.ParseLaterXenSkin("Pro_Hawk.skin.xen", File.ReadAllBytes(xenPath));
        var ps3 = NextGenSceneFile.ParseLaterPs3Skin("pro_hawk.skin.ps3", File.ReadAllBytes(ps3Path), File.ReadAllBytes(vramPath));
        Assert.Equal(7828, xen.TotalTriangles);
        Assert.Equal(5047, xen.TotalVertices);
        Assert.Equal(13, xen.Materials.Length);
        Assert.Equal(6, xen.Materials.Select(static material => material.Passes[0].TextureChecksum).Distinct().Count());
        Assert.Equal(0xC3B1787Bu, Assert.Single(xen.Materials, static material => material.Checksum == 0x055E3285).Passes[0].TextureChecksum);
        Assert.Equal(0xDA81BF15u, Assert.Single(xen.Materials, static material => material.Checksum == 0x263ABB74).Passes[0].TextureChecksum);
        foreach (var material in xen.Materials)
        {
            var other = Assert.Single(ps3.Materials, candidate => candidate.Checksum == material.Checksum);
            Assert.Equal(other.Passes[0].TextureChecksum, material.Passes[0].TextureChecksum);
            Assert.Equal(other.Passes[0].Color, material.Passes[0].Color);
            Assert.Equal(other.Passes[0].ColorW, material.Passes[0].ColorW);
            Assert.Equal(other.NextGenPs3!.TextureChecksums, material.NextGenXen!.TextureChecksums);
            Assert.Equal(other.NextGenPs3.VertexProperties, material.NextGenXen.VertexProperties);
            Assert.Equal(other.NextGenPs3.PixelProperties, material.NextGenXen.PixelProperties);
        }
        foreach (var mesh in Assert.Single(xen.Sectors).Meshes)
        {
            var other = Assert.Single(Assert.Single(ps3.Sectors).Meshes, candidate => candidate.MaterialChecksum == mesh.MaterialChecksum);
            Assert.Equal(other.Vertices.Select(static vertex => vertex.Position), mesh.Vertices.Select(static vertex => vertex.Position));
            Assert.Equal(other.Vertices.Select(static vertex => vertex.TexCoord), mesh.Vertices.Select(static vertex => vertex.TexCoord));
        }
    }

    private string XenRoot() => Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
        "DATA", "COMPRESSED");

    private static byte[] Material(uint shader, uint technique, int count = 1)
    {
        var properties = (0x30 + count * NextGenXenMaterials.RecordSize + 15) & ~15;
        var data = new byte[properties + count * 0x160];
        data[0x20] = 3;
        data[0x21] = 0x10;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0x22), (ushort)count);
        Write(data, 0x24, (uint)data.Length - 0x20);
        Write(data, 0x28, 0x10);
        for (var row = 0; row < count; row++)
        {
            var record = 0x30 + row * NextGenXenMaterials.RecordSize;
            var property = properties + row * 0x160;
            Write(data, record, 0xABCDEF01u + (uint)row);
            Write(data, record + 0x12C, (uint)property - 0x20);
            Write(data, property + 4, shader);
            Write(data, property + 8, 4);
            Write(data, property + 0xC, 0x150);
            Write(data, property + 0x10, 1);
            Write(data, property + 0x14, 0x50);
            Write(data, property + 0x18, 15);
            Write(data, property + 0x1C, 0x60);
            Write(data, property + 0x20, technique);
            Write(data, property + 0x24, 0x10203040);
            Write(data, property + 0x30, 0x50607080);
            Vector(data, property + 0x50, new Vector4(2, 3, 4, 5));
            for (var i = 0; i < 15; i++)
            {
                Vector(data, property + 0x60 + i * 16, new Vector4(i + 1, .5f, .25f, .75f));
            }
            for (var i = 0; i < 4; i++)
            {
                Write(data, property + 0x150 + i * 4, 0x12340000u + (uint)(row * 256 + i));
            }
        }
        return data;
    }

    private static void Vector(byte[] bytes, int offset, Vector4 value)
    {
        Write(bytes, offset, BitConverter.SingleToUInt32Bits(value.X));
        Write(bytes, offset + 4, BitConverter.SingleToUInt32Bits(value.Y));
        Write(bytes, offset + 8, BitConverter.SingleToUInt32Bits(value.Z));
        Write(bytes, offset + 12, BitConverter.SingleToUInt32Bits(value.W));
    }

    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
    private static void Write(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset, 4), value);
}
