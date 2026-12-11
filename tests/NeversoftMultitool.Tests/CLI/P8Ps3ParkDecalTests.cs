// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8Ps3ParkDecalTests(TestPaths paths)
{
    [CorpusFact]
    public async Task SkateParkDecalRetainsItsSourceColorsAndUsesTintedTextureAlpha()
    {
        var package = paths.FindSampleFile("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)", "z_cretepark.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Skate Park package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Skate Park", token);
        await using var owner = inputs;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_cretepark",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });

        const uint key = 0x6F4873C4;
        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        var draws = original.Sectors.SelectMany(sector => sector.Meshes).Select((draw, i) => (draw, i))
            .Where(item => item.draw.MaterialChecksum == key).ToArray();
        Assert.Equal([606, 607, 621, 835], draws.Select(item => item.i));
        // The four original VGEOM color streams start at 132840, 1328B0, 13EC20 and 214A60, stride 24.
        // Every stock alpha byte is FF. The other three lanes belong to the shader's RGB input.
        uint[] panel = [0x08B400FF];
        uint[] stripes = [0xFA915EFF, 0x0073BDFF, 0xFFC40AFF];
        CheckSource(0, 4, panel);
        CheckSource(1, 4, stripes);
        CheckSource(2, 6, panel);
        CheckSource(3, 4, stripes);

        var material = Assert.Single(document.Materials, candidate => candidate.Name == "mat_6F4873C4");
        var index = document.Materials.IndexOf(material);
        var metadata = Assert.IsType<P8Ps3ParkMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
        Assert.Equal(key, metadata.Checksum);
        Assert.NotNull(metadata.Shader);
        Assert.Equal(0x2BE4DCB2u, metadata.Shader.ShaderChecksum);
        Assert.Equal(0x4B15D406u, Assert.Single(metadata.Shader.TextureChecksums));
        Assert.Equal(0x03020300u, metadata.Shader.RenderState[5]);
        var extras = metadata.ToDictionary();
        Assert.Equal("source_alpha", Assert.IsType<string>(extras["inspectionBlend"]));
        Assert.Equal(3, Assert.IsType<int>(extras["alphaReference"]));
        Assert.Equal(0x40400000u, Assert.IsType<uint>(extras["rasterStateWord3"]));
        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
        Assert.Equal(3f / 255f, material.AlphaCutoff);
        Assert.Equal(0x3F2B47D4u, BitConverter.SingleToUInt32Bits(material.BaseColor.W));
        var imageIndex = Assert.IsType<int>(material.TextureIndex);
        var image = document.Textures[imageIndex];
        Assert.Equal(0x4B15D406u, image.NativeChecksum);
        Assert.NotEmpty(image.PngBytes!);
        var portable = document.Meshes.SelectMany(mesh => mesh.Primitives).Where(p => p.MaterialIndex == index).ToArray();
        Assert.Equal(4, portable.Length);
        var sourceColors = draws.SelectMany(item => item.draw.Vertices).Select(v => (v.Position, v.Color)).ToHashSet();
        Assert.All(portable.SelectMany(p => p.Vertices), vertex => Assert.Contains((vertex.Position, vertex.Color), sourceColors));

        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        var displayed = preview.Materials[index];
        Assert.Equal(SceneAlphaMode.Blend, displayed.AlphaMode);
        Assert.Equal(material.BaseColor, displayed.BaseColor);
        Assert.Equal(MathF.BitIncrement(3f / 255f), displayed.BlendAlphaCutoff);
        Assert.Equal(imageIndex, Assert.IsType<SceneTextureBinding>(displayed.Texture).ImageIndex);
        var projected = preview.Meshes.SelectMany(mesh => mesh.Primitives).Where(p => p.MaterialIndex == index).ToArray();
        Assert.Equal(4, projected.Length);
        Assert.Equal(portable.SelectMany(p => p.Vertices).Select(v => v.Color),
            projected.SelectMany(p => p.Vertices).Select(v => v.Color));

        CheckCoverage("mat_861D5712", ModelAlphaMode.Mask, SceneAlphaMode.Mask, 15, 2);
        CheckCoverage("mat_923A179D", ModelAlphaMode.Blend, SceneAlphaMode.Blend, 55, 1);

        // Exercise the shader rule with mixed alpha on a private copy of a triangle using the same retail material.
        var prim = portable[0];
        var corners = prim.Indices.Take(3).Select(i => prim.Vertices[i]).ToArray();
        var expected = corners.Select(v => v.Color).ToArray();
        corners[0] = corners[0] with { Color = corners[0].Color with { W = 0 } };
        corners[1] = corners[1] with { Color = corners[1].Color with { W = .5f } };
        var control = new ModelDocument { Name = "Decal coverage control" };
        control.Textures.Add(image);
        control.Materials.Add(new RenderMaterial { Name = material.Name, TextureIndex = 0, NativeMetadata = { metadata } });
        var mesh = new ModelMesh { Name = prim.Name };
        mesh.Primitives.Add(new ModelPrimitive { Name = prim.Name, MaterialIndex = 0, Vertices = corners, Indices = [0, 1, 2] });
        control.Meshes.Add(mesh);
        P8Ps3ParkCoverage.Apply(control, token);
        Assert.Equal(expected, corners.Select(v => v.Color));

        void CheckSource(int draw, int repetitions, uint[] colors)
        {
            var expectedColors = colors.SelectMany(color => Enumerable.Repeat(new Vector4(color >> 24,
                (color >> 16) & 255, (color >> 8) & 255, color & 255) / 255f, repetitions));
            Assert.Equal(expectedColors, draws[draw].draw.Vertices.Select(v => v.Color));
        }

        void CheckCoverage(string name, ModelAlphaMode modelMode, SceneAlphaMode sceneMode,
            byte reference, int drawCount)
        {
            var surface = Assert.Single(document.Materials, candidate => candidate.Name == name);
            var slot = document.Materials.IndexOf(surface);
            Assert.Equal(modelMode, surface.AlphaMode);
            var authored = reference / 255f;
            Assert.Equal(authored, surface.AlphaCutoff);
            var binding = Assert.IsType<int>(surface.TextureIndex);
            Assert.Equal(0xC32972BBu, document.Textures[binding].NativeChecksum);
            var view = preview.Materials[slot];
            Assert.Equal(sceneMode, view.AlphaMode);
            var cutoff = sceneMode == SceneAlphaMode.Mask ? view.AlphaCutoff : view.BlendAlphaCutoff;
            Assert.Equal(MathF.BitIncrement(authored), cutoff);
            Assert.Equal(drawCount, preview.Meshes.SelectMany(candidate => candidate.Primitives)
                .Count(primitive => primitive.MaterialIndex == slot));
        }
    }
}
