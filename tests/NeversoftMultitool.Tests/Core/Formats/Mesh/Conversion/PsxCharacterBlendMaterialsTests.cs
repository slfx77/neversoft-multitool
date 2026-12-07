// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks how a PlayStation character's semi-transparent surfaces map onto stock scene materials.</summary>
public sealed class PsxCharacterBlendMaterialsTests
{
    private const float HalfBlendAlpha = 255f / 256f;

    /// <summary>A key, an STP texel and two ordinary texels as the portable rate-0 bake holds them.</summary>
    private static readonly byte[] BakedTexels = [9, 8, 7, 0, 60, 50, 40, 128, 90, 80, 70, 255, 30, 20, 10, 255];

    /// <summary>The same texels as the GPU reads them: key 0, STP 254, ordinary 253.</summary>
    private static readonly byte[] GpuTexels = [9, 8, 7, 0, 60, 50, 40, 254, 90, 80, 70, 253, 30, 20, 10, 253];

    /// <summary>
    ///     A rate-0 texture holding a key, an STP texel and ordinary texels draws twice from the same corners: a mask keeps
    ///     the ordinary texels and an appended blended copy, whose ordinary texels are cleared, averages the STP texel. An
    ///     untextured rate-0 face blends whole at its halved corner alpha.
    /// </summary>
    [Fact]
    public void SolidAndStpTexelsSplitAndAnUntexturedFaceBlendsWhole()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(2, 2, BakedTexels);
        var document = Document(png, new Surface(0, 1f, true), new Surface(0, .5f, false));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f, 1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        Assert.Equal(3, materials.Count);
        Assert.Equal(SceneAlphaMode.Mask, materials[0].AlphaMode);
        Assert.InRange(materials[0].AlphaCutoff, 128f / 255f + 1e-3f, 1f);
        Assert.Equal(SceneMaskEdge.Exact, materials[0].MaskEdge);
        Assert.Equal(0, materials[0].Texture!.Value.ImageIndex);
        Assert.Equal(SceneAlphaMode.Blend, materials[1].AlphaMode);
        Assert.Null(materials[1].Texture);
        Assert.Equal(1f, materials[1].BaseColor.W);
        Assert.True(copies.TryGetValue(0, out var appended));
        Assert.Equal(2, appended);
        Assert.Single(copies);
        var copy = materials[2];
        Assert.Equal(SceneAlphaMode.Blend, copy.AlphaMode);
        Assert.Equal(.5f, 128f / 255f * copy.BaseColor.W);
        Assert.Equal(1, copy.Texture!.Value.ImageIndex);
        Assert.Equal(2, images.Count);
        Assert.Equal(samplers[0], samplers[1]);

