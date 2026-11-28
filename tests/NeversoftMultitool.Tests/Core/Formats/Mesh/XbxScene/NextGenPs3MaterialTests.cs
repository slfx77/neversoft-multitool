using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NextGenPs3MaterialTests(TestPaths paths)
{
    [Theory]
    [InlineData(0x852105C8u, 1, 5)]
    [InlineData(0xCC90770Au, 0, 1)]
    public void NamedShaderProjectsItsOwnDiffuseSlotAndColor(uint shader, int slot, int colorIndex)
    {
        var bytes = Material(shader);
        var material = Assert.Single(NextGenPs3Materials.Read(bytes)!).Value;
        var pass = Assert.Single(material.Passes);
        Assert.Equal((uint)(0x12340000 + slot), pass.TextureChecksum);
        Assert.Equal(new Vector3(colorIndex + 1, 0.5f, 0.25f), pass.Color);
        Assert.Equal(0.75f, pass.ColorW);
        Assert.True(pass.HasColor);
        var original = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
        Assert.Equal(slot, original.DiffuseTextureIndex);
        Assert.Equal(4, original.TextureChecksums.Count);
        Assert.Equal(15, original.PixelProperties.Count);
        Assert.Equal(0xDEADBEEFu, original.RenderState[0]);

        // The retained inputs and published base pass are detached from the source bytes.
        Array.Clear(bytes);
        Assert.Equal(0x12340003u, original.TextureChecksums[3]);
        Assert.Equal(0u, pass.Flags);
        Assert.Equal(0u, pass.BlendMode);
    }

    [Fact]
    public void UnknownShaderKeepsSourceInputsWithoutGuessingAColorTexture()
    {
        var material = Assert.Single(NextGenPs3Materials.Read(Material(0x10203040))!).Value;
        Assert.Equal(0u, Assert.Single(material.Passes).TextureChecksum);
        Assert.False(material.Passes[0].HasColor);
        Assert.Null(material.NextGenPs3!.DiffuseTextureIndex);
        Assert.Equal(4, material.NextGenPs3.TextureChecksums.Count);
    }

    [Theory]
    [InlineData(0x852105C8u, 2u, 0x12340001u)]
    [InlineData(0xCC90770Au, 1u, 0x12340000u)]
    public void ReducedTechniqueDoesNotRequireUnusedAuxiliaryMaps(uint shader, uint count, uint expected)
    {
        var bytes = Material(shader);
        Write(bytes, 0x458, count);
        var material = Assert.Single(NextGenPs3Materials.Read(bytes)!).Value;
        Assert.Equal(expected, material.Passes[0].TextureChecksum);
    }

    [Theory]
    [InlineData(0x24, 0xFFFFFFFFu)]
    [InlineData(0x43C, 0x10u)]
    [InlineData(0x450, 0u)]
    [InlineData(0x458, 0xFFFFFFFFu)]
    [InlineData(0x45C, 0x50u)]
    public void MalformedExtentOrOverlappingArraysDoNotPublish(int offset, uint value)
    {
        var bytes = Material(0x852105C8);
        Write(bytes, offset, value);
        Assert.Throws<InvalidDataException>(() => NextGenPs3Materials.Read(bytes));
        Assert.Null(NextGenPs3Materials.ReadOptional(bytes));
    }

    [Fact]
    public void NonFiniteDiffuseColorDoesNotPublish()
    {
        var bytes = Material(0x852105C8);
        Write(bytes, 0x4A0 + 5 * 16, 0x7F800000);
        Assert.Throws<InvalidDataException>(() => NextGenPs3Materials.Read(bytes));
    }

    [Fact]
    public void PortableProjectionCarriesColorAndOriginalPixelsWithoutInferringXboxAlpha()
    {
        var material = Assert.Single(NextGenPs3Materials.Read(Material(0x852105C8))!).Value;
        using var image = new Image<Rgba32>(2, 1);
        image[0, 0] = new Rgba32(200, 30, 40, 0);
        image[1, 0] = new Rgba32(50, 60, 70, 128);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        var png = stream.ToArray();
        var document = new ModelDocument { Name = "ps3", SourceKind = ModelSourceKind.XbxScene };
        var render = new RenderMaterial { Name = "skin" };
        XbxSceneMaterials.Apply(document, render, material, checksum =>
        {
            Assert.Equal(0x12340001u, checksum);
            return png;
        }, null);
        Assert.Equal(new Vector4(6, 0.5f, 0.25f, 0.75f), render.BaseColor);
        Assert.Equal(ModelAlphaMode.Opaque, render.AlphaMode);
        Assert.Equal(0, render.TextureIndex);
        Assert.Equal(png, Assert.Single(document.Textures).PngBytes);
    }

    [Theory]
    [InlineData(XbxNativeSkinProfile.LaterPs3, 0.75f, 0.25f, -0.25f)]
    [InlineData(XbxNativeSkinProfile.ThawXen, 0.25f, 0.75f, 1.25f)]
    [InlineData(XbxNativeSkinProfile.LaterXen, 0.25f, 0.75f, 1.25f)]
    [InlineData(XbxNativeSkinProfile.None, 0.25f, 0.75f, 1.25f)]
    [InlineData(XbxNativeSkinProfile.Psp, 0.25f, 0.75f, 1.25f)]
    public void OnlyStrictPs3ProjectsBottomUpSourceUvsIntoPortableImageRows(
        XbxNativeSkinProfile profile, float firstV, float secondV, float thirdV)
    {
        XbxVertex[] source =
        [
            new() { Position = Vector3.Zero, TexCoord = new Vector2(0.125f, 0.25f) },
            new() { Position = Vector3.UnitX, TexCoord = new Vector2(0.625f, 0.75f) },
            new() { Position = Vector3.UnitY, TexCoord = new Vector2(-0.25f, 1.25f) }
        ];
        var scene = new NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene
        {
            NativeSkinProfile = profile,
            Materials = [],
            Links = [],
            Sectors =
            [
                new XbxSector
                {
                    Meshes = [new XbxMesh { Vertices = source, FaceIndices = [0, 1, 2], IsPreTriangulated = true }]
                }
            ]
        };
        var document = new ModelDocument { Name = "uv-origin", SourceKind = ModelSourceKind.XbxScene };
        XbxGeometryWriter.PopulateXbxScene(document, scene, null);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        Assert.Equal(1, document.TriangleCount);
        Assert.Collection(primitive.Vertices,
            vertex => Assert.Equal(new Vector2(0.125f, firstV), vertex.TexCoord),
            vertex => Assert.Equal(new Vector2(0.625f, secondV), vertex.TexCoord),
            vertex => Assert.Equal(new Vector2(-0.25f, thirdV), vertex.TexCoord));
        Assert.Equal(new Vector2(0.125f, 0.25f), source[0].TexCoord);
        Assert.Equal(new Vector2(0.625f, 0.75f), source[1].TexCoord);
        Assert.Equal(new Vector2(-0.25f, 1.25f), source[2].TexCoord);
    }

    [Fact]
    public void OriginalHawkKeepsEveryDrawAndBindsAuthoredDiffuseIdentities()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA");
        var skin = Path.Combine(root, "MODELS", "SKATER_PRO", "pro_hawk.skin.ps3");
        var skiv = Path.Combine(Path.GetDirectoryName(skin)!, "pro_hawk.skiv.ps3");
        var libraryPath = Path.Combine(root, "FXFILES", "materiallibrary.bin.ps3");
        Assert.SkipWhen(!File.Exists(skin) || !File.Exists(skiv) || !File.Exists(libraryPath),
            "Original Project 8 PS3 Hawk and shader-library fixtures are unavailable.");
        var vram = File.ReadAllBytes(skiv);
        var scene = NextGenSceneFile.ParseLaterPs3Skin("pro_hawk.skin.ps3", File.ReadAllBytes(skin), vram);
        Assert.Equal(13, scene.Materials.Length);
        var meshes = Assert.Single(scene.Sectors).Meshes;
        Assert.Equal(13, meshes.Length);
        Assert.Equal(7828, meshes.Sum(static mesh => mesh.TriangleCount));
        Assert.All(scene.Materials, static material => Assert.NotEqual(0u, material.Passes[0].TextureChecksum));
        var head = Assert.Single(scene.Materials, static material => material.Checksum == 0x055E3285);
        Assert.Equal(0xC3B1787Bu, head.Passes[0].TextureChecksum);
        var separate = Assert.Single(scene.Materials, static material => material.Checksum == 0x263ABB74);
        Assert.Equal(0xDA81BF15u, separate.Passes[0].TextureChecksum);

        var duplicated = File.ReadAllBytes(skin);
        Write(duplicated, 0x444, Read(duplicated, 0x30));
        Assert.Throws<InvalidDataException>(() => NextGenPs3Materials.Read(duplicated));
        var recovered = NextGenSceneFile.ParseLaterPs3Skin("pro_hawk.skin.ps3", duplicated, vram);
        Assert.Equal(XbxNativeSkinProfile.LaterPs3, recovered.NativeSkinProfile);
        Assert.Equal(7828, Assert.Single(recovered.Sectors).Meshes.Sum(static mesh => mesh.TriangleCount));
        Assert.All(recovered.Materials, static material => Assert.Equal(0u, material.Passes[0].TextureChecksum));

        // Independent original shader-library evidence: named Cg samplers and
        // original per-technique source-slot -> parameter mappings. These slots
        // deliberately differ; neither mesh order nor image appearance is used.
        var library = File.ReadAllBytes(libraryPath);
        Assert.Equal("MATL", System.Text.Encoding.ASCII.GetString(library, 0, 4));
        AssertShaderSlot(library, 0x2EA24, 17, "m_TopSampler", 0x36AAF4 + 12, 1);
        AssertShaderSlot(library, 0x2D1F8, 7, "m_TopSampler", 0x369738, 0);
    }

    private static void AssertShaderSlot(byte[] library, int parameters, int parameterIndex, string name,
        int mapping, uint sample)
    {
        var nameOffset = checked((int)Read(library, parameters + parameterIndex * 52) + 0x10C);
        var end = Array.IndexOf(library, (byte)0, nameOffset);
        Assert.Equal(name, System.Text.Encoding.ASCII.GetString(library, nameOffset, end - nameOffset));
        Assert.Equal(sample, Read(library, mapping));
        Assert.Equal(0x10000u + (uint)parameterIndex, Read(library, mapping + 4));
    }

    private static byte[] Material(uint shader)
    {
        var result = new byte[0x5A0];
        result[0x20] = 3;
        result[0x21] = 0x10;
        result[0x23] = 1;
        Write(result, 0x24, (uint)result.Length - 0x20);
        Write(result, 0x30, 0xABCDEF01);
        Write(result, 0x43C, 0x430);
        Write(result, 0x450, 0xBEEF0B0E);
        Write(result, 0x454, shader);
        Write(result, 0x458, 4);
        Write(result, 0x45C, 0x140);
        Write(result, 0x460, 0);
        Write(result, 0x464, 0x50);
        Write(result, 0x468, 15);
        Write(result, 0x46C, 0x50);
        Write(result, 0x470, 0xDEADBEEF);
        for (var i = 0; i < 15; i++)
        {
            var offset = 0x4A0 + i * 16;
            Write(result, offset, BitConverter.SingleToUInt32Bits(i + 1));
            Write(result, offset + 4, BitConverter.SingleToUInt32Bits(0.5f));
            Write(result, offset + 8, BitConverter.SingleToUInt32Bits(0.25f));
            Write(result, offset + 12, BitConverter.SingleToUInt32Bits(0.75f));
        }

        for (var i = 0; i < 4; i++)
        {
            Write(result, 0x590 + i * 4, (uint)(0x12340000 + i));
        }

        return result;
    }

    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

    private static void Write(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset, 4), value);
}
