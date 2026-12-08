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
    [InlineData(0x2BE4DCB2u, 1, 1, "m_sampPass0Diffuse", 0, 0, 1f)]
    [InlineData(0xA61354DBu, 1, 1, "m_sampPass0Diffuse", 0, 0, 1f)]
    [InlineData(0x26F5778Bu, 6, 1, "m_TopSampler", 0, 1, 1f)]
    [InlineData(0x52F1394Bu, 4, 8, "m_sampPass1Diffuse", 0, 1, 2.5f)]
    [InlineData(0x43A2DD72u, 3, 4, "m_TopSampler", 1, 1, 1f)]
    [InlineData(0x43A2DD72u, 1, 5, "m_TopSampler", 1, 1, 1f)]
    [InlineData(0x43A2DD72u, 16, 3, "m_TopSampler", 0, 1, 1f)]
    [InlineData(0x52F1394Bu, 1, 6, "m_sampPass1Diffuse", 0, 1, 2.5f)]
    [InlineData(0x961C0A84u, 9, 6, "m_sampPass1Diffuse", 0, 1, 1f)]
    [InlineData(0xDAC6AFD3u, 1, 11, "m_sampPass0Diffuse", 0, 0, 2.5f)]
    public void SelectedTechniqueProjectsTheRetailPrimaryAndRetainsAllSourceSlots(
        uint shader, int technique, int count, string primary, int slot, int set, float scale)
    {
        var bytes = List(shader, technique, count);
        var material = Assert.Single(P8Ps3ParkMaterials.Read(bytes)).Value;
        var texture = 0xA000u + (uint)slot;
        Assert.Equal(texture, Assert.Single(material.Passes).TextureChecksum);
        Assert.False(material.Passes[0].HasColor);
        var park = Assert.IsType<P8Ps3ParkMaterialInfo>(material.P8Ps3Park);
        Assert.False(park.IsShortRecord);
        Assert.Equal(count, park.SamplerRoles.Count);
        Assert.Equal(primary, park.SamplerRoles[slot]);
        Assert.Equal(set, park.DiffuseUvSet);
        Assert.Equal(scale, park.DiffuseUvScale);
        var inputs = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
        Assert.Equal(slot, inputs.DiffuseTextureIndex);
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
        Assert.Equal(primary, json.GetProperty("sourceSamplerRoles")[slot].GetString());
        Assert.Equal(set, json.GetProperty("diffuseUvSet").GetInt32());
        Assert.Equal(scale, json.GetProperty("diffuseUvScale").GetSingle());
        Assert.Equal(texture, json.GetProperty("sourceTextureChecksums")[slot].GetUInt32());
        Assert.Equal(record, json.GetProperty("recordBase64").GetBytesFromBase64());
        Assert.Equal(propertyBlock, json.GetProperty("propertyBlockBase64").GetBytesFromBase64());
    }

    [Theory]
    [InlineData(0x11112222u, 1, 1)]
    [InlineData(0xA61354DBu, 2, 1)]
    [InlineData(0x52F1394Bu, 4, 7)]
    [InlineData(0xD7C38057u, 4, 8)]
    [InlineData(0x43A2DD72u, 16, 4)]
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
            var diffuseSlot = technique.Key is (0x43A2DD72, 3 or 4) ? 1 : 0;
            Assert.All(technique, m =>
            {
                Assert.Equal(roles, m.P8Ps3Park!.SamplerRoles);
                Assert.Equal(roles.Length, m.NextGenPs3!.TextureChecksums.Count);
                Assert.Equal(diffuseSlot, m.NextGenPs3.DiffuseTextureIndex);
                Assert.Equal(m.NextGenPs3.TextureChecksums[diffuseSlot], m.Passes[0].TextureChecksum);
                Assert.NotEqual(0u, m.Passes[0].TextureChecksum);
            });
        }

        Assert.Equal(0x11066D06u, materials[0xCDB2B8FA].Passes[0].TextureChecksum);
        Assert.Equal(0x30909E68u, materials[0x32BECA14].Passes[0].TextureChecksum);
        Assert.Equal(0x94E922D1u, materials[0x3E4991B8].Passes[0].TextureChecksum);
        Assert.Equal("m_sampPass1Diffuse", materials[0x1C170BDB].P8Ps3Park!.SamplerRoles[0]);
        Assert.Equal("m_sampPass1Diffuse", materials[0xBC2E4DEA].P8Ps3Park!.SamplerRoles[0]);
        Assert.Equal(14, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvSet == 1));
        Assert.Equal(286, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvSet == 0));
        Assert.Equal(297, ordinary.Count(m => m.P8Ps3Park!.DiffuseUvScale == 1f));
        Assert.Equal(4f, materials[0xDCD97131].P8Ps3Park!.DiffuseUvScale);
        Assert.Equal(2f, materials[0xF2196AF7].P8Ps3Park!.DiffuseUvScale);
    }

    [Fact]
    public void SlumsUsesTheRetailSamplerOrderAndAuthoredDiffuseScale()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA");
        var packagePath = Path.Combine(data, "ZONES", "z_ghetto.pak.ps3");
        var vramPath = Path.Combine(data, "ZONES", "z_ghetto_vram.pak.ps3");
        var libraryPath = Path.Combine(data, "FXFILES", "materiallibrary.bin.ps3");
        Assert.SkipWhen(!File.Exists(packagePath) || !File.Exists(vramPath) || !File.Exists(libraryPath),
            "The original Project 8 PS3 Slums package pair and shader library are unavailable.");

        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(packagePath, token);
        Assert.NotNull(park);
        Assert.Equal("Slums", park.ParkName);
        Assert.Equal("z_ghetto", park.Zone);
        var materials = P8Ps3ParkMaterials.Read(park.Main.ReadBytes(), token);
        var library = File.ReadAllBytes(libraryPath);
        var selected = new (uint Material, uint Shader, uint Technique, uint Texture, float UvScale)[]
        {
            (0x55BCB1A9, 0xD7C38057, 4, 0xD994E43A, 4f),
            (0x06CD6C6F, 0xD7C38057, 6, 0xD994E43A, 4f),
            (0x9E21B988, 0xDAC6AFD3, 4, 0x454D689C, 3f),
            (0xB6B380E7, 0x961C0A84, 7, 0x98249459, 1f)
        };
        foreach (var (key, shader, technique, texture, scale) in selected)
        {
            var material = materials[key];
            var input = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
            var metadata = Assert.IsType<P8Ps3ParkMaterialInfo>(material.P8Ps3Park);
            Assert.Equal(shader, input.ShaderChecksum);
            Assert.Equal(technique, input.RenderState[0]);
            Assert.Equal(LibrarySamplerRoles(library, shader, technique), metadata.SamplerRoles);
            Assert.Equal(0, input.DiffuseTextureIndex);
            Assert.Equal(texture, Assert.Single(material.Passes).TextureChecksum);
            Assert.Equal(0, metadata.DiffuseUvSet);
            Assert.Equal(scale, metadata.DiffuseUvScale);
        }

        var unresolvedCoverage = materials[0x1FD65D2E];
        var pass = Assert.Single(unresolvedCoverage.Passes);
        Assert.Equal(0xBFC0CF89u, pass.TextureChecksum);
        Assert.False(pass.HasColor);
        var sourceFactor = Assert.Single(unresolvedCoverage.NextGenPs3!.PixelProperties);
        Assert.Equal(0x3ED1F4F3u, BitConverter.SingleToUInt32Bits(sourceFactor.W));
    }

    [Fact]
    public void SkateShopResolvesTheRetailSamplerOrderAndDiffuseCoordinatesForEveryMaterial()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA");
        var packagePath = Path.Combine(data, "ZONES", "z_skateshop.pak.ps3");
        var vramPath = Path.Combine(data, "ZONES", "z_skateshop_vram.pak.ps3");
        var libraryPath = Path.Combine(data, "FXFILES", "materiallibrary.bin.ps3");
        Assert.SkipWhen(!File.Exists(packagePath) || !File.Exists(vramPath) || !File.Exists(libraryPath),
            "The original Project 8 PS3 Skate Shop package pair and shader library are unavailable.");

        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(packagePath, token);
        Assert.NotNull(park);
        Assert.Equal("z_skateshop", park.Zone);
        var materials = P8Ps3ParkMaterials.Read(park.Main.ReadBytes(), token);
        Assert.Equal(62, materials.Count);
        var library = File.ReadAllBytes(libraryPath);
        var techniques = materials.Values.GroupBy(m => (m.NextGenPs3!.ShaderChecksum, Technique: m.NextGenPs3.RenderState[0]))
            .ToArray();
        Assert.Equal(18, techniques.Length);
        foreach (var technique in techniques)
        {
            var roles = LibrarySamplerRoles(library, technique.Key.ShaderChecksum, technique.Key.Technique);
            var diffuseSlot = technique.Key is (0x43A2DD72, 1 or 3) ? 1 : 0;
            Assert.All(technique, material =>
            {
                var input = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
                var metadata = Assert.IsType<P8Ps3ParkMaterialInfo>(material.P8Ps3Park);
                Assert.Equal(roles, metadata.SamplerRoles);
                Assert.Equal(roles.Length, input.TextureChecksums.Count);
                Assert.Equal(diffuseSlot, input.DiffuseTextureIndex);
                Assert.Equal(input.TextureChecksums[diffuseSlot], Assert.Single(material.Passes).TextureChecksum);
            });
        }

        Assert.Equal(42, materials.Values.Select(m => m.Passes[0].TextureChecksum).Distinct().Count());
        Assert.Equal(22, materials.Values.Count(m => m.P8Ps3Park!.DiffuseUvSet == 1));
        Assert.Equal(40, materials.Values.Count(m => m.P8Ps3Park!.DiffuseUvSet == 0));
        var representative = new (uint Material, uint Texture, int UvSet, float UvScale)[]
        {
            (0x777A4B71, 0x419D64F6, 1, 1f),
            (0x67D7361B, 0x9E4FA4CD, 1, 1f),
            (0x147E3DCE, 0xDE1246D4, 1, 1f),
            (0xF95502C8, 0xD53D167C, 0, 1f),
            (0x231738EA, 0x113A98DA, 0, 0.5f)
        };
        foreach (var (key, texture, set, scale) in representative)
        {
            var material = materials[key];
            Assert.Equal(texture, material.Passes[0].TextureChecksum);
            Assert.Equal(set, material.P8Ps3Park!.DiffuseUvSet);
            Assert.Equal(scale, material.P8Ps3Park.DiffuseUvScale);
        }

        var interior = Assert.Single(materials[0x13DE5128].Passes);
        Assert.Equal(0xEFBFD722u, interior.TextureChecksum);
        Assert.True(interior.HasColor);
        Assert.Equal(0x3F29A9AAu, BitConverter.SingleToUInt32Bits(interior.Color.X));
        Assert.Equal(0x3EC4C4C6u, BitConverter.SingleToUInt32Bits(interior.Color.Y));
        Assert.Equal(0x3EC4C4C6u, BitConverter.SingleToUInt32Bits(interior.Color.Z));
        Assert.Equal(1f, interior.ColorW);
    }

    // Reads the retail MATL table independently of the production binding catalog.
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
            // The first word is the RSX unit. The third word indexes the scene texture array.
            var sourceSlot = checked((int)Read(library, entry + 8));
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
