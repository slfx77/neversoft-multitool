using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ThawXenRigidSceneTests(TestPaths paths)
{
    private const int FirstMaterial = 0x30;
    private const int SecondMaterial = FirstMaterial + 0x1DC;
    private const int FixedListSize = 0x10 + 2 * 0x1DC;
    private const int ExtensionSize = 16;
    private const int Scene = 0x20 + FixedListSize + ExtensionSize + 8;
    private const int Mesh = Scene + 0x170;
    private const uint MaterialKey = 0x89ABCDEF;

    [Theory]
    [InlineData("park.scn.xen")]
    [InlineData("worlds/worldzones/z_sm/z_sm_sfx_01D7F000.scn.mdl.xen")]
    public void FixedRecordsPrecedeOpaqueExtensionsAndKeepEverySourcePass(string name)
    {
        Assert.True(ThawXenRigidSceneFile.IsSceneName(name));
        var bytes = Fixture();
        var original = bytes.ToArray();
        var scene = ThawXenRigidSceneFile.Parse(name, bytes);
        var material = Assert.Single(scene.Materials, value => value.Checksum == MaterialKey);
        var projected = Assert.Single(material.Passes);
        Assert.Equal(0x11111111u, projected.TextureChecksum);
        Assert.Equal(new Vector3(0.5f, 0.25f, 0.75f), projected.Color);
        Assert.Equal(0.125f, projected.ColorW);
        Assert.True(projected.HasColor);
        Assert.False(material.SingleSided);
        Assert.Equal(0u, projected.Flags);
        Assert.Equal(0u, projected.BlendMode);
        var native = Assert.IsType<ThawXenV3MaterialInfo>(material.ThawXenV3);
        Assert.Equal(3, native.SourcePassCount);
        Assert.Equal(2, native.ColorPassCount);
        Assert.Equal(0xABCD0006u, native.SourcePasses[1].RawBlendWord);
        Assert.Equal(0x22222222u, native.SourcePasses[1].TextureChecksum);
        Assert.Equal(0x33333333u, native.SourcePasses[2].TextureChecksum);
        Assert.Equal(2, scene.Materials.Length); // Unreferenced authored material survives.
        Assert.Equal(XbxNativeSkinProfile.None, scene.NativeSkinProfile);
        var mesh = Assert.Single(Assert.Single(scene.Sectors).Meshes);
        Assert.Equal(new ushort[] { 0, 1, 2, 1, 3, 2 }, mesh.FaceIndices);
        Assert.Equal(new Vector2(0.25f, 0.625f), mesh.Vertices[0].TexCoord);
        Assert.Equal(original, bytes);
    }

    [Fact]
    public void ACompleteTableWithoutExtensionsAlsoBindsItsOriginalBase()
    {
        var withExtension = Fixture();
        var bytes = new byte[withExtension.Length - ExtensionSize];
        var extensionStart = 0x20 + FixedListSize;
        withExtension.AsSpan(0, extensionStart).CopyTo(bytes);
        withExtension.AsSpan(extensionStart + ExtensionSize).CopyTo(bytes.AsSpan(extensionStart));
        U32(bytes, 0x24, FixedListSize);
        var scene = ThawXenRigidSceneFile.Parse("park.scn.xen", bytes);
        Assert.Equal(2, scene.TotalTriangles);
        Assert.Equal(0x11111111u, Assert.Single(scene.Materials[0].Passes).TextureChecksum);
    }

    [Fact]
    public void AuthoredZeroTextureIsNotReplacedByAnotherPassOrMaterial()
    {
        var bytes = Fixture();
        U32(bytes, FirstMaterial + 0x58, 0);
        var scene = ThawXenRigidSceneFile.Parse("park.scn.xen", bytes);
        var material = Assert.Single(scene.Materials, value => value.Checksum == MaterialKey);
        Assert.Equal(0u, Assert.Single(material.Passes).TextureChecksum);
        Assert.Equal(0u, material.ThawXenV3!.SourcePasses[0].TextureChecksum);
    }

    [Fact]
    public void QualifiedRigidColorsReadOriginalBigEndianArgbWithoutChangingRecovery()
    {
        var bytes = Fixture();
        var original = bytes.ToArray();
        var qualified = ThawXenRigidSceneFile.Parse("park.scn.xen", bytes);
        var recovered = NextGenSceneFile.Parse(bytes);
        var actual = Assert.Single(Assert.Single(qualified.Sectors).Meshes).Vertices[0];
        var previous = Assert.Single(Assert.Single(recovered.Sectors).Meshes).Vertices[0];
        Assert.Equal(new Vector4(0.5f, 0.25f, 0.125f, 1f), actual.Color);
        Assert.Equal(new Vector4(0.25f, 0.5f, 1f, 0.125f), previous.Color);
        Assert.Equal(previous.Position, actual.Position);
        Assert.Equal(previous.TexCoord, actual.TexCoord);
        Assert.Equal(original, bytes);
    }

    [Theory]
    [InlineData("short fixed table")]
    [InlineData("extension outside file")]
    [InlineData("wrong extension end")]
    [InlineData("duplicate material")]
    [InlineData("missing draw material")]
    [InlineData("no passes")]
    [InlineData("too many passes")]
    [InlineData("no base role")]
    [InlineData("unknown role")]
    [InlineData("invalid addressing")]
    [InlineData("nonfinite base")]
    [InlineData("weighted sector")]
    [InlineData("version")]
    [InlineData("header size")]
    [InlineData("empty table")]
    [InlineData("short header")]
    public void MalformedQualifiedTablesAreNotRecoveredAsUntextured(string fault)
    {
        var bytes = Fixture();
        switch (fault)
        {
            case "short fixed table": U32(bytes, 0x24, FixedListSize - 1); break;
            case "extension outside file": U32(bytes, 0x24, uint.MaxValue); break;
            case "wrong extension end": U32(bytes, Scene - 8, 0); break;
            case "duplicate material": U32(bytes, SecondMaterial, MaterialKey); break;
            case "missing draw material": U32(bytes, Mesh + 0x14, 0x76543210); break;
            case "no passes": U32(bytes, FirstMaterial + 8, 0); break;
            case "too many passes": U32(bytes, FirstMaterial + 8, 7); break;
            case "no base role": U32(bytes, FirstMaterial + 0x40, 0x10024); break;
            case "unknown role": U32(bytes, FirstMaterial + 0x44, 0x30024); break;
            case "invalid addressing": U32(bytes, FirstMaterial + 0xE8, 0x00020000); break;
            case "nonfinite base": U32(bytes, FirstMaterial + 0x70, 0x7FC00000); break;
            case "weighted sector": U32(bytes, Scene + 0xA0 + 0x1C, 0x10); break;
            case "version": bytes[0x20] = 2; break;
            case "header size": bytes[0x21] = 0x0C; break;
            case "empty table": U16(bytes, 0x22, 0); break;
            case "short header": bytes = bytes[..0x24]; break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }

        Assert.Throws<InvalidDataException>(() => ThawXenRigidSceneFile.Parse("park.scn.xen", bytes));
    }

    [Theory]
    [InlineData("actor.skin.xen")]
    [InlineData("prop.mdl.xen")]
    [InlineData("park.scn.ps3")]
    public void UnrelatedNamesCannotSelectTheQualifiedReader(string name)
    {
        Assert.False(ThawXenRigidSceneFile.IsSceneName(name));
        Assert.Throws<InvalidDataException>(() => ThawXenRigidSceneFile.Parse(name, Fixture()));
    }

    [Fact]
    public void GenericRecoveryStillIgnoresMaterialsAndSkinStillRequiresItsFixedTable()
    {
        var bytes = Fixture();
        Assert.Throws<InvalidDataException>(() => NextGenSceneFile.ParseThawXenSkin("actor.skin.xen", bytes));
        U32(bytes, FirstMaterial + 8, 7);
        var recovered = NextGenSceneFile.Parse(bytes);
        Assert.Equal(2, recovered.TotalTriangles);
        Assert.Equal(0u, Assert.Single(Assert.Single(recovered.Materials).Passes).TextureChecksum);
        Assert.Null(Assert.Single(recovered.Materials).ThawXenV3);
    }

    [CorpusTheory]
    [InlineData("Z_SM/z_sm.pak/worlds/worldzones/z_sm/z_sm_sfx_01D7F000.scn.mdl.xen",
        948, 2426, 922, 4840, 0x2FA88, 0x60C705DAu, 0x0C14CF72u, 0xC5E47523u)]
    [InlineData("Z_BH/z_bh.pak/worlds/worldzones/z_bh/z_bh_sfx_0225B000.scn.mdl.xen",
        1382, 3449, 1366, 10600, 0x45BD0, 0x30061099u, 0x91A37970u, 0x0E6C4757u)]
    public void OriginalWorldsBindEveryDrawWithoutChangingGeometry(
        string relative, int materialCount, int drawCount, int usedMaterials, int extensionBytes,
        int knownRecord, uint knownMaterial, uint knownTexture, uint untexturedMaterial)
    {
        ArgumentNullException.ThrowIfNull(relative);
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!,
            "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)",
            "Compressed", "Worlds", "worldZones", relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.SkipWhen(!File.Exists(path), "Original THAW Xbox 360 main SCN is unavailable");
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(knownMaterial, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(knownRecord)));
        Assert.Equal(knownTexture, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(knownRecord + 0x58)));
        Assert.Equal(extensionBytes,
            (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x24)) - 0x10 - materialCount * 0x1DC);

        var recovered = NextGenSceneFile.Parse(bytes);
        var scene = ThawXenRigidSceneFile.Parse(Path.GetFileName(path), bytes);
        Assert.Equal(materialCount, scene.Materials.Length);
        Assert.Equal(recovered.TotalTriangles, scene.TotalTriangles);
        Assert.Equal(recovered.TotalVertices, scene.TotalVertices);
        Assert.Equal(recovered.Sectors.Length, scene.Sectors.Length);
        var originals = recovered.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
        var draws = scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
        Assert.Equal(drawCount, draws.Length);
        Assert.Equal(usedMaterials, draws.Select(static draw => draw.MaterialChecksum).Distinct().Count());
        var byKey = scene.Materials.ToDictionary(static material => material.Checksum);
        for (var i = 0; i < draws.Length; i++)
        {
            Assert.Equal(originals[i].MaterialChecksum, draws[i].MaterialChecksum);
            Assert.Equal(originals[i].Vertices.Length, draws[i].Vertices.Length);
            for (var vertex = 0; vertex < draws[i].Vertices.Length; vertex++)
            {
                var original = originals[i].Vertices[vertex];
                var actual = draws[i].Vertices[vertex];
                Assert.Equal(original.Position, actual.Position);
                Assert.Equal(original.Normal, actual.Normal);
                Assert.Equal(original.TexCoord, actual.TexCoord);
            }
            Assert.Equal(originals[i].FaceIndices, draws[i].FaceIndices);
            Assert.True(byKey.ContainsKey(draws[i].MaterialChecksum));
        }

        Assert.Equal(knownMaterial, draws[0].MaterialChecksum);
        Assert.Equal(knownTexture, Assert.Single(byKey[knownMaterial].Passes).TextureChecksum);
        Assert.Equal(0u, Assert.Single(byKey[untexturedMaterial].Passes).TextureChecksum);
        Assert.All(scene.Materials, static material => Assert.NotNull(material.ThawXenV3));
    }

    [CorpusTheory]
    [InlineData("Z_SM", "z_sm", "01D7F000", "007865A0", 2387, 7161)]
    [InlineData("Z_BH", "z_bh", "0225B000", "008DF100", 3395, 10185)]
    public void OriginalRigidColorsAgreeWithIndependentWindowsReader(
        string directory, string zone, string xenId, string pcId, int expectedDraws, int expectedPoints)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var xenPath = Path.Combine(paths.SampleBuildsDir!,
            "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)",
            "Compressed", "Worlds", "worldZones", directory, $"{zone}.pak",
            "worlds", "worldzones", zone, $"{zone}_sfx_{xenId}.scn.mdl.xen");
        var pcPath = Path.Combine(paths.SampleBuildsDir!,
            "Tony Hawk's American Wasteland (2006-3-1, PC - Final)",
            "Installed", "program files", "Aspyr Media, Inc", "THAW", "Game", "data",
            "worlds", "worldzones", directory, $"{zone}.pak", $"{pcId}.mdl");
        Assert.SkipWhen(!File.Exists(xenPath) || !File.Exists(pcPath),
            "Original THAW Xbox 360/Windows world twins are unavailable");
        var xen = ThawXenRigidSceneFile.Parse(Path.GetFileName(xenPath), File.ReadAllBytes(xenPath));
        var pc = ThawSceneFile.Parse(pcPath).Sectors.ToDictionary(static sector => sector.Checksum);
        var draws = 0;
        var points = 0;
        foreach (var sector in xen.Sectors)
        {
            if (!pc.TryGetValue(sector.Checksum, out var twin))
            {
                continue;
            }

            for (var mesh = 0; mesh < Math.Min(sector.Meshes.Length, twin.Meshes.Length); mesh++)
            {
                var actual = sector.Meshes[mesh];
                var expected = twin.Meshes[mesh];
                if (actual.MaterialChecksum != expected.MaterialChecksum ||
                    actual.Vertices.Length != expected.Vertices.Length || actual.Vertices.Length == 0)
                {
                    continue;
                }

                draws++;
                int[] samples = [0, actual.Vertices.Length / 2, actual.Vertices.Length - 1];
                foreach (var vertex in samples.Distinct())
                {
                    Assert.Equal(expected.Vertices[vertex].Color, actual.Vertices[vertex].Color);
                    points++;
                }
            }
        }

        Assert.Equal(expectedDraws, draws);
        Assert.Equal(expectedPoints, points);
    }

    private static byte[] Fixture()
    {
        var bytes = new byte[Scene + 0x450];
        for (var i = 4; i < 32; i += 4)
        {
            U32(bytes, i, 0xFAAABACA);
        }

        bytes[0x20] = 3;
        bytes[0x21] = 0x10;
        U16(bytes, 0x22, 2);
        U32(bytes, 0x24, FixedListSize + ExtensionSize);
        U32(bytes, 0x28, 0x10);
        U32(bytes, 0x2C, uint.MaxValue);
        Material(bytes, FirstMaterial, MaterialKey);
        Material(bytes, SecondMaterial, 0x12345678);
        // A nonzero tail resembling neither another fixed record nor a sentinel.
        bytes.AsSpan(0x20 + FixedListSize, ExtensionSize).Fill(0xA5);
        U32(bytes, Scene - 8, 0xBABEFACE);
        U32(bytes, Scene + 0x78, 1);
        U32(bytes, Scene + 0x7C, 0xA0);
        U32(bytes, Scene + 0x80, 0xE0);
        U32(bytes, Scene + 0x8C, 0x170);
        U32(bytes, Scene + 0xA4, 0xFEDCBA98);
        U32(bytes, Scene + 0xE0 + 0x5C, 1);
        U32(bytes, Mesh + 0x14, MaterialKey);
        bytes[Mesh + 0x18] = 0x0C;
        bytes[Mesh + 0x19] = 0x10;
        bytes[Mesh + 0x1A] = 0x18;
        bytes[Mesh + 0x1B] = 0x14;
        U16(bytes, Mesh + 0x20, 4);
        U16(bytes, Mesh + 0x22, 4);
        U32(bytes, Mesh + 0x50, 0x300);
        U32(bytes, Mesh + 0x5C, 4 * 32);
        U32(bytes, Mesh + 0x70, 0x400);
        for (var i = 0; i < 4; i++)
        {
            var vertex = Scene + 0x314 + i * 32;
            F32(bytes, vertex, i & 1);
            F32(bytes, vertex + 4, i >> 1);
            U32(bytes, vertex + 12, 511u << 20);
            U32(bytes, vertex + 20, 0x80402010);
            F32(bytes, vertex + 24, i + 0.25f);
            F32(bytes, vertex + 28, i + 0.375f);
            U16(bytes, Scene + 0x414 + i * 2, (ushort)i);
        }

        return bytes;
    }

    private static void Material(byte[] bytes, int record, uint key)
    {
        U32(bytes, record, key);
        U32(bytes, record + 8, 3);
        U32(bytes, record + 0x0C, 0xAA01CCDD);
        for (var pass = 0; pass < 3; pass++)
        {
            U32(bytes, record + 0x40 + pass * 4, pass == 1 ? 0x11024u : 0x1024u);
            U32(bytes, record + 0x58 + pass * 4, 0x11111111u * (uint)(pass + 1));
            var color = record + 0x70 + pass * 16;
            F32(bytes, color, 0.5f);
            F32(bytes, color + 4, 0.25f);
            F32(bytes, color + 8, 0.75f);
            F32(bytes, color + 12, 0.125f);
        }

        U32(bytes, record + 0xD4, 0xABCD0006);
    }

    private static void U32(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
    }

    private static void U16(byte[] bytes, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), value);
    }

    private static void F32(byte[] bytes, int offset, float value)
    {
        BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(offset), value);
    }
}
