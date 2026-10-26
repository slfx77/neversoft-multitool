using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks byte-derived material state against the original loader's precedence and strict alpha comparison.</summary>
public sealed class DdmSourceMaterialStateTests
{
    /// <summary>Bit 1 is culling only; the logical companion override precedes bit 0's additive override.</summary>
    /// <param name="flags">Original DDM flags.</param>
    /// <param name="alphaBits">Original texture alpha class.</param>
    /// <param name="companionFlags">Logical companion header flags.</param>
    /// <param name="expected">Expected source state value.</param>
    [Theory]
    [InlineData(0u, 0, 0u, 1)]
    [InlineData(2u, 0, 0u, 1)]
    [InlineData(0u, 1, 0u, 2)]
    [InlineData(2u, 1, 0u, 2)]
    [InlineData(0u, 4, 0u, 3)]
    [InlineData(2u, 4, 0u, 3)]
    [InlineData(0u, 4, 0x100u, 2)]
    [InlineData(0u, 0, 0x100u, 2)]
    [InlineData(1u, 4, 0x100u, 4)]
    [InlineData(3u, 1, 0x100u, 4)]
    [InlineData(0x80000001u, 4, 0x100u, 0)]
    public void SourceDeclarationsResolveInOriginalPrecedence(uint flags, int alphaBits, uint companionFlags, int expected)
    {
        Assert.Equal((DdmSourceAlphaMode)expected,
            DdmSourceMaterialState.Resolve(flags, checked((byte)alphaBits), companionFlags));
    }

    /// <summary>Missing declarations stay unknown unless every possible companion override chooses the same state.</summary>
    [Fact]
    public void MissingDeclarationsAreNotInferredFromOpaquePixels()
    {
        Assert.Equal(DdmSourceAlphaMode.Unknown, DdmSourceMaterialState.Resolve(0, null, 0));
        Assert.Equal(DdmSourceAlphaMode.Unknown, DdmSourceMaterialState.Resolve(0, 4, null));
        Assert.Equal(DdmSourceAlphaMode.Unknown, DdmSourceMaterialState.Resolve(0, 0, null));
        Assert.Equal(DdmSourceAlphaMode.Cutout, DdmSourceMaterialState.Resolve(0, 1, null));
        Assert.Equal(DdmSourceAlphaMode.Cutout, DdmSourceMaterialState.Resolve(0, null, 0x100));
        Assert.Equal(DdmSourceAlphaMode.Additive, DdmSourceMaterialState.Resolve(1, null, null));
        Assert.Null(DdmSourceMaterialState.ReadAlphaBits([]));
    }

    /// <summary>Physical archive order never replaces header.Index; conflicting duplicate indices remain poisoned.</summary>
    [Fact]
    public void LogicalIndexRetainsHeaderFlagsAndConflictingDuplicatesStayUnknown()
    {
        var flags = DdmSourceMaterialState.IndexTextureFlags(
        [
            new PsxTextureHeader { Index = 11, Unk = 0x101 },
            new PsxTextureHeader { Index = 3, Unk = 0x2081 },
            new PsxTextureHeader { Index = 12, Unk = 0x100 },
            new PsxTextureHeader { Index = 7, Unk = 1 },
            new PsxTextureHeader { Index = 7, Unk = 0x101 },
            new PsxTextureHeader { Index = 7, Unk = 1 }
        ]);
        Assert.Equal(0x101u, flags[11]);
        Assert.Equal(0x2081u, flags[3]);
        Assert.Equal(0x100u, flags[12]);
        Assert.Null(flags[7]);
        Assert.False(flags.ContainsKey(0));
    }

    /// <summary>The original DDS encoding defines alpha class even when every decoded pixel happens to be opaque.</summary>
    /// <param name="fourCc">Original DDS format code.</param>
    /// <param name="expected">Alpha class or minus one for unknown.</param>
    [Theory]
    [InlineData(0x31545844u, 1)]
    [InlineData(0x33545844u, 4)]
    [InlineData(0x35545844u, 4)]
    [InlineData(0x30315844u, -1)]
    public void DdsHeaderSuppliesOnlyProvenAlphaClasses(uint fourCc, int expected)
    {
        var bytes = new byte[128];
        "DDS "u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 124);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(84), fourCc);
        Assert.Equal(expected < 0 ? null : (byte?)expected, DdmSourceMaterialState.ReadAlphaBits(bytes));
        bytes[0] = 0;
        Assert.Null(DdmSourceMaterialState.ReadAlphaBits(bytes));
    }

    /// <summary>Native cutout retains strict GREATER149, with matching typed coverage state and no invented ordering.</summary>
    [Fact]
    public void CutoutAndCullDisableRetainSourceStateWithoutDrawOffsets()
    {
        var document = DdmWorldTestFixture.Placed();
        var material = document.Materials[0];
        material.AlphaMode = ModelAlphaMode.Mask;
        material.AlphaCutoff = 149f / 255f;
        material.NativeMetadata.Clear();
        material.NativeMetadata.Add(new DdmBlendRenderMetadata(2, 11, "No_Texture_Map", 255, 255, 255, 255)
        {
            SourceAlphaMode = DdmSourceAlphaMode.Cutout, SourceAlphaBits = 4, PsxTextureFlags = 0x101
        });
        Assert.True(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, "source.ddm", out var scene,
            out var reason, TestContext.Current.CancellationToken), reason);
        var state = Assert.IsType<SceneRenderState>(Assert.Single(scene.Materials).RenderState);
        var test = Assert.IsType<SceneAlphaTest>(state.AlphaTest);
        Assert.Equal(SceneCompareFunction.Greater, test.Compare);
        Assert.Equal(149ul, test.RawReference);
        Assert.False(test.Evaluate(149d / 255d));
        Assert.True(test.Evaluate(150d / 255d));
        Assert.Equal(SceneCullMode.None, state.Cull);
        Assert.Null(state.DrawOrder);
        Assert.Null(state.ViewDepthOffset);
    }

    /// <summary>Known source blending remains refused even when a portable summary misleadingly says opaque.</summary>
    /// <param name="mode">Original alpha-blend or additive state.</param>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void SourceBlendingRemainsClosedUntilOutputDomainIsImplemented(int mode)
    {
        var document = DdmWorldTestFixture.Placed();
        document.Materials[0].NativeMetadata.Clear();
        document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(0, 0, "No_Texture_Map", 255, 255, 255, 255)
        {
            SourceAlphaMode = (DdmSourceAlphaMode)mode
        });
        Assert.False(DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, "source.ddm", out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("output-domain", reason, StringComparison.Ordinal);
    }
}
