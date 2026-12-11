// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering;

internal sealed class WiiGxFourLayerTexture(DecodedImage[] levels, bool clamp, float lodBias)
{
    internal DecodedImage[] Levels { get; } = levels;
    private readonly WiiGxTextureSampler _sampler = new(levels,
        (clamp ? 0xB0u : 0xB5u) | ((uint)unchecked((byte)(int)(lodBias * 32f)) << 9),
        (uint)(levels.Length - 1) << 12);

    internal int SelectMip(Vector2 dx, Vector2 dy) => (_sampler.SelectLod(dx, dy).Lod16 + 8) >> 4;

    internal Vector4 Sample(Vector2 uv, int mip) => _sampler.SampleImageLevel(uv, mip);
}
