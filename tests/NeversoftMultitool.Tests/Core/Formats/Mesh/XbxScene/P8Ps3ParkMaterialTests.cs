// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class P8Ps3ParkMaterialTests(TestPaths paths)
{
    [Theory]
    [InlineData(0x2BE4DCB2u, 1, 1, "m_sampPass0Diffuse", 0, 1f)]
    [InlineData(0xA61354DBu, 1, 1, "m_sampPass0Diffuse", 0, 1f)]
    [InlineData(0x52F1394Bu, 4, 8, "m_sampPass1Diffuse", 1, 2.5f)]
    [InlineData(0x43A2DD72u, 3, 4, "m_TopSampler", 1, 1f)]
    public void SelectedTechniqueProjectsTheRetailPrimaryAndRetainsAllSourceSlots(
        uint shader, int technique, int count, string primary, int set, float scale)
    {
        var bytes = List(shader, technique, count);
        var material = Assert.Single(P8Ps3ParkMaterials.Read(bytes)).Value;
        Assert.Equal(0xA000U, Assert.Single(material.Passes).TextureChecksum);
        Assert.False(material.Passes[0].HasColor);
        var park = Assert.IsType<P8Ps3ParkMaterialInfo>(material.P8Ps3Park);
        Assert.False(park.IsShortRecord);
        Assert.Equal(count, park.SamplerRoles.Count);
        Assert.Equal(primary, park.SamplerRoles[0]);
        Assert.Equal(set, park.DiffuseUvSet);
        Assert.Equal(scale, park.DiffuseUvScale);
        var inputs = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
        Assert.Equal(0, inputs.DiffuseTextureIndex);
        Assert.Equal(count, inputs.TextureChecksums.Count);
        var record = bytes.AsSpan(0x30, 0x414).ToArray();
        var propertyBlock = bytes.AsSpan(0x450).ToArray();
        Array.Clear(bytes);
        Assert.Equal(record, park.Record.ToArray());
        Assert.Equal(propertyBlock, park.PropertyBlock.ToArray());
        var metadata = new P8Ps3ParkMaterialRenderMetadata(material.Checksum, park, inputs);
        var json = JsonSerializer.SerializeToElement(NativeRenderMetadataJson.ToDictionary(metadata),
            NativeRenderMetadataJsonContext.Default.NativeMetadata);
        Assert.Equal("p8_ps3_park_material", json.GetProperty("kind").GetString());
        Assert.Equal(primary, json.GetProperty("sourceSamplerRoles")[0].GetString());
        Assert.Equal(set, json.GetProperty("diffuseUvSet").GetInt32());
        Assert.Equal(scale, json.GetProperty("diffuseUvScale").GetSingle());
        Assert.Equal(0xA000U, json.GetProperty("sourceTextureChecksums")[0].GetUInt32());
        Assert.Equal(record, json.GetProperty("recordBase64").GetBytesFromBase64());
        Assert.Equal(propertyBlock, json.GetProperty("propertyBlockBase64").GetBytesFromBase64());
    }

    [Theory]
    [InlineData(0x11112222u, 1, 1)]
    [InlineData(0xA61354DBu, 2, 1)]
    [InlineData(0x52F1394Bu, 4, 7)]
    public void UnknownOrMismatchedTechniquePreservesInputsWithoutPickingFirstTexture(uint shader, int technique,
        int count)
    {
        var material = Assert.Single(P8Ps3ParkMaterials.Read(List(shader, technique, count))).Value;
        Assert.Equal(0u, Assert.Single(material.Passes).TextureChecksum);
        Assert.Null(material.NextGenPs3!.DiffuseTextureIndex);
        Assert.Equal(count, material.NextGenPs3.TextureChecksums.Count);
        Assert.Empty(material.P8Ps3Park!.SamplerRoles);
    }

    [Theory]
    [InlineData(0x468, 2u)]
    [InlineData(0x4C0, 0x7F800000u)]
    public void MissingOrNonfiniteRequiredTilingKeepsRawInputsAndDeclinesProjection(int field, uint value)
    {
        var bytes = List(0x52F1394B, 4, 8);
        Write(bytes, field, value);
        var material = Assert.Single(P8Ps3ParkMaterials.Read(bytes)).Value;
        Assert.Equal(8, material.P8Ps3Park!.SamplerRoles.Count);
        Assert.Null(material.P8Ps3Park.DiffuseUvSet);
        Assert.Null(material.NextGenPs3!.DiffuseTextureIndex);
        Assert.Equal(0u, material.Passes[0].TextureChecksum);
    }

    [Theory]
    [InlineData(0x3F800000u, true)]  // Authored identity.
    [InlineData(0u, true)]           // Authored zero.
    [InlineData(0x7FC00000u, false)] // NaN.
    [InlineData(0x7F800000u, false)] // Infinity.
    [InlineData(0x3F800001u, false)] // Outside the portable factor range.
    public void VertexColorOnlyProjectsRepresentablePass0FactorsWithoutChangingTheTexture(uint bits, bool valid)
    {
        var bytes = List(0xA61354DBu, 1, 1);
        Write(bytes, 0x468, 1);
        for (var channel = 0; channel < 4; channel++)
        {
            Write(bytes, 0x4A0 + channel * 4, bits);
        }
        var material = Assert.Single(P8Ps3ParkMaterials.Read(bytes)).Value;
        var pass = Assert.Single(material.Passes);
        Assert.Equal(valid, pass.HasColor);
        Assert.Equal(0xA000u, pass.TextureChecksum);
        Assert.Equal(bits, BitConverter.SingleToUInt32Bits(Assert.Single(material.NextGenPs3!.PixelProperties).W));
        if (valid)
        {
            Assert.Equal(bits, BitConverter.SingleToUInt32Bits(pass.ColorW));
        }
    }

    [Theory]
    [InlineData(0x30, 0x1u)]
    [InlineData(0x450, 0xBEEF0000u)]
    public void UnrecognizedShortRecordRejects(int offset, uint value)
    {
        var bytes = ShortList();
        Write(bytes, offset, value);
        Assert.Throws<InvalidDataException>(() => P8Ps3ParkMaterials.Read(bytes));
    }

    [Fact]
    public void FinalShortRecordIsParkSpecificAndCancellationIsHonored()
    {
        var bytes = ShortList();
        var special = Assert.Single(P8Ps3ParkMaterials.Read(bytes)).Value;
        Assert.Equal(0u, special.Checksum);
        Assert.True(special.P8Ps3Park!.IsShortRecord);
        Assert.Null(special.NextGenPs3);
        Assert.Equal(bytes.AsSpan(0x450).ToArray(), special.P8Ps3Park.PropertyBlock.ToArray());
        Assert.Throws<InvalidDataException>(() => NextGenPs3Materials.Read(bytes));
        Assert.Null(NextGenPs3Materials.ReadOptional(bytes));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => P8Ps3ParkMaterials.Read(bytes, cancellation.Token));
    }

    [Fact]
    public void OriginalConcreteParkMatchesEverySourceSamplerInItsSelectedRetailShaderTechnique()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA");
        var packagePath = Path.Combine(data, "ZONES", "z_cretepark.pak.ps3");
        var libraryPath = Path.Combine(data, "FXFILES", "materiallibrary.bin.ps3");
        Assert.SkipWhen(!File.Exists(packagePath) || !File.Exists(libraryPath),
            "The original Project 8 PS3 Concrete Park package and shader library are unavailable.");
        var pak = File.ReadAllBytes(packagePath);
        const int header = 0xA0;
        Assert.Equal(0x7EA7357Bu, Read(pak, header));
        Assert.Equal(0xB6DDC4AAu, Read(pak, header + 12));
        Assert.Equal(0x344C4166u, Read(pak, header + 16));
        var scene = pak.AsSpan(checked(header + (int)Read(pak, header + 4)), (int)Read(pak, header + 8)).ToArray();
        var materials = P8Ps3ParkMaterials.Read(scene, TestContext.Current.CancellationToken);
        Assert.Equal(301, materials.Count);
        var special = Assert.Single(materials.Values, m => m.P8Ps3Park!.IsShortRecord);
        Assert.Equal(0u, special.Checksum);
        Assert.Equal("000000000B6C03D1E4CC61F3E4CC61F3", Convert.ToHexString(special.P8Ps3Park!.PropertyBlock.Span));
        var ordinary = materials.Values.Where(m => m.NextGenPs3 is not null).ToArray();
        Assert.Equal(300, ordinary.Length);
        var library = File.ReadAllBytes(libraryPath);
        Assert.Equal("MATL", Encoding.ASCII.GetString(library, 0, 4));
        var selected = ordinary.GroupBy(m => (m.NextGenPs3!.ShaderChecksum, Technique: m.NextGenPs3.RenderState[0]))
            .ToArray();
        Assert.Equal(29, selected.Length);
        foreach (var technique in selected)
        {
            var roles = LibrarySamplerRoles(library, technique.Key.ShaderChecksum, technique.Key.Technique);
            Assert.All(technique, m =>
            {
                Assert.Equal(roles, m.P8Ps3Park!.SamplerRoles);
                Assert.Equal(roles.Length, m.NextGenPs3!.TextureChecksums.Count);
                Assert.Equal(m.NextGenPs3.TextureChecksums[0], m.Passes[0].TextureChecksum);
                Assert.NotEqual(0u, m.Passes[0].TextureChecksum);
            });
        }

        Assert.Equal(0x11066D06u, materials[0xCDB2B8FA].Passes[0].TextureChecksum);
        Assert.Equal("m_sampPass1Diffuse", materials[0x1C170BDB].P8Ps3Park!.SamplerRoles[0]);
        Assert.Equal("m_sampPass1Diffuse", materials[0xBC2E4DEA].P8Ps3Park!.SamplerRoles[0]);
        Assert.Equal(14, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvSet == 1));
        Assert.Equal(286, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvSet == 0));
        Assert.Equal(297, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvScale == 1f));
        Assert.Equal(4f, materials[0xDCD97131].P8Ps3Park!.DiffuseUvScale);
        Assert.Equal(2f, materials[0xF2196AF7].P8Ps3Park!.DiffuseUvScale);
    }

    // Independently read the PS3 MATL sampler table and the parameter names in the selected Cg fragment program.
    private static string[] LibrarySamplerRoles(byte[] library, uint shader, uint technique)
    {
        const int origin = 0x10C;
        int Pointer(int at) => checked(origin + (int)Read(library, at));
        var shaders = Enumerable.Range(0, (int)Read(library, 8)).Select(i => Pointer(16 + 4 * i));
        var template = Assert.Single(shaders, at => Read(library, at + 8) == shader);
        Assert.True(technique < Read(library, template + 24));
        var selected = checked(Pointer(template + 28) + (int)technique * 0x140);
        var parameters = Pointer(Pointer(selected + 16) + 0x40);
        var roles = new string[checked((int)Read(library, selected + 0x78))];
        var table = Pointer(selected + 0x7C);
        for (var index = 0; index < roles.Length; index++)
        {
            var entry = table + index * 12;
            var sourceSlot = checked((int)Read(library, entry));
            var parameter = Read(library, entry + 4);
            Assert.Equal(0x10000u, parameter & 0xFFFF0000);
            var name = Pointer(parameters + 52 * (int)(parameter & 0xFFFF));
            Assert.Null(roles[sourceSlot]);
            roles[sourceSlot] = Encoding.ASCII.GetString(library, name, Array.IndexOf(library, (byte)0, name) - name);
        }
        return roles;
    }

    private static byte[] List(uint shader, int technique, int count)
    {
        var bytes = new byte[0x4D0 + count * 4];
        WriteListHeader(bytes);
        Write(bytes, 0x30, 0x12345678);
        Write(bytes, 0x450, 0xBEEF0B0E);
        Write(bytes, 0x454, shader);
        Write(bytes, 0x458, (uint)count);
        Write(bytes, 0x45C, 0x80);
        Write(bytes, 0x464, 0x50);
        Write(bytes, 0x468, 3);
        Write(bytes, 0x46C, 0x50);
        Write(bytes, 0x470, (uint)technique);
        Write(bytes, 0x4C0, BitConverter.SingleToUInt32Bits(2.5f));
        for (var i = 0; i < count; i++)
        {
            Write(bytes, 0x4D0 + i * 4, 0xA000u + (uint)i);
        }
        return bytes;
    }

    private static byte[] ShortList()
    {
        var bytes = new byte[0x460];
        WriteListHeader(bytes);
        Write(bytes, 0x454, 0x0B6C03D1);
        Write(bytes, 0x458, 0xE4CC61F3);
        Write(bytes, 0x45C, 0xE4CC61F3);
        return bytes;
    }

    private static void WriteListHeader(byte[] bytes)
    {
        Write(bytes, 0x20, 0x03100001);
        Write(bytes, 0x24, (uint)bytes.Length - 0x20);
        Write(bytes, 0x43C, 0x430);
    }

    private static uint Read(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));

    private static void Write(byte[] bytes, int offset, uint value)
        => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