        var pixels = Decode(images[1], token);
        Assert.Equal(new byte[] { 0, 128, 0, 0 }, pixels.Where((_, i) => i % 4 == 3));
        Assert.Equal(new byte[] { 60, 50, 40 }, pixels.Skip(4).Take(3));
    }

    /// <summary>A rate-0 texture without STP texels blends nothing: its ordinary texels draw solid and its key clear.</summary>
    [Fact]
    public void ATextureWithoutStpTexelsDrawsAsAMask()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 90, 80, 70, 255]);
        var document = Document(png, new Surface(0, 1f, true));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        Assert.Equal(SceneAlphaMode.Mask, Assert.Single(materials).AlphaMode);
        Assert.Empty(copies);
        Assert.Single(images);
    }

    /// <summary>
    ///     Adding or taking away the face splits a texture like the half blend, but from the texture as the GPU reads it,
    ///     since the portable bake of these rates replaces the colour of STP texels: a mask draws the ordinary texels and
    ///     the blended copy adds the STP texels at weight 1 (rate 1) or 1/4 (rate 3), or takes them away (rate 2).
    /// </summary>
    [Theory]
    [InlineData(1, SceneAlphaMode.Additive, 1f)]
    [InlineData(2, SceneAlphaMode.Subtractive, 1f)]
    [InlineData(3, SceneAlphaMode.Additive, .25f)]
    public void AddingOrTakingAwayTheFaceSplitsTheTextureTheGpuReads(int rate, SceneAlphaMode mode, float weight)
    {
        var token = TestContext.Current.CancellationToken;
        // A luminance bake with white STP texels, which must not be drawn.
        var portable = PngExporter.WritePngToMemory(2, 2,
            [9, 8, 7, 0, 255, 255, 255, 51, 90, 80, 70, 255, 30, 20, 10, 255]);
        var gpu = PngExporter.WritePngToMemory(2, 2, GpuTexels);
        var document = Document(portable, new Surface(rate, 1f, true, gpu));
        var (images, samplers) = Bindings(portable);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        Assert.Equal(2, materials.Count);
        var solid = materials[0];
        Assert.Equal(SceneAlphaMode.Mask, solid.AlphaMode);
        Assert.Equal(SceneMaskEdge.Exact, solid.MaskEdge);
        Assert.Equal(1f, solid.BaseColor.W);
        Assert.Equal(1, Assert.Single(copies, pair => pair.Key == 0).Value);
        var blended = materials[1];
        Assert.Equal(mode, blended.AlphaMode);
        Assert.Equal(weight, blended.BaseColor.W);
        Assert.Equal(3, images.Count);
        Assert.Equal(3, samplers.Count);
        Assert.All(samplers, sampler => Assert.Equal(samplers[0], sampler));

        var solidPixels = Decode(images[solid.Texture!.Value.ImageIndex], token);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, solidPixels.Where((_, i) => i % 4 == 3));
        Assert.Equal(new byte[] { 90, 80, 70 }, solidPixels.Skip(8).Take(3));
        var blendedPixels = Decode(images[blended.Texture!.Value.ImageIndex], token);
        Assert.Equal(new byte[] { 0, 255, 0, 0 }, blendedPixels.Where((_, i) => i % 4 == 3));
        Assert.Equal(new byte[] { 60, 50, 40 }, blendedPixels.Skip(4).Take(3));
    }

    /// <summary>A GPU texture whose drawn texels all carry STP adds or takes away the whole texture in one draw.</summary>
    [Fact]
    public void AGpuTextureWithOnlyStpTexelsBlendsWhole()
    {
        var token = TestContext.Current.CancellationToken;
        var gpu = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 60, 50, 40, 254]);
        var portable = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 60, 50, 40, 255]);
        var document = Document(portable, new Surface(1, 1f, true, gpu));
        var (images, samplers) = Bindings(portable);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        var material = Assert.Single(materials);
        Assert.Equal(SceneAlphaMode.Additive, material.AlphaMode);
        Assert.Equal(1f, material.BaseColor.W);
        Assert.Empty(copies);
        Assert.Equal(1, material.Texture!.Value.ImageIndex);
        Assert.Equal(new byte[] { 0, 255 }, Decode(images[1], token).Where((_, i) => i % 4 == 3));
    }

    /// <summary>A GPU texture without STP texels blends nothing; only its ordinary texels draw, solid.</summary>
    [Fact]
    public void AGpuTextureWithoutStpTexelsDrawsItsOrdinaryTexelsAsAMask()
    {
        var token = TestContext.Current.CancellationToken;
        var gpu = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 90, 80, 70, 253]);
        var portable = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 90, 80, 70, 255]);
        var document = Document(portable, new Surface(2, 1f, true, gpu));
        var (images, samplers) = Bindings(portable);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        var material = Assert.Single(materials);
        Assert.Equal(SceneAlphaMode.Mask, material.AlphaMode);
        Assert.Empty(copies);
        Assert.Equal(new byte[] { 0, 255 }, Decode(images[material.Texture!.Value.ImageIndex], token)
            .Where((_, i) => i % 4 == 3));
    }

    /// <summary>
    ///     An untextured face that adds or takes away its colour draws the packet colour the writer kept, not the white or
    ///     black stand-in of its portable corners, at the rate's weight.
    /// </summary>
    [Theory]
    [InlineData(1, SceneAlphaMode.Additive, 1f)]
    [InlineData(2, SceneAlphaMode.Subtractive, 1f)]
    [InlineData(3, SceneAlphaMode.Additive, .25f)]
    public void AnUntexturedFaceAddsOrTakesAwayItsPacketColour(int rate, SceneAlphaMode mode, float weight)
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(1, 1, [9, 8, 7, 255]);
        var packet = new Vector4(.2f, .4f, .6f, 1f);
        var document = Document(png, new Surface(rate, .3f, false, Packet: packet));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        var material = Assert.Single(materials);
        Assert.Equal(mode, material.AlphaMode);
        Assert.Equal(weight, material.BaseColor.W);
        Assert.Null(material.Texture);
        Assert.Empty(copies);
        Assert.True(PsxCharacterBlendMaterials.TakesPacketColour(document.Materials[0]));
        var corner = document.Meshes[0].Primitives[0].Vertices[0];
        Assert.Equal(PsxGeometryHelpers.DisplayRgbToLinear(packet), PsxCharacterBlendMaterials.PacketColour(corner));
    }

    /// <summary>An untextured face that adds its colour but kept no packet colour is refused rather than drawn white.</summary>
    [Fact]
    public void AnUntexturedFaceWithoutItsPacketColourIsRefused()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(1, 1, [9, 8, 7, 255]);
        var document = Document(png, new Surface(1, .3f, false));
        var (images, samplers) = Bindings(png);

        Assert.False(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out _, out _,
            out var reason, token));
        Assert.Contains("packet colour", reason, StringComparison.Ordinal);
    }

    /// <summary>An untextured semi-transparent face without the halved corner alpha is refused.</summary>
    [Fact]
    public void AnUntexturedFaceWithoutTheHalvedAlphaIsRefused()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(1, 1, [9, 8, 7, 128]);
        var document = Document(png, new Surface(0, 1f, false));
        var (images, samplers) = Bindings(png);

        Assert.False(PsxCharacterBlendMaterials.TryCreate(document, [1f], false, images, samplers, out _, out _,
            out var reason, token));
        Assert.Contains("half-blend corner alpha", reason, StringComparison.Ordinal);
    }

    /// <summary>The figure's light reaches every material: solid, masked, blended, split masks and blended copies.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialsTakeTheFigureLight(bool unlit)
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(2, 2, BakedTexels);
        var gpu = PngExporter.WritePngToMemory(2, 2, GpuTexels);
        var document = Document(png,
            new Surface(0, 1f, true, Alpha: ModelAlphaMode.Opaque),
            new Surface(0, 1f, true, Alpha: ModelAlphaMode.Mask),
            new Surface(0, 1f, true),
            new Surface(0, .5f, false),
            new Surface(1, 1f, true, gpu),
            new Surface(2, .3f, false, Packet: new Vector4(.5f, .5f, .5f, 1f)));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f, 1f, 1f, 1f, 1f, 1f], unlit, images, samplers,
            out var materials, out var copies, out var reason, token), reason);

        Assert.Equal(2, copies.Count);
        Assert.Equal(8, materials.Count);
        Assert.All(materials, material => Assert.Equal(unlit, material.Unlit));
    }

    /// <summary>One texture and, per surface, a material and a triangle that uses it.</summary>
    private static NmtModelDocument Document(byte[] png, params Surface[] surfaces)
    {
        var document = new NmtModelDocument { Name = "synthetic" };
        document.Textures.Add(new ModelTexture { Name = "tex__st0", PngBytes = png, NativeChecksum = 0x1234u });
        var mesh = new ModelMesh { Name = "mesh" };
        for (var index = 0; index < surfaces.Length; index++)
        {
            var surface = surfaces[index];
            var blended = surface.Alpha == ModelAlphaMode.Blend;
            document.Materials.Add(new RenderMaterial
            {
                Name = $"surface{index}__st{surface.Rate}", TextureIndex = surface.Textured ? 0 : null,
                AlphaMode = surface.Alpha, DoubleSided = false, Unlit = false,
                PsxBlend = blended ? new PsxMaterialBlend(surface.Rate, surface.Textured ? surface.Gpu ?? png : null) : null
            });
            var color = new Vector4(1, 1, 1, surface.CornerAlpha);
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = $"mat_{index:D3}", MaterialIndex = index, Indices = [0, 1, 2],
                Vertices =
                [
                    Corner(Vector3.Zero, color, new Vector2(.25f, .25f), surface),
                    Corner(Vector3.UnitX, color, new Vector2(.75f, .25f), surface),
                    Corner(Vector3.UnitY, color, new Vector2(.25f, .75f), surface)
                ]
            });
        }
        document.Meshes.Add(mesh);
        return document;
    }

    private static ModelVertex Corner(Vector3 position, Vector4 color, Vector2 uv, Surface surface) =>
        new(position, Vector3.UnitZ, color, uv)
        {
            PsxPacketColor = surface.Packet,
            PsxUntexturedBlendRate = surface.Packet is null ? null : (byte)surface.Rate
        };

    private static (List<SceneImage> Images, List<SceneSampler> Samplers) Bindings(byte[] png)
    {
        var images = new List<SceneImage> { new("tex__st0", png) };
        var samplers = new List<SceneSampler>
        {
            new(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest)
        };
        return (images, samplers);
    }

    private static byte[] Decode(SceneImage image, CancellationToken token)
    {
        using var stream = new MemoryStream(image.CopyContent(), false);
        return ImageFrameDecoder.Decode(stream, 64, 64, token).Pixels.ToArray();
    }

    /// <summary>One synthetic surface.</summary>
    /// <param name="Rate">The ABR rate of a semi-transparent surface.</param>
    /// <param name="CornerAlpha">The portable corner alpha the writer emitted.</param>
    /// <param name="Textured">Whether the surface binds the document's texture.</param>
    /// <param name="Gpu">The texture as the GPU reads it; the portable image when null.</param>
    /// <param name="Packet">The untextured packet colour the writer kept, if any.</param>
    /// <param name="Alpha">The document alpha mode; semi-transparent surfaces blend.</param>
    private sealed record Surface(int Rate, float CornerAlpha, bool Textured, byte[]? Gpu = null, Vector4? Packet = null,
        ModelAlphaMode Alpha = ModelAlphaMode.Blend);
}
