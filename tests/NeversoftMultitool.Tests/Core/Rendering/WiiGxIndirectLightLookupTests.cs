// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class WiiGxIndirectLightLookupTests
{
    // Independent evaluation of the paired 64×64 scan, using the retail constants at 0x8048F300–314.
    [Theory]
    [InlineData(0, 0, 95, 0)]
    [InlineData(21, 31, 240, 22)]
    [InlineData(42, 31, 240, 255)]
    [InlineData(31, 23, 247, 94)]
    [InlineData(31, 48, 218, 231)]
    public void Create_MatchesPairedIntensityAndSpecularSamples(int x, int y, byte intensity, byte alpha)
    {
        const int width = 64;
        var image = WiiGxIndirectLightLookup.Create(width, 0.375f, 1.25f, new Vector3(0.36f, -0.48f, 0.8f));
        var offset = (y * width + x) * 4;
        var bytes = image.Pixels.Span;

        Assert.Equal(width, image.Width);
        Assert.Equal(width, image.Height);
        Assert.Equal((intensity, intensity, intensity, alpha),
            (bytes[offset], bytes[offset + 1], bytes[offset + 2], bytes[offset + 3]));
    }

    [Fact]
    public void Create_ZeroHalfVectorPreservesOnlyDiffuse()
    {
        const int width = 8;
        var image = WiiGxIndirectLightLookup.Create(width, 0.25f, 1f, -Vector3.UnitZ);
        var bytes = image.Pixels.Span;
        Assert.Equal((byte)63, bytes[0]);
        Assert.True(bytes[(4 * width + 3) * 4] > bytes[0]);
        for (var offset = 3; offset < bytes.Length; offset += 4)
        {
            Assert.Equal((byte)0, bytes[offset]);
        }
    }

    [Fact]
    public void Create_RejectsUnpairedWidthAndNonfiniteInputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WiiGxIndirectLightLookup.Create(63, 0.5f, 1f, Vector3.UnitZ));
        Assert.Throws<ArgumentOutOfRangeException>(() => WiiGxIndirectLightLookup.Create(64, float.NaN, 1f, Vector3.UnitZ));
        Assert.Throws<ArgumentOutOfRangeException>(() => WiiGxIndirectLightLookup.Create(64, 0.5f, float.PositiveInfinity, Vector3.UnitZ));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WiiGxIndirectLightLookup.Create(64, 0.5f, 1f, new Vector3(0, 0, float.NaN)));
    }
}
