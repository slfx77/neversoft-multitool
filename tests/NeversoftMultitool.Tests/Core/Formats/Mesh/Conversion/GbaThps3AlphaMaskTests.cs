using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks binary THPS3 page transparency through the actual rest and morph adapters without a ROM or GPU.</summary>
public sealed class GbaThps3AlphaMaskTests
{
    /// <summary>Palette index zero is transparent while a nonzero black palette entry remains visible.</summary>
    [Fact]
    public void PaletteZeroTransparencyDoesNotColorKeyOpaqueBlack()
    {
        var rgba = CreatePage().ToRgba();

        Assert.Equal(0, rgba[0]);
        Assert.Equal(0, rgba[1]);
        Assert.Equal(0, rgba[2]);
        Assert.Equal(0, rgba[3]);
        Assert.Equal(0, rgba[4]);
        Assert.Equal(0, rgba[5]);
        Assert.Equal(0, rgba[6]);
        Assert.Equal(255, rgba[7]);
    }

    /// <summary>Retains the masked material, encoded transparent pixels and every original geometry declaration.</summary>
    /// <param name="animated">Selects the existing rest or complete morph projection.</param>
    /// <param name="cutoff">An explicit admitted cutoff, including the production writer's binary midpoint.</param>
    [Theory]
    [InlineData(false, 0.5f)]
    [InlineData(true, 0.5f)]
    [InlineData(false, 0.375f)]
    [InlineData(true, 0.375f)]
    public void MaskedPageRetainsCutoffPixelsAndGeometry(bool animated, float cutoff)
    {
        var document = CreateDocument(animated, ModelAlphaMode.Mask, cutoff);
        var original = Assert.Single(document.Meshes[0].Primitives);
        SharedModelDocument? scene;
        string? reason;
        var token = TestContext.Current.CancellationToken;
        var admitted = animated
            ? GbaMorphSceneAdapter.TryAdaptForNativePreview(document, "fixture::rider#mask", 0,
                out scene, out reason, token)
            : GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "fixture::rider#mask",
                out scene, out reason, token);

