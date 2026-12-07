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

    /// <summary>
    ///     A rate-0 texture holding a key, an STP texel and ordinary texels draws twice from the same corners: a mask keeps
    ///     the ordinary texels and an appended blended copy, whose ordinary texels are cleared, averages the STP texel. An
    ///     untextured rate-0 face blends whole at its halved corner alpha.
    /// </summary>
    [Fact]
    public void SolidAndStpTexelsSplitAndAnUntexturedFaceBlendsWhole()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(2, 2, [9, 8, 7, 0, 60, 50, 40, 128, 90, 80, 70, 255, 30, 20, 10, 255]);
        var document = Document(png, (0, 1f, true), (0, .5f, false));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f, 1f], images, samplers, out var materials,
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

        using var stream = new MemoryStream(images[1].CopyContent(), false);
        var pixels = ImageFrameDecoder.Decode(stream, 64, 64, token).Pixels.ToArray();
        Assert.Equal(new byte[] { 0, 128, 0, 0 }, pixels.Where((_, i) => i % 4 == 3));
        Assert.Equal(new byte[] { 60, 50, 40 }, pixels.Skip(4).Take(3));
    }

    /// <summary>A rate-0 texture without STP texels blends nothing: its ordinary texels draw solid and its key clear.</summary>
    [Fact]
    public void ATextureWithoutStpTexelsDrawsAsAMask()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(2, 1, [9, 8, 7, 0, 90, 80, 70, 255]);
        var document = Document(png, (0, 1f, true));
        var (images, samplers) = Bindings(png);

        Assert.True(PsxCharacterBlendMaterials.TryCreate(document, [1f], images, samplers, out var materials,
            out var copies, out var reason, token), reason);

        Assert.Equal(SceneAlphaMode.Mask, Assert.Single(materials).AlphaMode);
        Assert.Empty(copies);
        Assert.Single(images);
    }

    /// <summary>Adding or subtracting the face is refused by name rather than approximated.</summary>
    [Theory]
    [InlineData(1, "background plus face")]
    [InlineData(2, "background minus face")]
    [InlineData(3, "background plus a quarter of the face")]
    public void AnotherRateIsRefusedByName(int rate, string equation)
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(1, 1, [9, 8, 7, 128]);
        var document = Document(png, (0, 1f, true), (rate, 1f, false));
        var (images, samplers) = Bindings(png);

        Assert.False(PsxCharacterBlendMaterials.TryCreate(document, [1f, 1f], images, samplers, out _, out _,
            out var reason, token));
        Assert.Contains($"ABR {rate} ({equation})", reason, StringComparison.Ordinal);
        Assert.Single(images);
    }

    /// <summary>An untextured semi-transparent face without the halved corner alpha is refused.</summary>
    [Fact]
    public void AnUntexturedFaceWithoutTheHalvedAlphaIsRefused()
    {
        var token = TestContext.Current.CancellationToken;
        var png = PngExporter.WritePngToMemory(1, 1, [9, 8, 7, 128]);
        var document = Document(png, (0, 1f, false));
        var (images, samplers) = Bindings(png);

        Assert.False(PsxCharacterBlendMaterials.TryCreate(document, [1f], images, samplers, out _, out _,
            out var reason, token));
        Assert.Contains("half-blend corner alpha", reason, StringComparison.Ordinal);
    }

    /// <summary>One texture and, per surface, a semi-transparent material and a triangle that uses it.</summary>
    private static NmtModelDocument Document(byte[] png, params (int Rate, float CornerAlpha, bool Textured)[] surfaces)
    {
        var document = new NmtModelDocument { Name = "synthetic" };
        document.Textures.Add(new ModelTexture { Name = "tex__st0", PngBytes = png, NativeChecksum = 0x1234u });
        var mesh = new ModelMesh { Name = "mesh" };
        for (var index = 0; index < surfaces.Length; index++)
        {
            var (rate, alpha, textured) = surfaces[index];
            document.Materials.Add(new RenderMaterial
            {
                Name = $"surface{index}__st{rate}", TextureIndex = textured ? 0 : null, AlphaMode = ModelAlphaMode.Blend,
                DoubleSided = false, Unlit = false, PsxBlend = new PsxMaterialBlend(rate, textured ? png : null)
            });
            var color = new Vector4(1, 1, 1, alpha);
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = $"mat_{index:D3}", MaterialIndex = index, Indices = [0, 1, 2],
                Vertices =
                [
                    new ModelVertex(Vector3.Zero, Vector3.UnitZ, color, new Vector2(.25f, .25f)),
                    new ModelVertex(Vector3.UnitX, Vector3.UnitZ, color, new Vector2(.75f, .25f)),
                    new ModelVertex(Vector3.UnitY, Vector3.UnitZ, color, new Vector2(.25f, .75f))
                ]
            });
        }
        document.Meshes.Add(mesh);
        return document;
    }

    private static (List<SceneImage> Images, List<SceneSampler> Samplers) Bindings(byte[] png)
    {
        var images = new List<SceneImage> { new("tex__st0", png) };
        var samplers = new List<SceneSampler>
        {
            new(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest)
        };
        return (images, samplers);
    }
}
