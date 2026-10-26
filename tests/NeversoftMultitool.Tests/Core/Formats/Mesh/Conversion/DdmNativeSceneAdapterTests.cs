// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Models;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Original source texture, stage, depth and composition contracts; these are not GPU parity claims.</summary>
public sealed class DdmNativeSceneAdapterTests
{
    /// <summary>Clockwise source front reverses only one-sided host filters; both-sided inspection is unchanged.</summary>
    /// <param name="hostFaces">The host-compensated stock-raster face request.</param>
    /// <param name="sourceFaces">The same request under the original opposite raster convention.</param>
    [Theory]
    [InlineData(InspectionTriangleFaces.Front, InspectionTriangleFaces.Back)]
    [InlineData(InspectionTriangleFaces.Back, InspectionTriangleFaces.Front)]
    [InlineData(InspectionTriangleFaces.Both, InspectionTriangleFaces.Both)]
    public void ClockwiseRasterPreservesInspectionFaceMeaning(InspectionTriangleFaces hostFaces,
        InspectionTriangleFaces sourceFaces)
    {
        Assert.Equal(sourceFaces, DdmNativeMaterial.SourceInspectionFaces(hostFaces));
    }

    /// <summary>Authored lower-level pixels remain independent of the base image.</summary>
    [Fact]
    public void OriginalMipPixelsRemainDistinctWithoutRegeneration()
    {
        var image = DdmNativeTexture.Decode("source", Dds(), TestContext.Current.CancellationToken);
        using var top = Image.Load<Rgba32>(image.CopyContent());
        var mip = Assert.Single(image.MipLevels);
        using var lower = Image.Load<Rgba32>(mip.CopyContent());
        Assert.Equal((4, 4), (top.Width, top.Height));
        Assert.Equal((2, 2), (lower.Width, lower.Height));
        Assert.Equal(new Rgba32(255, 0, 0, 255), top[0, 0]);
        Assert.Equal(new Rgba32(0, 255, 0, 255), lower[0, 0]);
    }

    /// <summary>The source detail stage saturates RGB while preserving the current alpha.</summary>
    [Fact]
    public void DetailModulatesColorTwiceWithoutChangingCurrentAlpha()
    {
        var result = DdmNativeMaterial.Evaluate(new Vector4(.5f, .25f, 1, .5f),
            new Vector4(.8f, .8f, .8f, .5f), new Vector4(.25f, .5f, 1, 0));
        Assert.Equal(new Vector4(.2f, .2f, 1, .25f), result);
    }

