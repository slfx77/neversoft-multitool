// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class WiiGxTextureSamplerTests
{
    [Fact]
    public void EdinburghColorUsesNegativeBiasAndRoundsPointMipAtHalf()
    {
        var sampler = new WiiGxTextureSampler(AlternatingLevels(6), 0x01C0B5, 0x005000);
        var before = sampler.SelectLod(new Vector2(2.875f / 32, 0), Vector2.Zero);
        var halfway = sampler.SelectTexelLod(new Vector2(3f, 0), Vector2.Zero);

        Assert.Equal(new WiiGxTextureLod(7, true), before);
        Assert.Equal(new WiiGxTextureLod(8, true), halfway);
        Assert.Equal(Ia(32, 231), sampler.SampleNative(-64, 64, before));
        Assert.Equal(Ia(206, 40), sampler.SampleNative(-64, 64, halfway));
        Assert.Equal(Ia(206, 40), sampler.SampleNative(64, 64, sampler.SelectTexelLod(new(1024), default)));
    }

    [Fact]
    public void EdinburghIa8BlendsBothOriginalComponentsAcrossMips()
    {
        var sampler = new WiiGxTextureSampler(AlternatingLevels(5), 0x0020D5, 0x004000);
        var halfway = sampler.SelectTexelLod(Vector2.UnitX, Vector2.Zero);

        Assert.Equal(new WiiGxTextureLod(8, true), halfway);
        Assert.Equal(Ia(119, 135), sampler.SampleNative(64, 64, halfway));
        Assert.Equal(Ia(75, 183), sampler.SampleNative(64, 64, new(28, true)));
        Assert.Equal(Ia(32, 231), sampler.SampleNative(64, 64, sampler.SelectTexelLod(new(1024), default)));
    }

    [Fact]
    public void NativeCoordinatesResolveNegativeRepeatAndFlipEachSourceRow()
    {
        var image = Image(2, 2, [0, 255, 25, 100, 35, 187, 45, 240]);
        var repeat = new WiiGxTextureSampler([image], 0xB5, 0);
        var clampS = new WiiGxTextureSampler([image], 0xB4, 0);
        var level = new WiiGxTextureLod(0, true);

        Assert.Equal(Ia(45, 240), repeat.SampleNative(-64, 64, level));
        Assert.Equal(Ia(25, 100), repeat.SampleNative(-64, -64, level));
        Assert.Equal(Ia(35, 187), clampS.SampleNative(-64, 64, level));
        Assert.Equal(Ia(0, 255), repeat.SampleNative(64, 192, level));
        Assert.Equal(Ia(0, 253), repeat.SampleNative(65, 192, level));
        Assert.Equal(Ia(12, 177), repeat.SampleNative(128, 192, level));
    }

    [Fact]
    public void DiagonalLodChoosesMinificationBeforeMipClamp()
    {
        var image = Image(2, 1, [0, 255, 200, 55]);
        var edge = new WiiGxTextureSampler([image], 0x85, 0);
        var diagonal = new WiiGxTextureSampler([image], 0x185, 0);
        var dx = new Vector2(.75f, 0);
        var dy = new Vector2(-.75f, 0);
        var magnify = edge.SelectTexelLod(dx, dy);
        var minify = diagonal.SelectTexelLod(dx, dy);

        Assert.Equal(new WiiGxTextureLod(0, false), magnify);
        Assert.Equal(new WiiGxTextureLod(0, true), minify);
        Assert.Equal(Ia(200, 55), edge.SampleNative(128, 64, magnify));
        Assert.Equal(Ia(100, 155), diagonal.SampleNative(128, 64, minify));
    }

    [Fact]
    public void OriginalImageUvSamplingForFourLayersKeepsItsOrientation()
    {
        var image = Image(2, 2, [0, 255, 25, 100, 35, 187, 45, 240]);
        var four = new WiiGxFourLayerTexture([image], false, 0);

        Assert.Equal(Ia(0, 255), four.Sample(new(.25f, .25f), 0));
        Assert.Equal(Ia(45, 240), four.Sample(new(-.25f, -.25f), 0));
        Assert.Throws<InvalidDataException>(() => new WiiGxTextureSampler([image], 0x0020D5, 0x004000));
        Assert.Throws<InvalidDataException>(() => new WiiGxTextureSampler([image, image], 0xB5, 0x1000));
    }

    private static Vector4 Ia(int i, int a) => new(i, i, i, a);

    private static DecodedImage[] AlternatingLevels(int count)
    {
        var levels = new DecodedImage[count];
        for (var i = 0; i < count; i++)
        {
            var extent = 1 << (count - i - 1);
            var color = i % 2 == 0 ? (byte)32 : (byte)206;
            var alpha = i % 2 == 0 ? (byte)231 : (byte)40;
            var bytes = new byte[extent * extent * 4];
            for (var at = 0; at < bytes.Length; at += 4)
            {
                bytes.AsSpan(at, 3).Fill(color);
                bytes[at + 3] = alpha;
            }
            levels[i] = new DecodedImage(extent, extent, bytes);
        }
        return levels;
    }

    private static DecodedImage Image(int width, int height, byte[] components)
    {
        var bytes = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            bytes.AsSpan(4 * i, 3).Fill(components[2 * i]);
            bytes[4 * i + 3] = components[2 * i + 1];
        }
        return new DecodedImage(width, height, bytes);
    }
}
