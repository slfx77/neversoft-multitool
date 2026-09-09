using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspGeMaterialMetadataTests(TestPaths paths)
{
    [Theory]
    [InlineData(0u, 0u, 0x32u, 0xFF0207u, ModelAlphaMode.Opaque)]
    [InlineData(0u, 1u, 0x32u, 0xFF0207u, ModelAlphaMode.Mask)]
    [InlineData(1u, 0u, 0x32u, 0xFF0207u, ModelAlphaMode.Blend)]
    [InlineData(1u, 1u, 0x32u, 0xFF0207u, ModelAlphaMode.Blend)]
    [InlineData(1u, 0u, 0x12u, 0xFF0207u, ModelAlphaMode.Opaque)]
    [InlineData(0u, 1u, 0x32u, 0x7F0207u, ModelAlphaMode.Opaque)]
    [InlineData(0u, 1u, 0x32u, 0xFF0202u, ModelAlphaMode.Opaque)]
    public void GeometryWriter_UsesExplicitGeEnableAndFunctionsNotImageAlphaOrXboxBlend(
        uint blendEnable, uint testEnable, uint blend, uint test, ModelAlphaMode expected)
    {
        var state = DefaultState() with
        {
            AlphaBlendEnable = blendEnable,
            AlphaTestEnable = testEnable,
            Blend = blend,
            AlphaTest = test
        };
        var png = MakePng();
        var document = CreateDocument(state, png);
        var material = Assert.Single(document.Materials);
        Assert.Equal(expected, material.AlphaMode);
        if (expected == ModelAlphaMode.Mask)
        {
            Assert.Equal(2 / 255f, material.AlphaCutoff);
        }

        Assert.Equal(0, material.TextureIndex);
        Assert.Equal(png, Assert.Single(document.Textures).PngBytes);
        Assert.True(material.DoubleSided);
        Assert.Equal(1, document.TriangleCount);
        var metadata = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
        Assert.Equal(state, metadata.State);
        Assert.Equal(blendEnable == 1 && blend != 0x32, metadata.BlendUnapplied);
        Assert.True(metadata.BaseTextureBound);
        Assert.True(metadata.RgbDoublingUnapplied);
        // The source XbxPass deliberately says additive: a PSP material must
        // never enter the unrelated Xbox framebuffer bake or histogram path.
        Assert.DoesNotContain(material.NativeMetadata, item => item is XbxMaterialRenderMetadata);
    }

    [Theory]
    [InlineData(0x102u, "generated_coordinates_unapplied")]
    [InlineData(1u, "generated_coordinates_unapplied")]
    [InlineData(null, "mapping_unspecified")]
    public void GeneratedOrUnknownMapping_RetainsPixelsWithoutBindingThemToStoredUvs(uint? mapMode, string status)
    {
        var png = MakePng();
        var state = DefaultState() with { MapMode = mapMode, MapLights = 0x201 };
        var document = CreateDocument(state, png);
        var material = Assert.Single(document.Materials);
        Assert.Null(material.TextureIndex);
        Assert.Equal(png, Assert.Single(document.Textures).PngBytes);
        var metadata = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
        Assert.True(metadata.BaseTextureDecoded);
        Assert.False(metadata.BaseTextureBound);
        Assert.Equal(status, metadata.BindingStatus);
        Assert.Equal(0x201u, metadata.State.MapLights);
        Assert.Equal(1, document.TriangleCount);

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        Assert.False(json.RootElement.TryGetProperty("images", out _));
        Assert.False(json.RootElement.TryGetProperty("textures", out _));
        var extras = json.RootElement.GetProperty("materials")[0].GetProperty("extras")
            .GetProperty("neversoftPspGeMaterial");
        Assert.True(extras.GetProperty("baseTextureDecoded").GetBoolean());
        Assert.False(extras.GetProperty("baseTextureBound").GetBoolean());
        Assert.False(extras.TryGetProperty("baseTextureRetained", out _));
    }

    [Theory]
    [InlineData(0u, 0x10100u, "texturing_disabled_or_unspecified")]
    [InlineData(1u, 0x10103u, "texture_function_unapplied")]
    [InlineData(1u, 0x10000u, "texture_function_unapplied")]
    [InlineData(1u, null, "texture_function_unapplied")]
    public void DisabledOrUnprojectedTextureState_RemainsExplicit(uint textureEnable, uint? function, string status)
    {
        var document = CreateDocument(DefaultState() with
        {
            TextureEnable = textureEnable,
            TextureFunction = function
        }, MakePng());
        var material = Assert.Single(document.Materials);
        Assert.Null(material.TextureIndex);
        Assert.Equal(status, Assert.IsType<PspGeMaterialRenderMetadata>(
            Assert.Single(material.NativeMetadata)).BindingStatus);
    }

    [Fact]
    public void ManifestAndGlb_RetainRawRegistersAppearanceLimitsAndExactWrapFilter()
    {
        var state = DefaultState() with
        {
            TextureWrap = 0x100,
            CullEnable = 0,
            CullMode = 1,
            AlphaBlendEnable = 1,
            AlphaTestEnable = 1,
            Blend = 0x32,
            BlendFixA = 0x102030,
            BlendFixB = null,
            MapLights = 0x201,
            LightingEnable = 1,
            MaterialSpecularColor = 0x6E4F42,
            MaterialSpecularExponentRaw = 0x418000
        };
        var document = CreateDocument(state, MakePng());
        var manifest = BlendPackageManifest.FromDocument(document, "psp-material.blend");
        var raw = Assert.Single(Assert.Single(manifest.Materials).NativeMetadata);
        Assert.Equal("psp_ge_material", raw["kind"]);
        Assert.Equal("base_texture_approximation", raw["portableAppearance"]);
        Assert.Equal("bound_authored_uv", raw["bindingStatus"]);
        Assert.True(Assert.IsType<bool>(raw["baseTextureDecoded"]));
        Assert.True(Assert.IsType<bool>(raw["baseTextureBound"]));
        Assert.True(Assert.IsType<bool>(raw["rgbDoublingUnapplied"]));
        Assert.True(Assert.IsType<bool>(raw["lightingUnapplied"]));
        Assert.Equal(1u, raw["lightingEnable"]);
        Assert.Equal(0x6E4F42u, raw["materialSpecularColor"]);
        Assert.Equal(0x418000u, raw["materialSpecularExponentRaw"]);
        Assert.True(Assert.IsType<bool>(raw["alphaTestUnapplied"])); // glTF BLEND cannot also alpha-test.
        Assert.True(Assert.IsType<bool>(raw["nativeMipChainUnapplied"]));
        Assert.False(Assert.IsType<bool>(raw["cullUnapplied"]));
        Assert.Equal(0x30001u, raw["textureMode"]);
        Assert.Equal(0x10100u, raw["textureFunction"]);
        Assert.Equal(0xFF0207u, raw["alphaTest"]);
        Assert.Equal(0x102030u, raw["blendFixA"]);
        Assert.Null(raw["blendFixB"]);
        Assert.Equal(0x201u, raw["mapLights"]);

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        var material = json.RootElement.GetProperty("materials")[0];
        Assert.Equal("BLEND", material.GetProperty("alphaMode").GetString());
        var extras = material.GetProperty("extras").GetProperty("neversoftPspGeMaterial");
        Assert.Equal("psp_ge_material", extras.GetProperty("kind").GetString());
        Assert.Equal(0x10100u, extras.GetProperty("textureFunction").GetUInt32());
        Assert.True(extras.GetProperty("rgbDoublingUnapplied").GetBoolean());
        Assert.True(extras.GetProperty("lightingUnapplied").GetBoolean());
        Assert.Equal(1u, extras.GetProperty("lightingEnable").GetUInt32());
        Assert.Equal(0x6E4F42u, extras.GetProperty("materialSpecularColor").GetUInt32());
        Assert.Equal(0x418000u, extras.GetProperty("materialSpecularExponentRaw").GetUInt32());
        Assert.True(extras.GetProperty("alphaTestUnapplied").GetBoolean());
        Assert.True(extras.GetProperty("nativeMipChainUnapplied").GetBoolean());
        Assert.False(material.GetProperty("extras").TryGetProperty("neversoftBlendClass", out _));
        var sampler = Assert.Single(json.RootElement.GetProperty("samplers").EnumerateArray());
        Assert.Equal(10497, sampler.TryGetProperty("wrapS", out var wrapS) ? wrapS.GetInt32() : 10497);
        Assert.Equal(33071, sampler.GetProperty("wrapT").GetInt32());
        Assert.Equal(9987, sampler.GetProperty("minFilter").GetInt32());
        Assert.Equal(9729, sampler.GetProperty("magFilter").GetInt32());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0u, 0u)]
    [InlineData(0x123456u, 0x418000u)]
    [InlineData(0xFFFFFFu, 0x7FC123u)]
    public void SpecularMetadata_RetainsRawPayloadWithoutChangingPortableAppearance(uint? color, uint? exponent)
    {
        var png = MakePng();
        var control = CreateDocument(DefaultState(), png);
        var document = CreateDocument(DefaultState() with
        {
            MaterialSpecularColor = color,
            MaterialSpecularExponentRaw = exponent
        }, png);
        var material = Assert.Single(document.Materials);
        var ordinary = Assert.Single(control.Materials);
        Assert.Equal(ordinary.BaseColor, material.BaseColor);
        Assert.Equal(ordinary.AlphaMode, material.AlphaMode);
        Assert.Equal(ordinary.AlphaCutoff, material.AlphaCutoff);
        Assert.Equal(ordinary.DoubleSided, material.DoubleSided);
        Assert.Equal(ordinary.TextureIndex, material.TextureIndex);
        Assert.Equal(control.Meshes[0].Primitives[0].Vertices, document.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(control.Meshes[0].Primitives[0].Indices, document.Meshes[0].Primitives[0].Indices);
        Assert.Equal(png, Assert.Single(document.Textures).PngBytes);
        var metadata = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
        Assert.True(metadata.LightingUnapplied);
        Assert.True(metadata.RgbDoublingUnapplied);
        var manifest = BlendPackageManifest.FromDocument(document, "raw-specular.blend");
        var raw = Assert.Single(Assert.Single(manifest.Materials).NativeMetadata);
        Assert.Equal(color, raw["materialSpecularColor"]);
        Assert.Equal(exponent, raw["materialSpecularExponentRaw"]);
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "raw-specular.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var serializedManifest = JsonDocument.Parse(manifestStream);
        var serializedRaw = serializedManifest.RootElement.GetProperty("Materials")[0]
            .GetProperty("NativeMetadata")[0];
        Assert.Equal(color, NullableUInt(serializedRaw.GetProperty("materialSpecularColor")));
        Assert.Equal(exponent, NullableUInt(serializedRaw.GetProperty("materialSpecularExponentRaw")));

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        var extras = json.RootElement.GetProperty("materials")[0].GetProperty("extras")
            .GetProperty("neversoftPspGeMaterial");
        Assert.Equal(color, NullableUInt(extras.GetProperty("materialSpecularColor")));
        Assert.Equal(exponent, NullableUInt(extras.GetProperty("materialSpecularExponentRaw")));
        Assert.True(extras.GetProperty("lightingUnapplied").GetBoolean());
        Assert.True(extras.GetProperty("rgbDoublingUnapplied").GetBoolean());

        static uint? NullableUInt(JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Null ? null : element.GetUInt32();
        }
    }

    [Theory]
    [InlineData(0u, 1)]
    [InlineData(0x102u, 0)]
    public void ExportResult_CountsEmittedMaterialsAndTexturesNotIntermediateResources(uint mapMode, int textureCount)
    {
        using var temp = new TempDirectory(paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput"));
        var document = CreateDocument(DefaultState() with { MapMode = mapMode }, MakePng());
        document.Materials.Add(new RenderMaterial { Name = "unused-material" });
        Assert.Equal(2, document.Materials.Count);
        Assert.Single(document.Textures);

        var result = new GltfModelExporter().Export(document, new MeshExportRequest { OutputDirectory = temp.Path });
        var glb = File.ReadAllBytes(Assert.Single(result.OutputPaths));
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        Assert.Single(json.RootElement.GetProperty("materials").EnumerateArray());
        Assert.Equal(1, result.MaterialCount);
        Assert.Equal(textureCount, result.TextureCount);
        Assert.Equal(textureCount, json.RootElement.TryGetProperty("textures", out var textures)
            ? textures.GetArrayLength()
            : 0);
        Assert.Equal(textureCount, json.RootElement.TryGetProperty("images", out var images)
            ? images.GetArrayLength()
            : 0);
        Assert.Equal(1, result.Triangles);
    }

    [Theory]
    [InlineData(0u, 0u, false)]
    [InlineData(1u, 0u, false)]
    [InlineData(1u, 1u, false)]
    [InlineData(1u, null, true)]
    [InlineData(1u, 2u, true)]
    [InlineData(null, null, true)]
    public void CullProjection_RequiresExplicitEnableAndKnownFrontFace(uint? enable, uint? mode, bool unapplied)
    {
        var document = CreateDocument(DefaultState() with { CullEnable = enable, CullMode = mode }, MakePng());
        var material = Assert.Single(document.Materials);
        Assert.Equal(enable != 1 || mode is not (0 or 1), material.DoubleSided);
        var metadata = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
        Assert.Equal(unapplied, metadata.CullUnapplied);
        Assert.Equal(enable, metadata.State.CullEnable);
        Assert.Equal(mode, metadata.State.CullMode);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(128u)]
    [InlineData(254u)]
    [InlineData(255u)]
    public void MaskReference_IsNormalizedExactlyOnceBeforeBothExporters(uint reference)
    {
        var document = CreateDocument(DefaultState() with
        {
            AlphaTestEnable = 1,
            AlphaTest = 0xFF0007 | (reference << 8)
        }, MakePng());
        var material = Assert.Single(document.Materials);
        Assert.Equal(ModelAlphaMode.Mask, material.AlphaMode);
        Assert.Equal(reference / 255f, material.AlphaCutoff);
        var manifest = BlendPackageManifest.FromDocument(document, "psp-mask.blend");
        Assert.Equal(material.AlphaCutoff, Assert.Single(manifest.Materials).AlphaCutoff);
        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        var raw = json.RootElement.GetProperty("materials")[0];
        Assert.Equal("MASK", raw.GetProperty("alphaMode").GetString());
        Assert.Equal(material.AlphaCutoff, raw.TryGetProperty("alphaCutoff", out var cutoff)
            ? cutoff.GetSingle()
            : 0.5f);
    }

    [Theory]
    [InlineData(0u, 0u, 0x10100u, false, false)]
    [InlineData(1u, 0u, 0x10100u, true, false)]
    [InlineData(1u, 1u, 0x10100u, true, true)]
    [InlineData(1u, 0u, 0x100u, false, false)]
    [InlineData(null, null, 0x10100u, true, true)]
    public void AppearanceFlags_DistinguishDisabledLightingAndInactiveTextureDoubling(
        uint? textureEnable, uint? lightingEnable, uint function, bool doublingUnapplied, bool lightingUnapplied)
    {
        var document = CreateDocument(DefaultState() with
        {
            TextureEnable = textureEnable,
            LightingEnable = lightingEnable,
            TextureFunction = function
        }, MakePng());
        var metadata = Assert.IsType<PspGeMaterialRenderMetadata>(
            Assert.Single(Assert.Single(document.Materials).NativeMetadata));
        Assert.Equal(doublingUnapplied, metadata.RgbDoublingUnapplied);
        Assert.Equal(lightingUnapplied, metadata.LightingUnapplied);
    }

    [Theory]
    [InlineData(0u, 9728, 9728)]
    [InlineData(0x101u, 9729, 9729)]
    [InlineData(4u, 9984, 9728)]
    [InlineData(5u, 9985, 9728)]
    [InlineData(6u, 9986, 9728)]
    [InlineData(0x107u, 9987, 9729)]
    public void Glb_ProjectsTheGeSamplerWithoutBorrowingXboxFilterCodes(uint filter, int min, int mag)
    {
        var document = CreateDocument(DefaultState() with { TextureFilter = filter }, MakePng());
        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
        var sampler = Assert.Single(json.RootElement.GetProperty("samplers").EnumerateArray());
        Assert.Equal(min, sampler.GetProperty("minFilter").GetInt32());
        Assert.Equal(mag, sampler.GetProperty("magFilter").GetInt32());
    }

    private static PspGeMaterialInfo DefaultState()
    {
        return new PspGeMaterialInfo(
            0, 1, 0, 0,
            0x10100, 0x107, 0,
            0xFF0207, 0x32, null, null,
            0, null, 0, 0x30001);
    }

    private static ModelDocument CreateDocument(PspGeMaterialInfo state, byte[] png)
    {
        const uint materialKey = 0x50535001;
        var scene = new ParsedXbxScene
        {
            Materials =
            [
                new XbxMaterial
                {
                    Checksum = materialKey, NameChecksum = materialKey, PspGe = state,
                    NumPasses = 1, AlphaCutoff = 200,
                    Passes = [new XbxPass { TextureChecksum = 0x50535002, BlendMode = 1 }]
                }
            ],
            Links = [],
            Sectors =
            [
                new XbxSector
                {
                    Checksum = 1,
                    Meshes =
                    [
                        new XbxMesh
                        {
                            MaterialChecksum = materialKey,
                            Vertices =
                            [
                                new XbxVertex { Position = Vector3.Zero, TexCoord = Vector2.Zero },
                                new XbxVertex { Position = Vector3.UnitX, TexCoord = Vector2.UnitX },
                                new XbxVertex { Position = Vector3.UnitY, TexCoord = Vector2.UnitY }
                            ],
                            FaceIndices = [0, 1, 2], IsPreTriangulated = true
                        }
                    ]
                }
            ]
        };
        var document = new ModelDocument { Name = "psp-ge", SourceKind = ModelSourceKind.XbxScene };
        document.Materials.Add(new RenderMaterial { Name = "psp-ge-material" });
        XbxGeometryWriter.PopulateXbxScene(document, scene, _ => png);
        return document;
    }

    private static byte[] MakePng()
    {
        using var image = new Image<Rgba32>(2, 1);
        image[0, 0] = new Rgba32(20, 40, 80, 0);
        image[1, 0] = new Rgba32(30, 60, 120, 255);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory(string root)
        {
            Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root,
                "psp-ge-material-export-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}