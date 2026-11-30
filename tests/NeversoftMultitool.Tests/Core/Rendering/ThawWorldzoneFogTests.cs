// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class ThawWorldzoneFogTests
{
    [Fact]
    public void SourceFlagsAndTheOuterClipQueueControlThePackedFogByte()
    {
        // Santa Monica, shadow-strip submission at 23:41:26. The original position W
        // at this depth is 0x8020; the fast kernel and clipped kick both omit bit 5.
        var fog = new Ps2WorldzoneFog(0x161005, 680, 63f / 128);
        var position = new Vector3(0, 0, 1572.1089f);
        var projected = new ThawWorldzoneFogProjection(fog, true, 1, 100000);
        var history = 0;
        Assert.Equal(240, projected.SourceFactor(position, 0x8020, ref history));
        var tested = projected with { Fast = false };
        Assert.Equal(242, tested.SourceFactor(position, 0x8020, ref history));
        tested.SourceFactor(position with { X = 10000 }, 0, ref history);
        Assert.Equal(240, tested.SourceFactor(position, 0x8020, ref history));
        Assert.Equal(240, tested.SourceFactor(position, 0x8020, ref history));
        Assert.Equal(242, tested.SourceFactor(position, 0x8020, ref history));
    }

    [Fact]
    public void DecalTexelReceivesFogBeforeDestinationBlendWithoutChangingAlpha()
    {
        var texture = new GsTexture(1, 1, [200, 100, 40, 64]);
        // DECAL with TCC=RGBA, then (source - destination) * source.alpha / 128 + destination.
        var shader = new ThawWorldzoneFragment(3UL << 34, 0, 0, 0x44, 0, 0, true, false,
            texture, 0x161005);
        uint colour = 0x80101010, depth = 0;
        shader.Shade(0, 0, 0, 1, ref colour, ref depth, fog: 128);
        // Fogged texel = (102,58,31,64); blending halfway against (16,16,16) gives (59,37,23).
        Assert.Equal(0x4017253Bu, colour);
    }
}
