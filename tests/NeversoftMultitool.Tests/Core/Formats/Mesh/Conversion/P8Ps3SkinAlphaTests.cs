// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3SkinAlphaTests(TestPaths paths)
{
    private const uint AdamsOpaqueTextureBlendMaterial = 0xD2BC2C44;

    [Theory]
    [InlineData(0x0Du, 0u, 20, ModelAlphaMode.Mask, true)]
    [InlineData(0x0Du, 3u, 0, ModelAlphaMode.Blend, true)]
    [InlineData(0x0Bu, 3u, 16, ModelAlphaMode.Blend, true)]
    [InlineData(0x0Bu, 3u, 32, ModelAlphaMode.Blend, true)]
    [InlineData(0x45u, 0u, 20, ModelAlphaMode.Opaque, false)]
    [InlineData(0x4Du, 3u, 20, ModelAlphaMode.Blend, false)]
    [InlineData(0x0Du, 0u, 0, ModelAlphaMode.Opaque, true)]
    public void SourceStateControlsCoverageWithoutMultiplyingUnrelatedAlpha(uint flags, uint blend, byte cutoff,
        ModelAlphaMode expectedMode, bool testEnabled)
    {
        var document = Create(flags, blend, cutoff);
        var material = Assert.Single(document.Materials);
        var metadata = Assert.Single(material.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        Assert.Equal(flags, metadata.Flags);
        Assert.Equal(blend, metadata.BlendMode);
        Assert.Equal(cutoff, metadata.CutoffByte);
        Assert.Equal(testEnabled, metadata.AlphaTestEnabled);
        Assert.Equal(expectedMode, material.AlphaMode);
        Assert.Equal(new Vector4(.75f, .5f, .25f, 1), material.BaseColor);
        if (testEnabled)
        {
            Assert.Equal(cutoff / 255f, material.AlphaCutoff);
        }
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        Assert.All(primitive.Vertices, vertex => Assert.Equal(new Vector4(.2f, .4f, .6f, 1), vertex.Color));
        var raw = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        Assert.Equal(.25f, raw.Materials[0].Passes[0].ColorW);
        Assert.All(raw.Sectors[0].Meshes[0].Vertices, vertex => Assert.Equal(.375f, vertex.Color.W));

        var scene = Adapt(document);
        var prepared = Assert.Single(scene.Materials);
        Assert.Equal((SceneAlphaMode)expectedMode, prepared.AlphaMode);
        Assert.Equal(testEnabled && expectedMode == ModelAlphaMode.Blend ? cutoff / 255f : (float?)null,
            prepared.BlendAlphaCutoff);
        Assert.Equal(testEnabled && expectedMode == ModelAlphaMode.Mask ? SceneMaskEdge.Exact : SceneMaskEdge.Smoothed,
            prepared.MaskEdge);
        Assert.Equal(1f, prepared.BaseColor.W);
        Assert.All(Assert.Single(Assert.Single(scene.Meshes).Primitives).Vertices,
            vertex => Assert.Equal(1f, vertex.Color.W));
        Assert.Equal(document.Textures[0].PngBytes, Assert.Single(scene.Images).CopyContent());
        AssertAlphaMetadata(material, prepared, XbxNativeSkinProfile.LaterPs3);
    }

    [Fact]
    public void OriginalHairReferenceKeepsTheEqualAlphaTexelAndPartialCoverage()
    {
        var document = Create(0x0D, 0, 20);
        var material = Assert.Single(Adapt(document).Materials);
        Assert.Equal(SceneAlphaMode.Mask, material.AlphaMode);
        using var image = Image.Load<Rgba32>(document.Textures[0].PngBytes!);
        // MASK discards values below its threshold. Equality must not be rounded
        // up to the next byte, and the original image must retain fractional alpha.
        Assert.True(image[0, 0].A / 255f < material.AlphaCutoff);
        Assert.Equal(image[1, 0].A / 255f, material.AlphaCutoff);
        Assert.Equal((byte)96, image[2, 0].A);
        Assert.Equal((byte)255, image[3, 0].A);
    }

    [Theory]
    [InlineData(20, 0x3DA0A0A1, ModelAlphaMode.Mask)]
    [InlineData(3, 0x3C40C0C2, ModelAlphaMode.Blend)]
    public void Project8Xbox360RejectsEqualityAtTheOriginalFloatReference(byte cutoff, int referenceBits,
        ModelAlphaMode mode)
    {
        var material = new RenderMaterial { Name = "Xbox 360 skin", AlphaMode = mode, AlphaCutoff = cutoff / 255f };
        material.NativeMetadata.Add(new NextGenSkinAlphaMetadata(XbxNativeSkinProfile.LaterXen, 1, 0x0D,
            mode == ModelAlphaMode.Blend ? 3u : 0u, cutoff, 1f));

        var prepared = P8SkinSceneAdapter.CreateMaterial(material, null);
        Assert.Equal(referenceBits + 1, BitConverter.SingleToInt32Bits(prepared.AlphaCutoff));
        Assert.Equal(mode == ModelAlphaMode.Mask ? SceneMaskEdge.Exact : SceneMaskEdge.Smoothed, prepared.MaskEdge);
        Assert.Equal(mode == ModelAlphaMode.Blend ? prepared.AlphaCutoff : (float?)null, prepared.BlendAlphaCutoff);
        Assert.Equal(cutoff / 255f, material.AlphaCutoff);
    }

    [Fact]
    public void MissingOriginalImageDoesNotClaimTextureAlphaOrAlterVertexAlpha()
    {
        var document = Create(0x0D, 0, 20, includePixels: false);
        Assert.Empty(document.Textures);
        Assert.Empty(Assert.Single(document.Materials).NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        Assert.All(Assert.Single(Assert.Single(document.Meshes).Primitives).Vertices,
            vertex => Assert.Equal(.375f, vertex.Color.W));
        Assert.False(P8SkinSceneAdapter.TryAdapt(document, "missing.skin.ps3", out _, out _,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(XbxNativeSkinProfile.LaterXen, 0x852105C8u, 1u, 0u)]
    [InlineData(XbxNativeSkinProfile.ThawXen, 0x852105C8u, 1u, 0u)]
    [InlineData(XbxNativeSkinProfile.LaterPs3, 0xCC90770Au, 1u, 0u)]
    [InlineData(XbxNativeSkinProfile.LaterPs3, 0x852105C8u, 2u, 0u)]
    [InlineData(XbxNativeSkinProfile.LaterPs3, 0x852105C8u, 1u, 7u)]
    public void UnverifiedProgramRetainsItsExistingAlphaProjection(XbxNativeSkinProfile profile,
        uint shader, uint technique, uint blend)
    {
        var document = Create(0x0D, blend, 20, profile, shader, technique);
        var material = Assert.Single(document.Materials);
        Assert.Empty(material.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        Assert.Equal(ModelAlphaMode.Opaque, material.AlphaMode);
        Assert.Equal(.25f, material.BaseColor.W);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        Assert.All(primitive.Vertices, vertex => Assert.Equal(.375f, vertex.Color.W));
    }

    [CorpusTheory]
    [InlineData(false, "Nyjah Huston", 0u, 20, 0x0Du, new uint[] { 0x454861C7, 0x89F8BC6C, 0xFEFF8CFA })]
    [InlineData(false, "Bob Burnquist", 3u, 0, 0x0Du, new uint[] { 0x2971F3F7, 0xFED0D26C })]
    [InlineData(true, "Tony Hawk", 3u, 0, 0x0Du, new uint[] { 0x3BD0EBD9, 0xBECB1113, 0x4CD7DB4F })]
    [InlineData(true, "Nyjah Huston", 0u, 20, 0x0Du, new uint[] { 0x454861C7, 0x89F8BC6C, 0xFEFF8CFA })]
    [InlineData(false, "Lyn-z Adams Hawkins", 3u, 16, 0x0Bu,
        new uint[] { AdamsOpaqueTextureBlendMaterial, 0xD50C4BC3, 0xA831A97F })]
    [InlineData(false, "Lyn-z Adams Hawkins", 3u, 32, 0x0Bu,
        new uint[] { 0x0E7B3089, 0xE71895BC, 0xE07551A5, 0x7E11C406, 0x797C001F, 0x97726133, 0x0916F490 })]
    public void OriginalCoverageReachesBothStaticAndPosedNativeMaterials(bool xbox360, string actorName,
        uint blend, byte cutoff, uint flags, uint[] checksums)
    {
        ArgumentNullException.ThrowIfNull(checksums);
        var token = TestContext.Current.CancellationToken;
        var actor = Entry(actorName, xbox360, token);
        var source = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Skin,
            FileName = actor.Skin.EntryName,
            OutputStem = actor.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(source.NativeSource).Scene;
        var still = Adapt(source);
        var posed = P8SkaterModel.Build(actor, token);
        Assert.Equal(source.TriangleCount, posed.TriangleCount);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(posed, actor.Skin.DisplayName,
            out var scene, out var reason, token), reason);

        foreach (var checksum in checksums)
        {
            var index = Array.FindIndex(native.Materials, material => material.Checksum == checksum);
            Assert.True(index >= 0);
            var material = native.Materials[index];
            var (shader, state) = xbox360
                ? (Assert.IsType<NextGenXenMaterialInfo>(material.NextGenXen).ShaderChecksum, material.NextGenXen!.RenderState)
                : (Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3).ShaderChecksum, material.NextGenPs3!.RenderState);
            Assert.Equal(0x852105C8u, shader);
            Assert.Equal(1u, state[0]);
            Assert.Equal(flags, state[1]);
            Assert.Equal(blend, state[4]);
            Assert.Equal((uint)cutoff, state[xbox360 ? 6 : 5] >> 24);
            if (actorName == "Tony Hawk")
            {
                Assert.Equal(0x318D4B77u, material.Passes[0].TextureChecksum);
            }
            var hasTransparentTexels = checksum != AdamsOpaqueTextureBlendMaterial;
            AssertOriginalMaterial(source, index, blend, cutoff, hasTransparentTexels);
            AssertNativeMaterial(source, still, index);
            AssertOriginalMaterial(posed, index, blend, cutoff, hasTransparentTexels);
            AssertNativeMaterial(posed, scene!, index);
        }

        if (actorName is "Bob Burnquist" or "Tony Hawk")
        {
            var bodyChecksum = xbox360 ? 0xB950D6F3u : 0x39071D7Du;
            var bodyIndex = Array.FindIndex(native.Materials, material => material.Checksum == bodyChecksum);
            Assert.True(bodyIndex >= 0);
            if (xbox360)
            {
                // This diffuse image also has fractional alpha. Its own opaque state takes precedence.
                Assert.Equal(0xE101E245u, native.Materials[bodyIndex].Passes[0].TextureChecksum);
            }
            else
            {
                Assert.InRange(native.Materials[bodyIndex].Passes[0].ColorW, .96f, .97f);
            }
            Assert.Equal(ModelAlphaMode.Opaque, source.Materials[bodyIndex].AlphaMode);
            Assert.Equal(1f, source.Materials[bodyIndex].BaseColor.W);
            Assert.False(Assert.Single(source.Materials[bodyIndex].NativeMetadata
                .OfType<NextGenSkinAlphaMetadata>()).AlphaTestEnabled);
            AssertNativeMaterial(source, still, bodyIndex);
            AssertNativeMaterial(posed, scene!, bodyIndex);
        }
    }

    private static void AssertOriginalMaterial(SourceDocument source, int index, uint blend, byte cutoff,
        bool hasTransparentTexels)
    {
        var material = source.Materials[index];
        Assert.Equal(blend == 3 ? ModelAlphaMode.Blend : ModelAlphaMode.Mask, material.AlphaMode);
        Assert.Equal(cutoff / 255f, material.AlphaCutoff);
        Assert.Equal(1f, material.BaseColor.W);
        var metadata = Assert.Single(material.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        Assert.True(metadata.AlphaTestEnabled);
        Assert.Equal(cutoff, metadata.CutoffByte);
        var texture = source.Textures[Assert.IsType<int>(material.TextureIndex)];
        using var image = Image.Load<Rgba32>(texture.PngBytes!);
        var pixels = new Rgba32[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(hasTransparentTexels, pixels.Any(pixel => pixel.A < 255));
        Assert.Contains(pixels, pixel => pixel.A > 0);
        var draws = source.Meshes.SelectMany(mesh => mesh.Primitives).Where(p => p.MaterialIndex == index).ToArray();
        Assert.NotEmpty(draws);
        Assert.All(draws, primitive => Assert.All(primitive.Vertices, vertex => Assert.Equal(1f, vertex.Color.W)));
    }

    private static void AssertNativeMaterial(SourceDocument source, SharedDocument scene, int index)
    {
        var expected = source.Materials[index];
        var actual = scene.Materials[index];
        Assert.Equal((SceneAlphaMode)expected.AlphaMode, actual.AlphaMode);
        var alpha = Assert.Single(expected.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        var strictTest = alpha is { Profile: XbxNativeSkinProfile.LaterXen, AlphaTestEnabled: true, CutoffByte: 20 };
        var exactTest = strictTest || alpha.Profile == XbxNativeSkinProfile.LaterPs3 && alpha.AlphaTestEnabled;
        var cutoff = strictTest ? BitConverter.Int32BitsToSingle(0x3DA0A0A2) : expected.AlphaCutoff;
        Assert.Equal(cutoff, actual.AlphaCutoff);
        Assert.Equal(exactTest && expected.AlphaMode == ModelAlphaMode.Blend ? cutoff : (float?)null,
            actual.BlendAlphaCutoff);
        Assert.Equal(exactTest && expected.AlphaMode == ModelAlphaMode.Mask ? SceneMaskEdge.Exact : SceneMaskEdge.Smoothed,
            actual.MaskEdge);
        Assert.Equal(1f, actual.BaseColor.W);
        Assert.Equal(source.Textures[expected.TextureIndex!.Value].PngBytes,
            scene.Images[actual.Texture!.Value.ImageIndex].CopyContent());
        AssertAlphaMetadata(expected, actual, Assert.IsType<XbxSceneNativeSource>(source.NativeSource).Scene.NativeSkinProfile);
    }

    private static void AssertAlphaMetadata(RenderMaterial source, SceneMaterial actual, XbxNativeSkinProfile profile)
    {
        var original = Assert.Single(source.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
        var exported = NativeRenderMetadataJson.ToDictionary(original);
        using var json = JsonDocument.Parse(actual.ExtrasJson!);
        var extras = json.RootElement;
        Assert.Equal(profile, original.Profile);
        var kind = profile == XbxNativeSkinProfile.LaterXen ? "p8_xen_skin_alpha" : "p8_ps3_skin_alpha";
        Assert.Equal(kind, extras.GetProperty("kind").GetString());
        Assert.Equal(kind, exported["kind"]);
        Assert.Equal(original.AlphaTestEnabled, extras.GetProperty("alphaTestEnabled").GetBoolean());
        Assert.Equal(original.Flags, extras.GetProperty("flags").GetUInt32());
        Assert.Equal(original.BlendMode, extras.GetProperty("blendMode").GetUInt32());
        Assert.Equal(original.CutoffByte, extras.GetProperty("cutoffByte").GetByte());
        Assert.Equal(original.OriginalDiffuseAlpha, extras.GetProperty("originalDiffuseAlpha").GetSingle());
        Assert.Equal(original.AlphaTestEnabled, Assert.IsType<bool>(exported["alphaTestEnabled"]));
        Assert.Equal(original.CutoffByte, Assert.IsType<byte>(exported["cutoffByte"]));
    }

    private P8SkaterCatalog.Entry Entry(string name, bool xbox360, CancellationToken token)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var build = xbox360 ? "Tony Hawk's Project 8 (2006-11-7, X360 - Final)" : "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir!, build);
        Assert.SkipWhen(P8SkaterCatalog.FindProfilePath(install, token) is null, $"Project 8 install unavailable: {build}");
        var catalog = P8SkaterCatalog.Find(install, token);
        Assert.NotNull(catalog);
        var actor = catalog.FindEntry(name);
        Assert.NotNull(actor);
        return actor;
    }

    private static SharedDocument Adapt(SourceDocument source)
    {
        Assert.True(P8SkinSceneAdapter.TryAdapt(source, source.Name, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.NotNull(scene);
        return scene;
    }

    private static SourceDocument Create(uint flags, uint blend, byte cutoff,
        XbxNativeSkinProfile profile = XbxNativeSkinProfile.LaterPs3, uint shader = 0x852105C8, uint technique = 1,
        bool includePixels = true)
    {
        const uint checksum = 0xABCDEF01;
        const uint texture = 0x12345678;
        var state = new uint[12];
        state[0] = technique;
        state[1] = flags;
        state[4] = blend;
        state[5] = (uint)cutoff << 24;
        var native = new ParsedScene
        {
            NativeSkinProfile = profile,
            Links = [],
            Materials =
            [
                new XbxMaterial
                {
                    Checksum = checksum,
                    NumPasses = 1,
                    Passes = [new XbxPass { TextureChecksum = texture, HasColor = true, Color = new(.75f, .5f, .25f), ColorW = .25f }],
                    NextGenPs3 = new(shader, [0x87654321, texture], [], [], state, 1)
                }
            ],
            Sectors =
            [
                new XbxSector
                {
                    Meshes =
                    [
                        new XbxMesh
                        {
                            MaterialChecksum = checksum,
                            IsPreTriangulated = true,
                            FaceIndices = [0, 1, 2],
                            Vertices = [Vertex(Vector3.Zero), Vertex(Vector3.UnitX), Vertex(Vector3.UnitY)]
                        }
                    ]
                }
            ]
        };
        using var image = new Image<Rgba32>(4, 1);
        image[0, 0] = new(150, 110, 70, 19);
        image[1, 0] = new(150, 110, 70, 20);
        image[2, 0] = new(150, 110, 70, 96);
        image[3, 0] = new(150, 110, 70, 255);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        var png = stream.ToArray();
        var document = SourceDocument.CreateNative("source alpha", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(native, _ => includePixels ? png : null));
        MeshModelParser.AppendXbxMaterials(document, native);
        XbxGeometryWriter.PopulateXbxScene(document, native, _ => includePixels ? png : null);
        return document;
    }

    private static XbxVertex Vertex(Vector3 position) => new()
    {
        Position = position,
        HasColor = true,
        Color = new(.2f, .4f, .6f, .375f),
        TexCoord = new(.125f, .25f)
    };
}
