// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using Xunit;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Which surfaces that the game draws with its ordinary blend let something through.</summary>
public sealed class Ps2MaterialWriterBlendTests
{
    private const ulong OrdinaryBlend = 0x44;

    [Theory]
    [InlineData(255, false, false, ModelAlphaMode.Opaque)] // A shirt with a solid picture.
    [InlineData(255, false, true, ModelAlphaMode.Blend)] // Its corners fade.
    [InlineData(255, true, false, ModelAlphaMode.Blend)] // It lies on another surface.
    [InlineData(100, false, false, ModelAlphaMode.Blend)] // Its picture is thin everywhere.
    public void ASolidPictureWithSolidCornersIsSolid(byte alpha, bool isLayer, bool isFaded, ModelAlphaMode expected)
    {
        var document = new ModelDocument { Name = "test" };
        var material = new RenderMaterial { Name = "shirt" };
        var native = new Ps2Material { TextureChecksum = 1, RegAlpha = OrdinaryBlend, Flags = (uint)Ps2MaterialFlags.Transparent };

        Ps2MaterialWriter.ApplyPs2Material(document, material, native,
            _ => ImageWriter.WritePngToMemory(1, 1, [32, 64, 96, alpha]), isLayer, isFaded);

        Assert.Equal(expected, material.AlphaMode);
    }
}