        Assert.True(admitted, reason);
        Assert.NotNull(scene);
        Assert.Null(reason);
        var material = Assert.Single(scene.Materials);
        Assert.Equal(SceneAlphaMode.Mask, material.AlphaMode);
        Assert.Equal(cutoff, material.AlphaCutoff);
        Assert.True(material.Unlit);
        Assert.False(material.DoubleSided);
        Assert.Equal(new SceneTextureBinding(0, 0), material.Texture);
        var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(original.Indices, primitive.Indices);
        Assert.Equal(original.Vertices.Length, primitive.Vertices.Count);
        for (var corner = 0; corner < original.Vertices.Length; corner++)
        {
            var expected = original.Vertices[corner];
            var actual = primitive.Vertices[corner];
            Assert.Equal(expected.Position, actual.Position);
            Assert.Equal(expected.Normal, actual.Normal);
            Assert.Equal(expected.Color, actual.Color);
            Assert.Equal(expected.TexCoord, actual.TexCoord);
        }
        Assert.Equal(animated ? 1 : 0, primitive.MorphTargets.Count);
        Assert.Equal(animated ? 1 : 0, scene.Animations.Count);
        var image = Assert.Single(scene.Images);
        var encoded = image.LegacyContent.ToArray();
        Assert.Equal(document.Textures[0].PngBytes, encoded);
        using var decoded = Image.Load<Rgba32>(encoded);
        Assert.Equal(0, decoded[0, 0].A);
        Assert.Equal(255, decoded[1, 0].A);
        Assert.Equal(0, decoded[1, 0].R);
        Assert.Equal(0, decoded[1, 0].G);
        Assert.Equal(0, decoded[1, 0].B);
    }

    /// <summary>Unsupported blend or unknown alpha semantics cannot publish a simplified rest or morph scene.</summary>
    /// <param name="animated">Selects the affected production adapter.</param>
    /// <param name="alphaMode">The unsupported declared behavior that must retain compatibility.</param>
    [Theory]
    [InlineData(false, ModelAlphaMode.Blend)]
    [InlineData(true, ModelAlphaMode.Blend)]
    [InlineData(false, (ModelAlphaMode)99)]
    [InlineData(true, (ModelAlphaMode)99)]
    public void UnsupportedAlphaPolicyRetainsCompatibility(bool animated, ModelAlphaMode alphaMode)
    {
        var document = CreateDocument(animated, alphaMode, 0.5f);
        SharedModelDocument? scene;
        string? reason;
        var token = TestContext.Current.CancellationToken;
        var admitted = animated
            ? GbaMorphSceneAdapter.TryAdaptForNativePreview(document, "fixture::rider#unsupported", 0,
                out scene, out reason, token)
            : GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, "fixture::rider#unsupported",
                out scene, out reason, token);

        Assert.False(admitted);
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(alphaMode, document.Materials[0].AlphaMode);
        Assert.Equal(3, Assert.Single(document.Meshes[0].Primitives).Vertices.Length);
    }

    /// <summary>THPS3's page mask admission does not expand the existing opaque-only THPS2 projection.</summary>
    [Fact]
    public void SkaterMaskRetainsCompatibility()
    {
        var document = CreateDocument(true, ModelAlphaMode.Mask, 0.5f, skater: true);

        Assert.False(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, "fixture::skater#mask", 0,
            out var scene, out var reason, TestContext.Current.CancellationToken));

        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(ModelAlphaMode.Mask, document.Materials[0].AlphaMode);
        Assert.Empty(document.Textures);
    }

    /// <summary>Creates the prepared page's two distinct alpha cases with identical black RGB values.</summary>
    /// <returns>An owned indexed page whose first two texels are transparent zero and opaque black.</returns>
    private static GbaRiderPage CreatePage()
    {
        var indices = new byte[GbaRiderPage.Size * GbaRiderPage.Size];
        indices[1] = 1;
        return new GbaRiderPage(indices, new ushort[256], []);
    }

    /// <summary>Builds only existing parser-document declarations with independent literal geometry and optional complete morph data.</summary>
    /// <param name="animated">Includes one complete two-key morph clip when true.</param>
    /// <param name="alphaMode">The exact declared material policy supplied to the production adapter.</param>
    /// <param name="cutoff">The original cutoff to retain without normalization or replacement.</param>
    /// <param name="skater">Uses the existing texture-free THPS2 family for its opaque-only admission check.</param>
    /// <returns>A complete one-triangle application document with no external source or renderer ownership.</returns>
    private static ModelDocument CreateDocument(bool animated, ModelAlphaMode alphaMode, float cutoff, bool skater = false)
    {
        ModelNativeSource native = skater
            ? new GbaModelNativeSource([], [], 0, "fixture", 0)
            : new GbaThps3RiderNativeSource([], []);
        var document = ModelDocument.CreateNative("rider", ModelSourceKind.GbaModel, native, triangleCount: 1);
        document.Scenes.Add(new ModelScene { Name = "scene", RootNodeIndices = { 0 } });
        document.Nodes.Add(new ModelNode { Name = "rider", MeshIndex = 0 });
        if (!skater)
        {
            document.Textures.Add(new ModelTexture
            {
                Name = "rider_page",
                PngBytes = ImageWriter.WritePngToMemory(GbaRiderPage.Size, GbaRiderPage.Size, CreatePage().ToRgba()),
                WrapU = ModelTextureWrap.ClampToEdge,
                WrapV = ModelTextureWrap.ClampToEdge
            });
        }
        document.Materials.Add(new RenderMaterial
        {
            Name = "rider_mask",
            TextureIndex = skater ? null : 0,
            AlphaMode = alphaMode,
            AlphaCutoff = cutoff,
            DoubleSided = false
        });
        var primitive = new ModelPrimitive
        {
            Name = "corners",
            MaterialIndex = 0,
            Vertices =
            [
                new(Vector3.Zero, Vector3.UnitX, new Vector4(.25f, .5f, .75f, 1), Vector2.Zero),
                new(Vector3.UnitX, Vector3.UnitY, Vector4.One, Vector2.UnitX),
                new(Vector3.UnitY, Vector3.UnitZ, new Vector4(.75f, .5f, .25f, 1), Vector2.UnitY)
            ],
            Indices = [2, 0, 1],
            MorphTargets = animated
                ? [new ModelMorphTarget { Name = "pose", PositionDeltas = [Vector3.UnitZ, Vector3.Zero, Vector3.UnitX] }]
                : null
        };
        var mesh = new ModelMesh { Name = "rider" };
        mesh.Primitives.Add(primitive);
        document.Meshes.Add(mesh);
        if (animated)
        {
            document.Animations.Add(new ModelAnimation
            {
                Name = "clip",
                MorphChannel = new ModelMorphChannel
                {
                    MeshIndex = 0,
                    TargetCount = 1,
                    Times = [0, 1 / 60f],
                    Weights = [0, 1]
                }
            });
        }
        return document;
    }
}
