// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original Bell ScreenAligned diffuse chain and its RSX sampler.</summary>
internal static class ProvingGroundPs3BellDiffuse
{
    internal static readonly SceneSampler Sampler = new(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat,
        SceneTextureFilter.LinearMipmapLinear, SceneTextureFilter.Linear)
    {
        Anisotropy = new SceneTextureAnisotropy(2)
    };

    internal static IReadOnlyList<SceneImageMipLevel>? ReadLowerMips(byte[] dictionary, ReadOnlySpan<byte> vram)
    {
        const int baseSize = 128;
        const int baseBytes = 16_384;
        const int chainBytes = 21_840;
        // GCM DXT5, six levels, two-dimensional layout, with the measured identity remap.
        var chain = NextGenTexFile.ReadPs3LinearMipPayload(dictionary, vram,
            ProvingGroundBellBillboardDraw.DiffuseTexture, baseSize, baseSize, chainBytes, 0x88060200);
        if (chain.IsEmpty)
        {
            return null;
        }

        var levels = new SceneImageMipLevel[5];
        var offset = baseBytes;
        for (var level = 0; level < levels.Length; level++)
        {
            var size = baseSize >> (level + 1);
            var blocks = size / 4;
            var length = blocks * blocks * 16;
            var pixels = NextGenTexFile.FlipRows(DxtDecoder.DecodeDxt5(chain.Slice(offset, length), size, size),
                size, size);
            levels[level] = new SceneImageMipLevel(size, size, ImageWriter.WritePngToMemory(size, size, pixels));
            offset += length;
        }
        return levels;
    }
}