    /// <summary>Each original alpha state retains its exact test, blend and depth equations.</summary>
    /// <param name="alpha">Original source alpha state.</param>
    /// <param name="expected">Portable scheduling classification.</param>
    /// <param name="writes">Whether color drawing writes depth.</param>
    [Theory]
    [InlineData(1, SceneAlphaMode.Opaque, true)]
    [InlineData(2, SceneAlphaMode.Mask, true)]
    [InlineData(3, SceneAlphaMode.Blend, false)]
    [InlineData(4, SceneAlphaMode.Additive, false)]
    public void SourceAlphaStatesRetainEquationsAndDepth(int alpha, SceneAlphaMode expected, bool writes)
    {
        var mode = (DdmSourceAlphaMode)alpha;
        var document = Source(mode);
        Assert.True(DdmNativeSceneAdapter.TryAdapt(document, "original.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var material = Assert.Single(scene.Materials);
        var raster = DdmNativeMaterial.Read(scene, material).SourceRenderState();
        Assert.Equal(expected, material.AlphaMode);
        Assert.Equal(writes, raster.Depth!.Write);
        Assert.Equal(-6, raster.Depth.ConstantBias);
        Assert.Equal(-1.5, raster.Depth.SlopeBias);
        Assert.True(material.Unlit);
        Assert.Equal(Vector4.One, material.BaseColor);
        if (mode == DdmSourceAlphaMode.Cutout)
        {
            Assert.False(raster.AlphaTest!.Evaluate(149d / 255d));
            Assert.True(raster.AlphaTest.Evaluate(150d / 255d));
        }
        if (!writes)
        {
            var value = raster.Blend!.Evaluate(new Vector4(.8f, .4f, .2f, .5f), new Vector4(.2f));
            Assert.Equal(mode == DdmSourceAlphaMode.Additive ? .6f : .5f, value.X, 5);
        }
    }

    /// <summary>Composition-relative detail references survive rebasing and reject a substituted image.</summary>
    [Fact]
    public void DetailBindingSurvivesImageAndSamplerRebasingAndRejectsWrongContent()
    {
        Assert.True(DdmNativeSceneAdapter.TryAdapt(Source(DdmSourceAlphaMode.Opaque), "original.ddm", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var source = scene.Materials[0];
        var texture = source.Texture!.Value;
        var rebound = new SceneMaterial(source.Name, source.BaseColor,
            new SceneTextureBinding(texture.ImageIndex + 1, texture.SamplerIndex + 1), source.AlphaMode,
            source.AlphaCutoff, source.DoubleSided, source.Unlit, source.ExtrasJson) { RenderState = source.RenderState };
        var composed = new SharedDocument("DDM", "rebound", scene.Scenes, scene.Nodes, scene.Meshes,
            [rebound], new[] { scene.Images[0] }.Concat(scene.Images),
            new[] { new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat) }.Concat(scene.Samplers));
        var program = DdmNativeMaterial.Read(composed, rebound);
        Assert.Equal(2, program.Detail!.Value.ImageIndex);
        Assert.Equal(SceneTextureWrap.ClampToEdge, composed.Samplers[rebound.Texture!.Value.SamplerIndex].WrapU);
        var detailSampler = composed.Samplers[program.Detail.Value.SamplerIndex];
        Assert.Equal(SceneTextureWrap.Repeat, detailSampler.WrapU);
        Assert.Equal(SceneTextureFilter.LinearMipmapLinear, detailSampler.MinFilter);
        Assert.Equal(0, program.DetailScale); // Zero is a legal constant detail coordinate, not a disabled stage.
        var wrong = new SharedDocument("DDM", "wrong", composed.Scenes, composed.Nodes, composed.Meshes,
            composed.Materials, [composed.Images[0], composed.Images[1], composed.Images[1]], composed.Samplers);
        Assert.Throws<InvalidDataException>(() => DdmNativeMaterial.Read(wrong, rebound));
    }

    /// <summary>Normal-startup AA equality is explicit and cannot be reused as an alternate runtime profile.</summary>
    [Fact]
    public void AntialiasOverrideRequiresTheOriginalNormalStartupProfile()
    {
        var source = Source(DdmSourceAlphaMode.Opaque);
        var state = Assert.Single(source.Materials[0].NativeMetadata.OfType<DdmBlendRenderMetadata>());
        var textureState = state.TextureState!;
        source.Materials[0].NativeMetadata.Clear();
        source.Materials[0].NativeMetadata.Add(state with
        {
            TextureState = textureState with { Flags = textureState.Flags | 0x2000u }
        });
        Assert.True(DdmNativeSceneAdapter.TryAdapt(source, "original.ddm", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var material = scene.Materials[0];
        Assert.True(JsonNode.Parse(material.ExtrasJson!)!["ddmNative"]!["antialiasOverride"]!.GetValue<bool>());
        var changed = new SceneMaterial(material.Name, material.BaseColor, material.Texture, material.AlphaMode,
            material.AlphaCutoff, material.DoubleSided, material.Unlit,
            material.ExtrasJson!.Replace("thps2x-normal-startup", "alternate-runtime", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => DdmNativeMaterial.Read(scene, changed));
    }

    /// <summary>Unknown texture programs keep the complete map explicitly unadmitted.</summary>
    /// <param name="flag">Unsupported original companion flag.</param>
    [Theory]
    [InlineData(0x400u)]
    [InlineData(0x800u)]
    [InlineData(0x1000u)]
    [InlineData(0x4000u)]
    public void UnimplementedTextureProgramsAreNeverDiscarded(uint flag)
    {
        var state = new DdmBlendRenderMetadata(0, 0, "No_Texture_Map", 255, 255, 255, 255)
        {
            SourceAlphaMode = DdmSourceAlphaMode.Opaque, TextureState = new DdmTextureSourceState(flag, null, null, null)
        };
        Assert.NotNull(DdmNativeSceneAdapter.Unsupported(state));
    }

    private static SourceDocument Source(DdmSourceAlphaMode mode)
    {
        var source = DdmWorldTestFixture.Placed();
        var basis = Dds();
        var detail = Dds();
        BinaryPrimitives.WriteUInt16LittleEndian(detail.AsSpan(128), 0x001F);
        source.Materials[0].NativeMetadata.Clear();
        source.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(2, 7, "base", 1, 2, 3, 4)
        {
            SourceAlphaMode = mode, OriginalTextureDds = basis,
            TextureState = new DdmTextureSourceState(0x212, 0, 0, "detail") { DetailDds = detail },
            SourceSphereCenter = new Vector3(3, 4, 5), SourceSphereRadius = 20
        });
        return source;
    }

    private static byte[] Dds()
    {
        var bytes = new byte[144];
        "DDS "u8.CopyTo(bytes);
        Write(4, 124); Write(8, 0xA1007); Write(12, 4); Write(16, 4); Write(20, 8); Write(28, 2);
        Write(76, 32); Write(80, 4); Write(84, 0x31545844); Write(108, 0x401008);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(128), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(136), 0x07E0);
        return bytes;
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}
