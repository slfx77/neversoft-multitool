// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspProject8PortraitRasterStateTests
{
    [Theory]
    [InlineData(null, null, null)]
    [InlineData(1u, 7u, 0u)]
    [InlineData(null, 7u, 0u)]
    public void SkinnerDefaultsAndMatchingWritesPreserveSourceAlphaAndInclusiveDepth(
        uint? test, uint? compare, uint? disableWrites)
    {
        var raw = SourceState() with
        {
            DepthTestEnable = test, DepthFunction = compare, DepthWriteDisable = disableWrites
        };
        var material = Material(raw);
        var originalColor = material.BaseColor;
        Assert.True(PspProject8PortraitRasterState.TryCreate(material, SceneBackFaceLighting.AuthoredNormal,
            out var state, out var cutoff, out var reason), reason);
        Assert.NotNull(state);
        Assert.Equal(2f / 255f, cutoff);
        Assert.Equal(originalColor, material.BaseColor);
        Assert.Same(raw, Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata)).State);
        Assert.Equal(SceneBackFaceLighting.AuthoredNormal, state.BackFaceLighting);
        var depth = Assert.IsType<SceneDepthState>(state.Depth);
        Assert.True(depth.Test && depth.Write);
        Assert.Equal(SceneCompareFunction.LessEqual, depth.Compare);
        Assert.Equal(0d, depth.ConstantBias);
        Assert.Equal(0d, depth.SlopeBias);
        var order = Assert.IsType<SceneDrawOrder>(state.DrawOrder);
        Assert.Equal(0, order.Priority);
        Assert.Equal(SceneDrawSort.Authored, order.Sort);
        var alpha = Assert.IsType<SceneAlphaTest>(state.AlphaTest);
        Assert.True(alpha.Evaluate(2f / 255f));
        Assert.False(alpha.Evaluate(float.BitDecrement(2f / 255f)));
        var blend = Assert.IsType<SceneBlendState>(state.Blend);
        // Independent fractional-source/destination oracle: source-over RGB, unchanged destination alpha.
        var result = blend.Evaluate(new Vector4(.8f, .2f, .6f, .5f), new Vector4(.1f, .4f, .9f, .8f));
        Assert.Equal(.45f, result.X, 6);
        Assert.Equal(.30f, result.Y, 6);
        Assert.Equal(.75f, result.Z, 6);
        Assert.Equal(.8f, result.W);
    }

    [Theory]
    [InlineData(0u, 7u, 0u)]
    [InlineData(1u, 6u, 0u)]
    [InlineData(1u, 7u, 1u)]
    [InlineData(2u, 7u, 0u)]
    [InlineData(1u, 8u, 0u)]
    [InlineData(1u, 7u, 2u)]
    public void ExplicitUnsupportedDepthIsRefusedWithoutOverwritingRawState(uint test, uint compare, uint disableWrites)
    {
        var raw = SourceState() with
        {
            DepthTestEnable = test, DepthFunction = compare, DepthWriteDisable = disableWrites
        };
        var material = Material(raw);
        Assert.False(PspProject8PortraitRasterState.TryCreate(material, null, out _, out _, out var reason));
        Assert.Contains("depth", reason, StringComparison.Ordinal);
        Assert.Same(raw, Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata)).State);
    }

    [Theory]
    [InlineData(0x12u, 0xFF0207u, true)]
    [InlineData(0x32u, 0x7F0207u, true)]
    [InlineData(0x32u, 0xFF0206u, true)]
    [InlineData(0x32u, 0xFF0007u, true)]
    [InlineData(0x32u, 0xFF0207u, false)]
    public void UnsupportedBlendTestOrUnboundTextureCannotEnterTheDepthWritingProfile(
        uint blend, uint alphaTest, bool bound)
    {
        var material = Material(SourceState() with { Blend = blend, AlphaTest = alphaTest }, bound);
        Assert.False(PspProject8PortraitRasterState.TryCreate(material, null, out _, out _, out var reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void OpaqueDrawRetainsExistingNormalRuleWithoutInventingBlending()
    {
        var material = Material(SourceState() with { AlphaBlendEnable = 0, AlphaTestEnable = 0 });
        material.AlphaMode = ModelAlphaMode.Opaque;
        Assert.True(PspProject8PortraitRasterState.TryCreate(material, SceneBackFaceLighting.AuthoredNormal,
            out var state, out var cutoff, out var reason), reason);
        Assert.Null(cutoff);
        Assert.NotNull(state);
        Assert.Null(state.Blend);
        Assert.Null(state.DrawOrder);
        Assert.Equal(SceneBackFaceLighting.AuthoredNormal, state.BackFaceLighting);
    }

    private static PspGeMaterialInfo SourceState() =>
        new(0, 1, 1, 1, 0x10100, 0x107, 0, 0xFF0207, 0x32, 0, 0, MapMode: 0);

    private static RenderMaterial Material(PspGeMaterialInfo raw, bool bound = true)
    {
        var material = new RenderMaterial
        {
            Name = "source draw", TextureIndex = bound ? 0 : null,
            AlphaMode = ModelAlphaMode.Blend, BaseColor = new Vector4(.8f, .6f, .4f, .25f)
        };
        material.NativeMetadata.Add(new PspGeMaterialRenderMetadata(1, 2, raw)
        {
            BaseTextureDecoded = true, BaseTextureBound = bound, HasAuthoredNormals = true
        });
        return material;
    }
}
